using System.Reflection;
using Android.App;
using Android.Content;
using Android.OS;
using Robust.Server;
using ResourceProgram = Robust.Shared.Configuration.IConfigurationManager;

namespace Content.Android;

[Service(Exported = false, Process = ":sandbox")]
public sealed class OfflineSandboxService : Service
{
    internal const int Port = 32124;
    internal const string LaunchExtra = "offline_sandbox";
    internal const string SessionExtra = "sandbox_session";
    private const string LogTag = "SS14Sandbox";

    internal static string ResultPath(string directory, string session) =>
        Path.Combine(directory, $"sandbox-{session}.result");

    public override IBinder? OnBind(Intent? intent)
    {
        var session = intent?.GetStringExtra(SessionExtra);
        if (!Guid.TryParseExact(session, "N", out _) || FilesDir?.AbsolutePath is not { } directory)
            return null;

        var thread = new Thread(() => RunSandbox(directory, ResultPath(directory, session!)))
        {
            IsBackground = true
        };
        thread.Start();
        return new global::Android.OS.Binder();
    }

    public override void OnDestroy()
    {
        base.OnDestroy();
        // The engine owns its main loop for the lifetime of this dedicated process.
        global::Android.OS.Process.KillProcess(global::Android.OS.Process.MyPid());
    }

    private void RunSandbox(string directory, string resultPath)
    {
        var ready = false;
        try
        {
            AndroidMonoRuntime.DisableBranchOptimization();
            BundledResources.EnsurePresent(this, directory);
            SQLitePCL.Batteries_V2.Init();
            var program = typeof(ResourceProgram).Assembly.GetType("Robust.Shared.ProgramShared", throwOnError: true)!;
            program.GetField("PathOffset")!.SetValue(null, directory + "/");

            var data = Path.Combine(directory, "sandbox");
            Directory.CreateDirectory(data);
            var args = new[]
            {
                "--config-file", Path.Combine(data, "server.toml"),
                "--data-dir", data,
                "--cvar", "net.bindto=127.0.0.1",
                "--cvar", $"net.port={Port}",
                "--cvar", "auth.mode=2",
                "--cvar", "hub.advertise=false",
                "--cvar", "status.enabled=false",
                "--cvar", "game.defaultpreset=sandbox",
                "--cvar", "game.map=TestMap",
                "--cvar", "game.map_rotation=false",
                "--cvar", "game.lobbyenabled=false",
                "--cvar", "game.role_timers=false",
                "--cvar", "game.role_loadout_timers=false",
                "--cvar", "log.enabled=false"
            };
            ContentStart.StartLibrary(args, new ServerOptions
            {
                BundledContentAssemblies = [Assembly.Load("Content.Shared"), Assembly.Load("Content.Server")],
                OnReady = () =>
                {
                    File.WriteAllText(resultPath, "ready");
                    global::Android.Util.Log.Info(LogTag, "Offline server ready on loopback");
                    ready = true;
                }
            });
        }
        catch (Exception exception)
        {
            global::Android.Util.Log.Error(LogTag, exception.ToString());
        }
        finally
        {
            if (!ready)
                File.WriteAllText(resultPath, "failed");
        }
    }
}
