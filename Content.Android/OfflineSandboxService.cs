using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Android.App;
using Android.Content;
using Android.OS;
using Robust.Server;
using ResourceProgram = Robust.Shared.Configuration.IConfigurationManager;

namespace Content.Android;

[Service(
    Exported = false,
    Process = ":sandbox",
    ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public sealed class OfflineSandboxService : Service
{
    internal const int Port = 32124;
    internal const string LaunchExtra = "offline_sandbox";
    internal const string KeepAliveExtra = "keep_server_alive";
    internal const string SessionExtra = "sandbox_session";
    internal const string MapExtra = "sandbox_map";
    internal const string PortExtra = "sandbox_port";
    internal const string LanExtra = "sandbox_lan";
    internal const string CustomDirExtra = "sandbox_custom_dir";

    internal const string ActionStartForeground = "io.spacestation14.android.action.START_LOCAL_SERVER";
    internal const string ActionStopServer = "io.spacestation14.android.action.STOP_LOCAL_SERVER";

    internal const int MsgExecCommand = 1;
    internal const int MsgStopServer = 2;
    internal const string CommandBundleKey = "command";

    private const int NotificationId = 1002;
    private const string ChannelId = "ss14_local_server_channel";
    private const string LogTag = "SS14Sandbox";

    private int _serverStarted;
    private volatile Action<string>? _commandExecutor;
    private Messenger? _messenger;
    private ServerConsoleWriter? _consoleWriter;

    internal static string ResultPath(string directory, string session) =>
        Path.Combine(directory, $"sandbox-{session}.result");

    public override void OnCreate()
    {
        base.OnCreate();
        _messenger = new Messenger(new CommandHandler(this));
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStopServer)
        {
            StopServerProcess();
            return StartCommandResult.NotSticky;
        }

        if (intent?.Action == ActionStartForeground)
        {
            var cfg = ReadConfigFromIntent(intent);
            StartForegroundNotification(cfg);
            EnsureServerStarted(intent.GetStringExtra(SessionExtra), cfg);
        }

        return StartCommandResult.NotSticky;
    }

    public override IBinder? OnBind(Intent? intent)
    {
        var session = intent?.GetStringExtra(SessionExtra);
        if (!string.IsNullOrEmpty(session) &&
            Guid.TryParseExact(session, "N", out _) &&
            FilesDir?.AbsolutePath is { } directory)
        {
            var cfg = ReadConfigFromIntent(intent);
            if (LocalServerConfig.TryGetServerStatus(this, directory, out var existingState, out _, out _, out _))
            {
                if (existingState == "ready")
                {
                    File.WriteAllText(ResultPath(directory, session), "ready");
                }
                else
                {
                    // Wait for the already running startup in this process to write result or mirror state.
                    var watcher = new Thread(() => MirrorStatusToSession(this, directory, ResultPath(directory, session)))
                    {
                        IsBackground = true
                    };
                    watcher.Start();
                }
            }
            else
            {
                EnsureServerStarted(session, cfg);
            }
        }

        return _messenger?.Binder ?? new global::Android.OS.Binder();
    }

    public override void OnDestroy()
    {
        if (FilesDir?.AbsolutePath is { } directory)
        {
            try
            {
                File.Delete(LocalServerConfig.GetServerStatePath(directory));
            }
            catch
            {
            }
        }
        base.OnDestroy();
        // The engine owns its main loop for the lifetime of this dedicated process.
        global::Android.OS.Process.KillProcess(global::Android.OS.Process.MyPid());
    }

    private LocalServerConfig ReadConfigFromIntent(Intent? intent)
    {
        var cfg = LocalServerConfig.Load(this);
        if (intent == null)
            return cfg;

        if (intent.HasExtra(MapExtra))
            cfg.MapId = intent.GetStringExtra(MapExtra) ?? string.Empty;
        if (intent.HasExtra(PortExtra))
        {
            var p = intent.GetIntExtra(PortExtra, cfg.Port);
            if (p is >= 1024 and <= 65535)
                cfg.Port = p;
        }
        if (intent.HasExtra(LanExtra))
            cfg.LanEnabled = intent.GetBooleanExtra(LanExtra, cfg.LanEnabled);
        if (intent.HasExtra(CustomDirExtra))
            cfg.CustomServerDir = intent.GetStringExtra(CustomDirExtra) ?? string.Empty;

        return cfg;
    }

    private void StartForegroundNotification(LocalServerConfig cfg)
    {
        try
        {
            var nm = (NotificationManager?)GetSystemService(NotificationService);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O && nm != null)
            {
                var channel = new NotificationChannel(
                    ChannelId,
                    "Local SS14 Server",
                    NotificationImportance.Low)
                {
                    Description = "Keeps the local SS14 server running"
                };
                nm.CreateNotificationChannel(channel);
            }

            var openIntent = new Intent(this, typeof(LauncherActivity));
            openIntent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
            var openPending = PendingIntent.GetActivity(
                this,
                0,
                openIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var stopIntent = new Intent(this, typeof(OfflineSandboxService));
            stopIntent.SetAction(ActionStopServer);
            var stopPending = PendingIntent.GetService(
                this,
                1,
                stopIntent,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            var bindSummary = cfg.LanEnabled
                ? $"LAN :{cfg.Port}"
                : $"127.0.0.1:{cfg.Port}";
            var mapSummary = string.IsNullOrWhiteSpace(cfg.MapId) ? "Default" : cfg.MapId;

            var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O
                ? new Notification.Builder(this, ChannelId)
                : new Notification.Builder(this);

            builder.SetContentTitle("SS14 Local Server")
                ?.SetContentText($"{bindSummary} • Map: {mapSummary}")
                ?.SetSmallIcon(global::Android.Resource.Drawable.StatSysHeadset)
                ?.SetOngoing(true)
                ?.SetContentIntent(openPending)
                ?.AddAction(new Notification.Action.Builder(null, "Stop Server", stopPending).Build());

            var notification = builder.Build();
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            {
                StartForeground(NotificationId, notification, global::Android.Content.PM.ForegroundService.TypeDataSync);
            }
            else
            {
                StartForeground(NotificationId, notification);
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn(LogTag, $"Foreground notification error: {ex.Message}");
        }
    }

    private void StopServerProcess()
    {
        try
        {
            if (FilesDir?.AbsolutePath is { } directory)
                File.Delete(LocalServerConfig.GetServerStatePath(directory));
        }
        catch
        {
        }

        try
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        catch
        {
        }

        StopSelf();
        global::Android.OS.Process.KillProcess(global::Android.OS.Process.MyPid());
    }

    private void EnsureServerStarted(string? session, LocalServerConfig cfg)
    {
        if (Interlocked.Exchange(ref _serverStarted, 1) != 0)
            return;

        if (FilesDir?.AbsolutePath is not { } directory)
            return;

        var resultPath = !string.IsNullOrEmpty(session) ? ResultPath(directory, session) : null;
        var thread = new Thread(() => RunSandbox(directory, resultPath, cfg))
        {
            IsBackground = true
        };
        thread.Start();
    }

    private static void MirrorStatusToSession(Context context, string directory, string resultPath)
    {
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < deadline)
        {
            if (LocalServerConfig.TryGetServerStatus(context, directory, out var state, out _, out _, out _))
            {
                if (state == "ready")
                {
                    File.WriteAllText(resultPath, "ready");
                    return;
                }
            }
            else
            {
                File.WriteAllText(resultPath, "failed");
                return;
            }
            Thread.Sleep(250);
        }

        File.WriteAllText(resultPath, "failed");
    }

    private void RunSandbox(string directory, string? resultPath, LocalServerConfig cfg)
    {
        var ready = false;
        try
        {
            var data = LocalServerConfig.GetSandboxDir(directory);
            Directory.CreateDirectory(data);

            var consolePath = LocalServerConfig.GetConsoleLogPath(directory);
            try { File.WriteAllText(consolePath, string.Empty); } catch { }
            _consoleWriter = new ServerConsoleWriter(consolePath, LogTag);
            Console.SetOut(_consoleWriter);
            Console.SetError(_consoleWriter);

            LocalServerConfig.WriteServerState(directory, "starting", cfg.Port, cfg.LanEnabled);

            AndroidMonoRuntime.DisableBranchOptimization();
            BundledResources.EnsurePresent(this, directory);
            SQLitePCL.Batteries_V2.Init();
            var program = typeof(ResourceProgram).Assembly.GetType("Robust.Shared.ProgramShared", throwOnError: true)!;
            program.GetField("PathOffset")!.SetValue(null, directory + "/");

            var configPath = Path.Combine(data, "server.toml");
            var args = new List<string>
            {
                "--config-file", configPath,
                "--data-dir", data
            };

            var customDir = cfg.CustomServerDir?.Trim();
            Assembly[]? serverAssemblies = null;
            if (!string.IsNullOrEmpty(customDir) && Directory.Exists(customDir))
            {
                _consoleWriter.WriteLine($"[Launcher] Using custom server folder: {customDir}");
                foreach (var configCandidate in new[] { "server.toml", "server_config.toml" })
                {
                    var candidatePath = Path.Combine(customDir, configCandidate);
                    if (File.Exists(candidatePath))
                    {
                        File.Copy(candidatePath, configPath, overwrite: true);
                        _consoleWriter.WriteLine($"[Launcher] Loaded config: {configCandidate}");
                        break;
                    }
                }

                var customZip = Path.Combine(customDir, "resources.zip");
                if (File.Exists(customZip))
                {
                    args.Add("--mount-zip");
                    args.Add(customZip);
                    _consoleWriter.WriteLine($"[Launcher] Mounted resources.zip");
                }

                foreach (var resCandidate in new[]
                {
                    Path.Combine(customDir, "Resources"),
                    Path.Combine(customDir, "bin", "Content.Server", "Resources")
                })
                {
                    if (Directory.Exists(resCandidate))
                    {
                        args.Add("--mount-dir");
                        args.Add(resCandidate);
                        _consoleWriter.WriteLine($"[Launcher] Mounted Resources directory: {resCandidate}");
                        break;
                    }
                }

                serverAssemblies = TryLoadCustomServerAssemblies(customDir);
            }

            serverAssemblies ??= [Assembly.Load("Content.Shared"), Assembly.Load("Content.Server")];

            var bindAddress = cfg.LanEnabled ? "0.0.0.0" : "127.0.0.1";
            var statusBind = cfg.LanEnabled ? $"*:{cfg.Port}" : $"127.0.0.1:{cfg.Port}";
            args.AddRange([
                "--cvar", $"net.bindto={bindAddress}",
                "--cvar", $"net.port={cfg.Port}",
                "--cvar", "auth.mode=2",
                "--cvar", "hub.advertise=false",
                "--cvar", "status.enabled=true",
                "--cvar", $"status.bind={statusBind}",
                "--cvar", "game.defaultpreset=sandbox",
                "--cvar", "game.map_rotation=false",
                "--cvar", "game.lobbyenabled=false",
                "--cvar", "game.role_timers=false",
                "--cvar", "game.role_loadout_timers=false",
                "--cvar", "log.enabled=false"
            ]);

            if (!HasConfigKey(configPath, "engine_version"))
            {
                var bundledEngine = MainActivity.BundledEngineVersion ?? "298.0.0";
                args.Add("--cvar");
                args.Add($"build.engine_version={bundledEngine}");
            }

            if (!string.IsNullOrWhiteSpace(cfg.MapId))
            {
                args.Add("--cvar");
                args.Add($"game.map={cfg.MapId.Trim()}");
            }

            ContentStart.StartLibrary(args.ToArray(), new ServerOptions
            {
                BundledContentAssemblies = serverAssemblies,
                MagicAczProvider = new AndroidMagicAczProvider(directory, customDir),
                OnCommandExecutorReady = executor => _commandExecutor = executor,
                OnReady = () =>
                {
                    ready = true;
                    LocalServerConfig.WriteServerState(directory, "ready", cfg.Port, cfg.LanEnabled);
                    if (!string.IsNullOrEmpty(resultPath))
                        File.WriteAllText(resultPath, "ready");
                    var readyMsg = cfg.LanEnabled
                        ? $"Offline server ready on 0.0.0.0:{cfg.Port}"
                        : "Offline server ready on loopback";
                    _consoleWriter?.WriteLine(readyMsg);
                }
            });
        }
        catch (Exception exception)
        {
            _consoleWriter?.WriteLine(exception.ToString());
            global::Android.Util.Log.Error(LogTag, exception.ToString());
        }
        finally
        {
            if (!ready)
            {
                LocalServerConfig.WriteServerState(directory, "failed", cfg.Port, cfg.LanEnabled);
                if (!string.IsNullOrEmpty(resultPath))
                    File.WriteAllText(resultPath, "failed");
            }
        }
    }

    private static bool HasConfigKey(string configPath, string key)
    {
        if (!File.Exists(configPath))
            return false;

        try
        {
            foreach (var rawLine in File.ReadLines(configPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                if (line.StartsWith(key + " ", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    private Assembly[]? TryLoadCustomServerAssemblies(string customDir)
    {
        foreach (var dir in new[]
        {
            customDir,
            Path.Combine(customDir, "Assemblies"),
            Path.Combine(customDir, "bin", "Content.Server")
        })
        {
            var serverDll = Path.Combine(dir, "Content.Server.dll");
            var sharedDll = Path.Combine(dir, "Content.Shared.dll");
            if (!File.Exists(serverDll) && !File.Exists(sharedDll))
                continue;

            var alc = new CustomServerAssemblyLoadContext(dir);
            var loaded = new List<Assembly>();
            foreach (var name in new[]
            {
                "Content.Shared.Database.dll",
                "Content.Shared.dll",
                "Content.Server.Database.dll",
                "Content.Server.dll"
            })
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path))
                    loaded.Add(alc.LoadFromAssemblyPath(path));
            }

            if (loaded.Count > 0)
            {
                _consoleWriter?.WriteLine($"[Launcher] Loaded {loaded.Count} custom server assemblies from {dir}");
                return loaded.ToArray();
            }
        }

        return null;
    }

    private sealed class CustomServerAssemblyLoadContext(string baseDir) : AssemblyLoadContext("CustomServer", isCollectible: false)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrEmpty(simpleName))
                return null;

            // Share RobustToolbox and system assemblies with the host runtime.
            if (simpleName.StartsWith("Robust.", StringComparison.Ordinal) ||
                simpleName.StartsWith("System.", StringComparison.Ordinal) ||
                simpleName.StartsWith("Microsoft.", StringComparison.Ordinal))
            {
                return null;
            }

            var candidate = Path.Combine(baseDir, simpleName + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }

    private sealed class CommandHandler(OfflineSandboxService service) : Handler(Looper.MainLooper!)
    {
        public override void HandleMessage(Message msg)
        {
            switch (msg.What)
            {
                case MsgExecCommand:
                    var cmd = msg.Data?.GetString(CommandBundleKey);
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        service._consoleWriter?.WriteLine($"> {cmd}");
                        if (service._commandExecutor is { } exec)
                        {
                            try
                            {
                                exec(cmd);
                            }
                            catch (Exception ex)
                            {
                                service._consoleWriter?.WriteLine($"[Console Error] {ex.Message}");
                            }
                        }
                        else
                        {
                            service._consoleWriter?.WriteLine("[Console] Server is still starting up...");
                        }
                    }
                    break;
                case MsgStopServer:
                    service.StopServerProcess();
                    break;
                default:
                    base.HandleMessage(msg);
                    break;
            }
        }
    }

    private sealed class ServerConsoleWriter : TextWriter
    {
        private const int MaxFileBytes = 512 * 1024;
        private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);
        private readonly string _logPath;
        private readonly string _tag;
        private readonly object _lock = new();
        private readonly StringBuilder _lineBuffer = new();

        public ServerConsoleWriter(string logPath, string tag)
        {
            _logPath = logPath;
            _tag = tag;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_lock)
            {
                if (value == '\r')
                    return;

                if (value == '\n')
                {
                    FlushBufferedLineLocked();
                    return;
                }

                _lineBuffer.Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;

            lock (_lock)
            {
                foreach (var c in value)
                {
                    if (c == '\r')
                        continue;

                    if (c == '\n')
                        FlushBufferedLineLocked();
                    else
                        _lineBuffer.Append(c);
                }
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(value))
                    _lineBuffer.Append(value);
                FlushBufferedLineLocked();
            }
        }

        private void FlushBufferedLineLocked()
        {
            var rawLine = _lineBuffer.ToString();
            _lineBuffer.Clear();
            var line = AnsiEscapeRegex.Replace(rawLine, string.Empty);
            if (line.Length == 0)
                return;

            global::Android.Util.Log.Info(_tag, line);
            try
            {
                var info = new FileInfo(_logPath);
                if (info.Exists && info.Length > MaxFileBytes)
                {
                    using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    fs.Seek(-MaxFileBytes / 2, SeekOrigin.End);
                    using var sr = new StreamReader(fs);
                    sr.ReadLine();
                    var tail = sr.ReadToEnd();
                    File.WriteAllText(_logPath, tail);
                }

                using var stream = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, Encoding.UTF8);
                writer.WriteLine(line);
            }
            catch
            {
            }
        }
    }
}
