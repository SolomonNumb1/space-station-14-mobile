extern alias ppysdl;
using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using Android.App;
using Android.OS;
using Android.Views;
using Content.Android.Launcher.Utility;
using SDLActivity = ppysdl::Org.Libsdl.App.SDLActivity;

[assembly: UsesPermission(Android.Manifest.Permission.Internet)]
[assembly: UsesPermission(Android.Manifest.Permission.AccessNetworkState)]

namespace Content.Android
{
    [Activity(
        Label = "Space Station 14",
        MainLauncher = false,
        Process = ":game",
        Exported = true,
        Icon = "@mipmap/ic_launcher",
        RoundIcon = "@mipmap/ic_launcher_round",
        Theme = "@android:style/Theme.NoTitleBar.Fullscreen",
        ConfigurationChanges =
            global::Android.Content.PM.ConfigChanges.Orientation |
            global::Android.Content.PM.ConfigChanges.Keyboard |
            global::Android.Content.PM.ConfigChanges.KeyboardHidden |
            global::Android.Content.PM.ConfigChanges.ScreenSize |
            global::Android.Content.PM.ConfigChanges.ScreenLayout |
            global::Android.Content.PM.ConfigChanges.UiMode |
            global::Android.Content.PM.ConfigChanges.Navigation |
            global::Android.Content.PM.ConfigChanges.Touchscreen |
            global::Android.Content.PM.ConfigChanges.SmallestScreenSize |
            global::Android.Content.PM.ConfigChanges.Density |
            global::Android.Content.PM.ConfigChanges.FontScale |
            global::Android.Content.PM.ConfigChanges.LayoutDirection |
            global::Android.Content.PM.ConfigChanges.Locale,
        ScreenOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape)]
    public class MainActivity : SDLActivity, global::Android.Hardware.Input.InputManager.IInputDeviceListener
    {
        public static MainActivity? Instance { get; private set; }
        private OfflineSandboxConnection? _offlineSandbox;
        private OfflineSandboxConnection? _localConsoleConn;
        private LocalServerConfig? _sandboxConfig;

        public MainActivity()
        {
            Instance = this;
        }

        public MainActivity(IntPtr handle, global::Android.Runtime.JniHandleOwnership transfer)
            : base(handle, transfer)
        {
            Instance = this;
        }

        public static bool IsEngineReady => (bool?)AppDomain.CurrentDomain.GetData("SS14_ENGINE_READY") ?? false;
        public static bool IsTextInputActive => (bool?)AppDomain.CurrentDomain.GetData("SS14_TEXT_INPUT_ACTIVE") ?? false;

        public static bool IsHardwareKeyboardConnected()
        {
            try
            {
                var cfg = Application.Context?.Resources?.Configuration;
                if (cfg != null && cfg.Keyboard == global::Android.Content.Res.KeyboardType.Qwerty)
                {
                    if (cfg.HardKeyboardHidden != global::Android.Content.Res.HardKeyboardHidden.Yes)
                    {
                        return true;
                    }
                }

                var deviceIds = InputDevice.GetDeviceIds();
                if (deviceIds != null)
                {
                    foreach (var id in deviceIds)
                    {
                        if (id <= 0) continue;
                        var dev = InputDevice.GetDevice(id);
                        if (dev == null) continue;

                        var isKeyboard = (dev.Sources & InputSourceType.Keyboard) == InputSourceType.Keyboard;
                        if (isKeyboard)
                        {
                            if (dev.IsExternal)
                                return true;

                            if (!dev.IsVirtual && (int)dev.KeyboardType == 2)
                                return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("SS14Keyboard", $"Error checking hardware keyboard: {ex.Message}");
            }
            return false;
        }

        public static void DismissSoftKeyboard()
        {
            try
            {
                var imm = (global::Android.Views.InputMethods.InputMethodManager?)Application.Context?.GetSystemService(global::Android.Content.Context.InputMethodService);
                var view = Instance?.Window?.DecorView ?? MSurface;
                if (imm != null && view != null)
                {
                    imm.HideSoftInputFromWindow(view.WindowToken, 0);
                }
            }
            catch {}
        }

        public static void UpdateHardwareKeyboardState()
        {
            var connected = IsHardwareKeyboardConnected();
            AppDomain.CurrentDomain.SetData("SS14_HARDWARE_KEYBOARD_CONNECTED", connected);
            global::Android.Util.Log.Info("SS14Keyboard", $"Hardware keyboard connected: {connected}");
            if (connected)
            {
                Instance?.RunOnUiThread(DismissSoftKeyboard);
            }
        }

        public void OnInputDeviceAdded(int deviceId)
        {
            UpdateHardwareKeyboardState();
        }

        public void OnInputDeviceRemoved(int deviceId)
        {
            UpdateHardwareKeyboardState();
        }

        public void OnInputDeviceChanged(int deviceId)
        {
            UpdateHardwareKeyboardState();
        }

        public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
        {
            base.OnConfigurationChanged(newConfig);
            UpdateHardwareKeyboardState();
        }

        public override bool DispatchTouchEvent(MotionEvent? ev)
        {
            if (!IsEngineReady)
                return true;
            return base.DispatchTouchEvent(ev);
        }

        public override bool DispatchKeyEvent(KeyEvent? e)
        {
            if (!IsEngineReady)
                return true;

            if (e != null)
            {
                if (e.KeyCode is Keycode.VolumeUp or Keycode.VolumeDown or Keycode.VolumeMute)
                {
                    return base.DispatchKeyEvent(e);
                }

                if (e.KeyCode == Keycode.Back)
                {
                    if (e.Action == KeyEventActions.Down)
                    {
                        OnBackPressed();
                    }
                    return true;
                }

                if (IsTextInputActive)
                {
                    return base.DispatchKeyEvent(e);
                }

                try
                {
                    var effectiveKey = NormalizeKeycode(e);
                    if (effectiveKey != Keycode.Unknown)
                    {
                        if (HandleKeyEvent(MSurface, (int)effectiveKey, e, null))
                            return true;
                    }
                }
                catch (Exception ex)
                {
                    LogCrash("DispatchKeyEvent", ex);
                }
            }
            return base.DispatchKeyEvent(e);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Keycode> _downKeyMap = new();

        private static Keycode NormalizeKeycode(KeyEvent e)
        {
            if (e.Action == KeyEventActions.Up)
            {
                if (e.ScanCode > 0 && _downKeyMap.TryRemove(e.ScanCode, out var recordedKey))
                    return recordedKey;
                if ((int)e.KeyCode != 0 && _downKeyMap.TryRemove((int)e.KeyCode, out var recordedByCode))
                    return recordedByCode;
            }

            if (e.ScanCode > 0)
            {
                var mapped = e.ScanCode switch
                {
                    17 => Keycode.W,
                    30 => Keycode.A,
                    31 => Keycode.S,
                    32 => Keycode.D,
                    16 => Keycode.Q,
                    18 => Keycode.E,
                    19 => Keycode.R,
                    20 => Keycode.T,
                    21 => Keycode.Y,
                    22 => Keycode.U,
                    23 => Keycode.I,
                    24 => Keycode.O,
                    25 => Keycode.P,
                    26 => Keycode.LeftBracket,
                    27 => Keycode.RightBracket,
                    33 => Keycode.F,
                    34 => Keycode.G,
                    35 => Keycode.H,
                    36 => Keycode.J,
                    37 => Keycode.K,
                    38 => Keycode.L,
                    39 => Keycode.Semicolon,
                    40 => Keycode.Apostrophe,
                    41 => Keycode.Grave,
                    43 => Keycode.Backslash,
                    44 => Keycode.Z,
                    45 => Keycode.X,
                    46 => Keycode.C,
                    47 => Keycode.V,
                    48 => Keycode.B,
                    49 => Keycode.N,
                    50 => Keycode.M,
                    51 => Keycode.Comma,
                    52 => Keycode.Period,
                    53 => Keycode.Slash,
                    2 => Keycode.Num1,
                    3 => Keycode.Num2,
                    4 => Keycode.Num3,
                    5 => Keycode.Num4,
                    6 => Keycode.Num5,
                    7 => Keycode.Num6,
                    8 => Keycode.Num7,
                    9 => Keycode.Num8,
                    10 => Keycode.Num9,
                    11 => Keycode.Num0,
                    12 => Keycode.Minus,
                    13 => Keycode.Equals,
                    1 => Keycode.Escape,
                    28 => Keycode.Enter,
                    57 => Keycode.Space,
                    14 => Keycode.Del,
                    15 => Keycode.Tab,
                    _ => Keycode.Unknown
                };

                if (mapped != Keycode.Unknown)
                {
                    if (e.Action == KeyEventActions.Down)
                        _downKeyMap[e.ScanCode] = mapped;
                    return mapped;
                }
            }

            var unicode = e.UnicodeChar;
            if (unicode > 0)
            {
                var ch = char.ToLowerInvariant((char)unicode);
                var charMapped = ch switch
                {
                    'w' or 'ц' => Keycode.W,
                    'a' or 'ф' => Keycode.A,
                    's' or 'ы' => Keycode.S,
                    'd' or 'в' => Keycode.D,
                    'q' or 'й' => Keycode.Q,
                    'e' or 'у' => Keycode.E,
                    'r' or 'к' => Keycode.R,
                    't' or 'е' => Keycode.T,
                    'y' or 'н' => Keycode.Y,
                    'u' or 'г' => Keycode.U,
                    'i' or 'ш' => Keycode.I,
                    'o' or 'щ' => Keycode.O,
                    'p' or 'з' => Keycode.P,
                    '[' or 'х' => Keycode.LeftBracket,
                    ']' or 'ъ' => Keycode.RightBracket,
                    'f' or 'а' => Keycode.F,
                    'g' or 'п' => Keycode.G,
                    'h' or 'р' => Keycode.H,
                    'j' or 'о' => Keycode.J,
                    'k' or 'л' => Keycode.K,
                    'l' or 'д' => Keycode.L,
                    ';' or 'ж' => Keycode.Semicolon,
                    '\'' or 'э' => Keycode.Apostrophe,
                    'z' or 'я' => Keycode.Z,
                    'x' or 'ч' => Keycode.X,
                    'c' or 'с' => Keycode.C,
                    'v' or 'м' => Keycode.V,
                    'b' or 'и' => Keycode.B,
                    'n' or 'т' => Keycode.N,
                    'm' or 'ь' => Keycode.M,
                    ',' or 'б' => Keycode.Comma,
                    '.' or 'ю' => Keycode.Period,
                    '`' or 'ё' => Keycode.Grave,
                    _ => Keycode.Unknown
                };

                if (charMapped != Keycode.Unknown)
                {
                    if (e.Action == KeyEventActions.Down)
                    {
                        if (e.ScanCode > 0)
                            _downKeyMap[e.ScanCode] = charMapped;
                        else if ((int)e.KeyCode != 0)
                            _downKeyMap[(int)e.KeyCode] = charMapped;
                    }
                    return charMapped;
                }
            }

            return e.KeyCode;
        }

        public override bool OnGenericMotionEvent(MotionEvent? e)
        {
            if (e != null && e.Action == MotionEventActions.Scroll)
            {
                try
                {
                    var vscroll = e.GetAxisValue(Axis.Vscroll);
                    var hscroll = e.GetAxisValue(Axis.Hscroll);
                    SDLActivity.OnNativeMouse(0, (int)MotionEventActions.Scroll, hscroll, vscroll, false);
                    return true;
                }
                catch (Exception ex)
                {
                    LogCrash("OnGenericMotionEvent", ex);
                }
            }
            return base.OnGenericMotionEvent(e);
        }

        public override void OnBackPressed()
        {
            try
            {
                var now = SystemClock.UptimeMillis();
                var escDown = new KeyEvent(now, now, KeyEventActions.Down, Keycode.Escape, 0);
                var escUp = new KeyEvent(now, now, KeyEventActions.Up, Keycode.Escape, 0);
                HandleKeyEvent(MSurface, (int)Keycode.Escape, escDown, null);
                HandleKeyEvent(MSurface, (int)Keycode.Escape, escUp, null);
            }
            catch (Exception ex)
            {
                LogCrash("OnBackPressed", ex);
            }
        }

        public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
        {
            if (keyCode == Keycode.Back)
            {
                OnBackPressed();
                return true;
            }
            return base.OnKeyDown(keyCode, e);
        }

        public override bool OnKeyUp(Keycode keyCode, KeyEvent? e)
        {
            if (keyCode == Keycode.Back)
            {
                return true;
            }
            return base.OnKeyUp(keyCode, e);
        }

        private static void LogCrash(string stage, Exception ex)
        {
            try
            {
                CrashReporter.WriteCrash(stage, ex);
            }
            catch {}
        }

        /// <summary>
        /// Catches Java-side (non-.NET) crashes and routes them to crash.txt.
        /// </summary>
        private sealed class JavaCrashHandler : Java.Lang.Object, Java.Lang.Thread.IUncaughtExceptionHandler
        {
            private readonly Java.Lang.Thread.IUncaughtExceptionHandler? _default;

            public JavaCrashHandler(Java.Lang.Thread.IUncaughtExceptionHandler? def)
            {
                _default = def;
            }

            public void UncaughtException(Java.Lang.Thread t, Java.Lang.Throwable e)
            {
                try
                {
                    CrashReporter.WriteJavaCrash($"JavaThread:{t?.Name ?? "?"}",
                        e?.ToString() ?? "<no throwable>");
                }
                catch { }
                try
                {
                    // Give the file write a moment before the process dies.
                    System.Threading.Thread.Sleep(300);
                }
                catch { }
                if (_default != null)
                {
                    try { _default.UncaughtException(t, e); } catch { }
                }
            }
        }

        private static bool _javaHandlerInstalled;

        // [SolomonNumb1] hook JVM uncaught exception handler to capture OS level android crashes before app termination
        private static void InstallJavaCrashHandler()
        {
            if (_javaHandlerInstalled)
                return;
            _javaHandlerInstalled = true;
            try
            {
                var def = Java.Lang.Thread.DefaultUncaughtExceptionHandler;
                if (def is JavaCrashHandler)
                    return;
                Java.Lang.Thread.DefaultUncaughtExceptionHandler = new JavaCrashHandler(def);
            }
            catch (Exception ex)
            {
                try { CrashReporter.WriteCrash("InstallJavaCrashHandler", ex); } catch { }
            }
        }

        static MainActivity()
        {
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
                {
                    LogCrash("UnhandledException", args.ExceptionObject as Exception ?? new Exception("Unknown unhandled exception"));
                };
                System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (sender, args) =>
                {
                    LogCrash("UnobservedTaskException", args.Exception);
                };
                try
                {
                    global::Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (sender, args) =>
                    {
                        LogCrash("AndroidEnvironment.Unhandled", args.Exception);
                    };
                }
                catch { }

                AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                {
                    if (DetectEngineCluster(LaunchEngineVersion, LaunchBuildCVars.GetValueOrDefault("fork_id")) != null)
                        return null;

                    var name = new AssemblyName(args.Name).Name;
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (assembly.GetName().Name == name)
                        {
                            return assembly;
                        }
                    }
                    return null;
                };

                try
                {
                    System.Environment.SetEnvironmentVariable("MONO_GC_PARAMS", "major=marksweep,nursery-size=16m");
                }
                catch { }

            }
            catch (Exception ex)
            {
                LogCrash("StaticConstructor", ex);
            }
        }

        public static string? LaunchMountZip;
        public static string? LaunchMountDir;
        public static string? LaunchConnectAddress;
        public static string? LaunchSs14Address;
        public static string? LaunchUsername;
        public static string? LaunchToken;
        public static string? LaunchUserId;
        public static string? LaunchPubKey;
        public static string? LaunchEngineVersion;
        public static string? LaunchEngineCluster;
        public static bool LaunchForceFallbackEngine;
        public static string? LaunchServerMobileLayout;
        public static readonly System.Collections.Generic.Dictionary<string, string> LaunchBuildCVars = new();
        public static readonly System.Collections.Generic.Dictionary<string, string> LaunchCVars = new();

        public static string? BundledEngineVersion { get; } = Array.Find(
            typeof(MainActivity).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false)
                .OfType<AssemblyMetadataAttribute>().ToArray(),
            a => a.Key == "BundledEngineVersion")?.Value;

        private static string? FindCachedEngineZip(string? filesDir, string packageId)
        {
            var context = global::Android.App.Application.Context;
            var path = Path.Combine(DownloadCacheStorage.EngineDirectory(context, filesDir), $"Robust.Android.{packageId}.zip");
            return File.Exists(path) && new FileInfo(path).Length > 0 &&
                DownloadCacheStorage.HasEngineChecksum(context, path, filesDir) ? path : null;
        }

        public static bool IsEnginePackageId(string value)
        {
            if (value.Length is 0 or > 96)
                return false;

            foreach (var c in value)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c is not '.' and not '-' and not '_')
                    return false;
            }

            return value != "." && value != "..";
        }

        public static bool IsBundledEngineCompatible(string? engineVersion)
        {
            if (string.IsNullOrWhiteSpace(engineVersion))
                return true;

            if (string.IsNullOrWhiteSpace(BundledEngineVersion))
                return false;

            return string.Equals(engineVersion, BundledEngineVersion, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsEngineAvailableLocally(string? filesDir, string? engineVersion, string? forkId, out string? packageId)
        {
            packageId = null;
            if (string.IsNullOrWhiteSpace(engineVersion))
                return true;

#if ENGINE_SMOKE_TEST
            if (HasSmokeEngine(engineVersion))
            {
                packageId = "smoke";
                return true;
            }
#endif

            if (!string.IsNullOrWhiteSpace(forkId))
            {
                var forkPackage = $"{engineVersion}.{forkId}";
                if (IsEnginePackageId(forkPackage) &&
                    FindCachedEngineZip(filesDir, forkPackage) != null)
                {
                    packageId = forkPackage;
                    return true;
                }
            }

            if (IsEnginePackageId(engineVersion) &&
                FindCachedEngineZip(filesDir, engineVersion) != null)
            {
                packageId = engineVersion;
                return true;
            }

            if (IsBundledEngineCompatible(engineVersion))
                return true;

            return false;
        }

        public static string? DetectEngineCluster(string? engineVersion, string? forkId = null, string? filesDir = null, bool forceFallback = false)
        {
            if (string.IsNullOrEmpty(engineVersion))
                return null;

            if (IsEngineAvailableLocally(filesDir, engineVersion, forkId, out var exactId))
                return exactId;

            if (!forceFallback)
                return null;

            return null;
        }

        public static string? EnsureEngineInstalled(string? filesDir, string? engineVersion, string? forkId = null, bool forceFallback = false)
        {
            var cluster = DetectEngineCluster(engineVersion, forkId, filesDir, forceFallback);
            if (cluster == null)
            {
                if (!IsBundledEngineCompatible(engineVersion) && !forceFallback)
                    throw new InvalidOperationException($"Engine '{engineVersion}' is not installed locally.");
                return null;
            }

            var context = global::Android.App.Application.Context;
            filesDir = DownloadCacheStorage.InternalRoot(context, filesDir);

            using var stream = OpenEngineArchive(filesDir, cluster);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
#if ENGINE_SMOKE_TEST
            if (cluster != "smoke")
#endif
            if (!DownloadCacheStorage.MatchesEngineChecksum(context, stream.Name, hash, filesDir))
                throw new InvalidDataException($"Cached engine archive '{cluster}' failed its checksum verification.");

            var clusterDir = Path.Combine(filesDir, DownloadCacheStorage.ExtractedEnginesFolder, cluster);
            var engineDir = Path.Combine(clusterDir, hash);
            if (Directory.Exists(engineDir))
                return engineDir;

            var stagingDir = Path.Combine(clusterDir, $".extract-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(stagingDir);
                stream.Position = 0;
                using var archive = new ZipArchive(stream);
                archive.ExtractToDirectory(stagingDir);

                try
                {
                    Directory.Move(stagingDir, engineDir);
                }
                catch (IOException) when (Directory.Exists(engineDir))
                {
                }

                global::Android.Util.Log.Info("SS14_LOG", $"[DynamicEngine] Installed engine '{cluster}' in {engineDir}");
                return engineDir;
            }
            finally
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
        }

        private static FileStream OpenEngineArchive(string filesDir, string cluster)
        {
#if ENGINE_SMOKE_TEST
            if (cluster == "smoke")
                return File.OpenRead(Path.Combine(SmokeEngineDirectory, "engine.zip"));
#endif
            var cachedZip = FindCachedEngineZip(filesDir, cluster);
            if (cachedZip != null)
                return File.OpenRead(cachedZip);

            throw new InvalidOperationException($"Engine archive '{cluster}' is missing.");
        }

#if ENGINE_SMOKE_TEST
        private static string SmokeEngineDirectory =>
            Path.Combine(global::Android.App.Application.Context.FilesDir!.AbsolutePath, "engine-smoke");

        private static bool HasSmokeEngine(string version)
        {
            var versionFile = Path.Combine(SmokeEngineDirectory, "version.txt");
            return File.Exists(versionFile)
                && File.Exists(Path.Combine(SmokeEngineDirectory, "engine.zip"))
                && string.Equals(File.ReadAllText(versionFile).Trim(), version, StringComparison.Ordinal);
        }
#endif

        private sealed class EngineLoadContext(string directory) : AssemblyLoadContext("Robust Android")
        {
            protected override Assembly? Load(AssemblyName assemblyName)
            {
                var path = Path.Combine(directory, $"{assemblyName.Name}.dll");
                return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
            }

            protected override IntPtr LoadUnmanagedDll(string name)
            {
                // The legacy OpenTK binding falls back to the Android library for its AL import.
                return name == "AL"
                    ? NativeLibrary.Load("libopenal_hook.so", typeof(MainActivity).Assembly, null)
                    : IntPtr.Zero;
            }
        }

        private bool IsConstrainedMemoryDevice()
        {
            try
            {
                var am = (ActivityManager?)GetSystemService(ActivityService);
                if (am == null) return false;
                var info = new ActivityManager.MemoryInfo();
                am.GetMemoryInfo(info);
                return info.TotalMem > 0 && info.TotalMem <= 8400L * 1024L * 1024L;
            }
            catch
            {
                return false;
            }
        }

        private static (Assembly shared, Assembly client, string resourceDir) LoadEngineAssemblies(string filesDir, string? engineVersion, string? forkId, bool forceFallback = false)
        {
            var engineDir = EnsureEngineInstalled(filesDir, engineVersion, forkId, forceFallback);
            if (engineDir != null)
            {
                if (!File.Exists(Path.Combine(engineDir, "resources.zip")))
                    throw new InvalidOperationException($"Engine resources are missing for version '{engineVersion}'.");

                var context = new EngineLoadContext(Path.GetFullPath(engineDir));
                var shared = context.LoadFromAssemblyName(new AssemblyName("Robust.Shared"));
                var client = context.LoadFromAssemblyName(new AssemblyName("Robust.Client"));
                var maths = context.LoadFromAssemblyName(new AssemblyName("Robust.Shared.Maths"));
                if (AssemblyLoadContext.GetLoadContext(shared) != context ||
                    AssemblyLoadContext.GetLoadContext(client) != context ||
                    AssemblyLoadContext.GetLoadContext(maths) != context)
                {
                    throw new InvalidOperationException($"Incomplete engine package for version '{engineVersion}'.");
                }

                try
                {
                    var openAlAsm = context.LoadFromAssemblyName(new AssemblyName("OpenTK.Audio.OpenAL"));
                    var prop = openAlAsm.GetType("OpenTK.Audio.OpenAL.OpenALLibraryNameContainer")?.GetProperty("OverridePath");
                    prop?.SetValue(null, "libopenal_hook.so");
                }
                catch { }

                var packageId = DetectEngineCluster(engineVersion, forkId, filesDir, forceFallback);
#if ENGINE_SMOKE_TEST
                if (packageId == "smoke")
                    packageId = $"smoke-{Path.GetFileName(engineDir)}";
#endif
                JoinTestTrace.Record("engine", packageId);
                global::Android.Util.Log.Info("SS14_LOG", $"[DynamicEngine] Selected '{packageId}' for server engine '{engineVersion}'. Loaded {shared.GetName().Version} from {engineDir}, Maths: {maths.Location}");
                return (shared, client, engineDir);
            }

            JoinTestTrace.Record("engine", forceFallback ? "bundled-fallback" : "bundled");
            global::Android.Util.Log.Info("SS14_LOG", $"[DynamicEngine] Using bundled APK engine ({BundledEngineVersion ?? "unknown"}) for version '{engineVersion ?? "bundled"}'");
            return (Assembly.Load("Robust.Shared"), Assembly.Load("Robust.Client"), filesDir);
        }

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            try
            {
                AndroidMonoRuntime.DisableBranchOptimization();
                System.Environment.SetEnvironmentVariable("MONO_GC_PARAMS", "major=marksweep-conc,nursery-size=32m,soft-heap-limit=1024m");
            }
            catch { }

            InstallJavaCrashHandler();
            // The SDL runtime can reset orientation at startup; enforce
            // landscape in code (manifest attribute alone doesn't stick).
            try
            {
                RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
                VolumeControlStream = global::Android.Media.Stream.Music;
            }
            catch { }

            try
            {
                LaunchMountZip = Intent?.GetStringExtra("mount_zip") ?? LaunchMountZip;
            LaunchMountDir = Intent?.GetStringExtra("mount_dir") ?? LaunchMountDir;
                LaunchConnectAddress = Intent?.GetStringExtra("connect_addr") ?? LaunchConnectAddress;
                LaunchSs14Address = Intent?.GetStringExtra("ss14_addr") ?? LaunchSs14Address;
                LaunchUsername = Intent?.GetStringExtra("username") ?? LaunchUsername;
                LaunchToken = Intent?.GetStringExtra("token") ?? LaunchToken;
                LaunchUserId = Intent?.GetStringExtra("userid") ?? LaunchUserId;
                LaunchPubKey = Intent?.GetStringExtra("pubkey") ?? LaunchPubKey;
                var poolThreads = Math.Clamp(System.Environment.ProcessorCount, 6, 8);
                System.Threading.ThreadPool.SetMinThreads(2, 2);
                System.Threading.ThreadPool.SetMaxThreads(poolThreads, poolThreads);
            LaunchEngineVersion = Intent?.GetStringExtra("engine_version") ?? LaunchEngineVersion;
                LaunchEngineCluster = Intent?.GetStringExtra("engine_cluster") ?? LaunchEngineCluster;
                LaunchForceFallbackEngine = Intent?.GetBooleanExtra("force_fallback_engine", false) ?? LaunchForceFallbackEngine;
                LaunchServerMobileLayout = Intent?.GetStringExtra("server_mobile_layout") ?? LaunchServerMobileLayout;

                LaunchBuildCVars.Clear();
                LaunchCVars.Clear();
                if (Intent?.Extras != null)
                {
                    var extras = Intent.Extras;
                    var keySet = extras.KeySet();
                    if (keySet != null)
                    {
                        foreach (var key in keySet)
                        {
                            if (key != null && key.StartsWith("cvar_build_"))
                            {
                                var cvarName = key.Substring("cvar_build_".Length);
                                var val = extras.GetString(key);
                                if (!string.IsNullOrEmpty(val))
                                    LaunchBuildCVars[cvarName] = val;
                            }
                            else if (key != null && key.StartsWith("cvar_raw_"))
                            {
                                var cvarName = key.Substring("cvar_raw_".Length);
                                var val = extras.GetString(key);
                                if (val != null)
                                    LaunchCVars[cvarName] = val;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogCrash("OnCreateLoadAssemblies", ex);
            }

            if (Intent?.GetBooleanExtra(OfflineSandboxService.LaunchExtra, false) == true)
            {
                var cfg = LocalServerConfig.Load(this);
                if (Intent.HasExtra(OfflineSandboxService.MapExtra))
                    cfg.MapId = Intent.GetStringExtra(OfflineSandboxService.MapExtra) ?? string.Empty;
                if (Intent.HasExtra(OfflineSandboxService.PortExtra))
                {
                    var p = Intent.GetIntExtra(OfflineSandboxService.PortExtra, cfg.Port);
                    if (p is >= 1024 and <= 65535)
                        cfg.Port = p;
                }
                if (Intent.HasExtra(OfflineSandboxService.LanExtra))
                    cfg.LanEnabled = Intent.GetBooleanExtra(OfflineSandboxService.LanExtra, cfg.LanEnabled);
                if (Intent.HasExtra(OfflineSandboxService.CustomDirExtra))
                    cfg.CustomServerDir = Intent.GetStringExtra(OfflineSandboxService.CustomDirExtra) ?? string.Empty;

                _sandboxConfig = cfg;
                _offlineSandbox = new OfflineSandboxConnection(this, FilesDir!.AbsolutePath)
                {
                    KeepAliveOnStop = Intent.GetBooleanExtra(OfflineSandboxService.KeepAliveExtra, false)
                };
                _offlineSandbox.Start(cfg);
            }
            else if (FilesDir?.AbsolutePath is { } dir && LocalServerConfig.IsServerRunning(this, dir))
            {
                _localConsoleConn = new OfflineSandboxConnection(this, dir) { KeepAliveOnStop = true };
                _localConsoleConn.Start(bindOnly: true);
            }
            base.OnCreate(savedInstanceState);
            Instance = this;
            if (_offlineSandbox != null || _localConsoleConn != null)
                AddInGameServerConsoleButton();
            try
            {
                var im = (global::Android.Hardware.Input.InputManager?)GetSystemService(InputService);
                im?.RegisterInputDeviceListener(this, null);
            }
            catch {}
            AppDomain.CurrentDomain.SetData("SS14_IS_HARDWARE_KEYBOARD_CONNECTED", (Func<bool>)IsHardwareKeyboardConnected);
            AppDomain.CurrentDomain.SetData("SS14_ANDROID_HTTP_HANDLER", (Func<System.Net.Http.HttpMessageHandler>)(() =>
                new global::Xamarin.Android.Net.AndroidMessageHandler
                {
                    AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
                }));
            AppDomain.CurrentDomain.SetData("SS14_ENSURE_MIC_PERMISSION", (Func<bool>)EnsureMicrophonePermission);
            AppDomain.CurrentDomain.SetData("SS14_DISMISS_SOFT_KEYBOARD_IF_HARDWARE", (Action)(() =>
            {
                if (IsHardwareKeyboardConnected())
                {
                    Instance?.RunOnUiThread(DismissSoftKeyboard);
                }
            }));
            InstallOpenALMicHook();
            UpdateHardwareKeyboardState();
            ApplyImmersiveMode();
            ApplyDisplayResolution();
            MSurface?.Post(ApplyDisplayResolution);
        }

        private const int RequestCodeRecordAudio = 1002;
        private static readonly object _micPermissionLock = new();
        private static System.Threading.Tasks.TaskCompletionSource<bool>? _micPermissionTcs;
        private static bool _micRequestedThisSession;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        private static int NativeEnsureMicPermission()
        {
            return EnsureMicrophonePermission() ? 1 : 0;
        }

        private static unsafe void InstallOpenALMicHook()
        {
            try
            {
                if (!NativeLibrary.TryLoad("libopenal_hook.so", typeof(MainActivity).Assembly, null, out var hookLib))
                    return;

                if (NativeLibrary.TryGetExport(hookLib, "ss14_set_mic_cb", out var setCbFn))
                {
                    delegate* unmanaged[Cdecl]<int> cb = &NativeEnsureMicPermission;
                    ((delegate* unmanaged[Cdecl]<nint, void>)setCbFn)((nint)cb);
                }
            }
            catch { }
        }

        private static bool EnsureMicrophonePermission()
        {
            var activity = Instance;
            if (activity == null)
                return false;

            try
            {
                if (activity.CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) ==
                    global::Android.Content.PM.Permission.Granted)
                {
                    return true;
                }

                var isUiThread = global::Android.OS.Looper.MainLooper?.IsCurrentThread == true;
                System.Threading.Tasks.TaskCompletionSource<bool>? tcs;
                lock (_micPermissionLock)
                {
                    if (_micPermissionTcs != null)
                    {
                        tcs = _micPermissionTcs;
                    }
                    else
                    {
                        if (_micRequestedThisSession)
                            return false;

                        _micRequestedThisSession = true;
                        tcs = new System.Threading.Tasks.TaskCompletionSource<bool>(
                            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                        _micPermissionTcs = tcs;

                        if (isUiThread)
                        {
                            try
                            {
                                activity.RequestPermissions(
                                    new[] { global::Android.Manifest.Permission.RecordAudio },
                                    RequestCodeRecordAudio);
                            }
                            catch
                            {
                                tcs.TrySetResult(false);
                            }
                        }
                        else
                        {
                            activity.RunOnUiThread(() =>
                            {
                                try
                                {
                                    activity.RequestPermissions(
                                        new[] { global::Android.Manifest.Permission.RecordAudio },
                                        RequestCodeRecordAudio);
                                }
                                catch
                                {
                                    tcs.TrySetResult(false);
                                }
                            });
                        }
                    }
                }

                if (isUiThread)
                    return false;

                return tcs.Task.Wait(TimeSpan.FromSeconds(45)) && tcs.Task.Result;
            }
            catch
            {
                return false;
            }
            finally
            {
                lock (_micPermissionLock)
                {
                    if (_micPermissionTcs?.Task.IsCompleted == true)
                        _micPermissionTcs = null;
                }
            }
        }

        public override void OnRequestPermissionsResult(
            int requestCode,
            string[] permissions,
            global::Android.Content.PM.Permission[] grantResults)
        {
            base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
            if (requestCode == RequestCodeRecordAudio)
            {
                var granted = grantResults.Length > 0 &&
                              grantResults[0] == global::Android.Content.PM.Permission.Granted;
                lock (_micPermissionLock)
                {
                    _micPermissionTcs?.TrySetResult(granted);
                }
            }
        }

        protected override void OnDestroy()
        {
            _offlineSandbox?.Stop();
            _localConsoleConn?.Stop();
            try
            {
                var im = (global::Android.Hardware.Input.InputManager?)GetSystemService(InputService);
                im?.UnregisterInputDeviceListener(this);
            }
            catch {}
            if (Instance == this)
                Instance = null;
            base.OnDestroy();
        }


        private void AddInGameServerConsoleButton()
        {
            try
            {
                var filesDir = FilesDir?.AbsolutePath;
                if (string.IsNullOrEmpty(filesDir))
                    return;

                var density = Resources?.DisplayMetrics?.Density ?? 1f;
                var btn = Content.Android.Launcher.UI.LauncherUiHelper.CreateButton(
                    this,
                    "SRV",
                    global::Android.Graphics.Color.Argb(170, 32, 34, 42),
                    Content.Android.Launcher.UI.LauncherTheme.NanoGold,
                    Content.Android.Launcher.UI.LauncherTheme.ControlMid,
                    10.5f,
                    true,
                    26,
                    12f);
                btn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
                btn.Focusable = false;
                btn.Click += (_, _) =>
                {
                    var conn = _offlineSandbox ?? _localConsoleConn;
                    if (conn == null)
                        return;

                    ServerConsoleDialogHelper.Show(
                        this,
                        filesDir,
                        cmd => conn.SendCommand(cmd));
                };

                var host = new global::Android.Widget.FrameLayout(this) { Focusable = false };
                var btnLp = new global::Android.Widget.FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.WrapContent,
                    (int)(26 * density),
                    GravityFlags.Top | GravityFlags.CenterHorizontal)
                {
                    TopMargin = (int)(6 * density),
                    LeftMargin = (int)(175 * density)
                };
                host.AddView(btn, btnLp);
                AddContentView(host, new ViewGroup.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent,
                    ViewGroup.LayoutParams.MatchParent));
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("SS14Launch", $"Failed to add in-game SRV button: {ex.Message}");
            }
        }

        private void ApplyImmersiveMode()
        {
            try
            {
                if (Window == null) return;

                if (Build.VERSION.SdkInt >= BuildVersionCodes.P)
                {
                    Window.Attributes!.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
                }

                Window.AddFlags(WindowManagerFlags.KeepScreenOn);

                if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
                {
                    Window.SetDecorFitsSystemWindows(false);
                    var controller = Window.InsetsController;
                    if (controller != null)
                    {
                        controller.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars() | WindowInsets.Type.CaptionBar());
                        controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                    }
                }
                else
                {
#pragma warning disable CS0618
                    Window.AddFlags(WindowManagerFlags.Fullscreen);
                    Window.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                        SystemUiFlags.Fullscreen |
                        SystemUiFlags.HideNavigation |
                        SystemUiFlags.ImmersiveSticky |
                        SystemUiFlags.LayoutStable |
                        SystemUiFlags.LayoutHideNavigation |
                        SystemUiFlags.LayoutFullscreen);
#pragma warning restore CS0618
                }

                Window.SetSoftInputMode(SoftInput.StateAlwaysHidden);
            }
            catch (Exception ex)
            {
                LogCrash("ApplyImmersiveMode", ex);
            }
        }

        private void EnsureSurfaceFocus()
        {
            try
            {
                if (MSurface != null)
                {
                    MSurface.Focusable = true;
                    MSurface.FocusableInTouchMode = true;
                    MSurface.RequestFocus();
                }
            }
            catch {}
        }

        private string? _appliedSurfaceResolution;

        // [SolomonNumb1] downscales render surface to 720p/900p/1080p, drastically improving framerates on L GPUs(telling this with my mali g57 mc2,lmao)
        private void ApplyDisplayResolution()
        {
            try
            {
                var holder = MSurface?.Holder;
                if (holder == null) return;

                var res = Intent?.GetStringExtra("display_resolution") ?? "native";

                int screenW;
                int screenH;
                if (MSurface != null && MSurface.Width > 0 && MSurface.Height > 0)
                {
                    screenW = Math.Max(MSurface.Width, MSurface.Height);
                    screenH = Math.Min(MSurface.Width, MSurface.Height);
                }
                else if (Build.VERSION.SdkInt >= BuildVersionCodes.R && WindowManager?.CurrentWindowMetrics?.Bounds is { } bounds &&
                         bounds.Width() > 0 && bounds.Height() > 0)
                {
                    screenW = Math.Max(bounds.Width(), bounds.Height());
                    screenH = Math.Min(bounds.Width(), bounds.Height());
                }
                else
                {
                    var metrics = Resources?.DisplayMetrics;
                    if (metrics == null) return;
                    screenW = Math.Max(metrics.WidthPixels, metrics.HeightPixels);
                    screenH = Math.Min(metrics.WidthPixels, metrics.HeightPixels);
                }

                if (screenH <= 0) return;
                var aspect = (float)screenW / screenH;

                int targetH = res switch
                {
                    "720p" => 720,
                    "900p" => 900,
                    "1080p" => 1080,
                    _ => screenH
                };

                var key = $"{res}:{screenW}x{screenH}";
                if (key == _appliedSurfaceResolution) return;

                if (targetH < screenH)
                {
                    int targetW = (int)Math.Round(targetH * aspect);
                    global::Android.Util.Log.Info("SS14Launch", $"[Resolution] Setting Surface size to {targetW}x{targetH} (native is {screenW}x{screenH})");
                    holder.SetFixedSize(targetW, targetH);
                }
                else if (_appliedSurfaceResolution != null && !_appliedSurfaceResolution.StartsWith("native:", StringComparison.Ordinal))
                {
                    holder.SetSizeFromLayout();
                }

                _appliedSurfaceResolution = key;
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("SS14Launch", $"ApplyDisplayResolution failed: {ex.Message}");
            }
        }

        // [SolomonNumb1] enforces SensorLandscape orientation, preventing SDL runtime from resetting display mode
        public override global::Android.Content.PM.ScreenOrientation RequestedOrientation
        {
            get => base.RequestedOrientation;
            set
            {
                // SDL can request a different orientation while it creates the window.
                if (base.RequestedOrientation != global::Android.Content.PM.ScreenOrientation.SensorLandscape)
                    base.RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
            }
        }

        protected override void OnResume()
        {
            base.OnResume();
            try
            {
                if (RequestedOrientation != global::Android.Content.PM.ScreenOrientation.SensorLandscape)
                    RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
            }
            catch { }
            UpdateHardwareKeyboardState();
            ApplyImmersiveMode();
            EnsureSurfaceFocus();
            ApplyDisplayResolution();
            MSurface?.Post(ApplyDisplayResolution);
        }

        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);
            if (hasFocus)
            {
                try
                {
                    // SDL sets its own orientation at runtime, stomping the
                    // manifest; re-assert after focus lands (and again shortly
                    // after, to win any late SDL reset).
                    RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
                    var view = Window?.DecorView;
                    view?.PostDelayed(() =>
                    {
                        try
                        {
                            if (RequestedOrientation != global::Android.Content.PM.ScreenOrientation.SensorLandscape)
                                RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
                        }
                        catch { }
                    }, 500);
                }
                catch { }
                ApplyImmersiveMode();
                EnsureSurfaceFocus();
                ApplyDisplayResolution();
                MSurface?.Post(ApplyDisplayResolution);
            }
        }

        protected override string[] GetLibraries()
        {
            return new[]
            {
                "SDL3",
                "sodium",
                "zstd",
                "freetype6",
                "openal",
                "openal_hook"
            };
        }

        private sealed class AndroidLogcatWriter : TextWriter
        {
            private const long BootLogLimitBytes = 256 * 1024;
            private const long MaxLogFileBytes = 4 * 1024 * 1024;
            private const int MaxQueuedLines = 2048;
            private readonly object _lock = new();
            private readonly System.Text.StringBuilder _sb = new();
            private readonly string _tag;
            private readonly string? _filePath;
            private readonly string? _bootFilePath;
            private readonly System.Collections.Concurrent.ConcurrentQueue<string> _queue = new();
            private readonly System.Threading.AutoResetEvent _wake = new(false);
            private long _fileLength;
            private long _bootLength;

            public AndroidLogcatWriter(string tag, string? filePath = null)
            {
                _tag = tag;
                _filePath = filePath;
                _bootFilePath = string.IsNullOrEmpty(filePath)
                    ? null
                    : Path.Combine(Path.GetDirectoryName(filePath) ?? "", "game.boot.log");
                if (!string.IsNullOrEmpty(_filePath))
                {
                    var thread = new System.Threading.Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Priority = System.Threading.ThreadPriority.BelowNormal,
                        Name = "SS14-LogWriter"
                    };
                    thread.Start();
                }
            }

            private void WorkerLoop()
            {
                StreamWriter? writer = null;
                StreamWriter? bootWriter = null;
                try
                {
                    var logDir = Path.GetDirectoryName(_filePath!);
                    if (!string.IsNullOrEmpty(logDir))
                        Directory.CreateDirectory(logDir);
                    writer = new StreamWriter(File.Open(_filePath!, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), System.Text.Encoding.UTF8, 8192);
                    if (!string.IsNullOrEmpty(_bootFilePath))
                    {
                        bootWriter = new StreamWriter(File.Open(_bootFilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), System.Text.Encoding.UTF8, 8192);
                    }

                    while (true)
                    {
                        _wake.WaitOne(250);
                        var wrote = false;
                        while (_queue.TryDequeue(out var line))
                        {
                            wrote = true;
                            if (bootWriter != null)
                            {
                                bootWriter.WriteLine(line);
                                _bootLength += line.Length + 1;
                                if (_bootLength >= BootLogLimitBytes)
                                {
                                    bootWriter.Flush();
                                    bootWriter.Dispose();
                                    bootWriter = null;
                                }
                            }

                            writer.WriteLine(line);
                            _fileLength += line.Length + 1;
                            if (_fileLength > MaxLogFileBytes)
                            {
                                writer.Flush();
                                writer.Dispose();
                                File.Move(_filePath!, _filePath + ".prev", true);
                                writer = new StreamWriter(File.Open(_filePath!, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), System.Text.Encoding.UTF8, 8192);
                                _fileLength = 0;
                            }
                        }

                        if (wrote)
                        {
                            bootWriter?.Flush();
                            writer.Flush();
                        }
                    }
                }
                catch { }
                finally
                {
                    try { bootWriter?.Dispose(); } catch { }
                    try { writer?.Dispose(); } catch { }
                }
            }

            private void EmitLine(string line)
            {
                global::Android.Util.Log.Info(_tag, line);
                JoinTestTrace.RecordConsoleLine(line);
                if (string.IsNullOrEmpty(_filePath))
                    return;

                if (_queue.Count < MaxQueuedLines)
                {
                    _queue.Enqueue(line);
                    _wake.Set();
                }
            }

            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                lock (_lock)
                {
                    if (value == '\n')
                    {
                        var line = _sb.ToString();
                        _sb.Clear();
                        EmitLine(line);
                    }
                    else if (value != '\r')
                    {
                        _sb.Append(value);
                    }
                }
            }

            public override void Write(string? value)
            {
                if (value == null)
                    return;

                lock (_lock)
                {
                    for (int i = 0; i < value.Length; i++)
                    {
                        var c = value[i];
                        if (c == '\n')
                        {
                            var line = _sb.ToString();
                            _sb.Clear();
                            EmitLine(line);
                        }
                        else if (c != '\r')
                        {
                            _sb.Append(c);
                        }
                    }
                }
            }
        }


        protected override void Main()
        {
            JoinTestTrace.Start();
            try
            {
                var filesDir = FilesDir!.AbsolutePath;
                try
                {
                    var logDir = CrashReporter.FilesDir;
                    Directory.CreateDirectory(logDir);
                    var logWriter = new AndroidLogcatWriter("SS14_LOG", Path.Combine(logDir, "game.log"));
                    Console.SetOut(logWriter);
                    Console.SetError(logWriter);
                    global::Android.Util.Log.Info("SS14_LOG", "=== Console redirected to AndroidLogcatWriter ===");
                }
                catch (Exception ex)
                {
                    global::Android.Util.Log.Error("SS14_LOG", $"Failed to redirect console: {ex}");
                }

                var offline = _offlineSandbox != null;
                AppDomain.CurrentDomain.SetData("SS14_OFFLINE_SANDBOX", offline);
                if (offline && !_offlineSandbox!.WaitForServer())
                {
                    RunOnUiThread(() =>
                    {
                        global::Android.Widget.Toast.MakeText(this, "Offline Sandbox could not start.",
                            global::Android.Widget.ToastLength.Long)?.Show();
                        Finish();
                    });
                    return;
                }

                BundledResources.EnsurePresent(this, filesDir);
                var (robustShared, robustClient, resourceDir) = offline
                    ? LoadEngineAssemblies(filesDir, null, null)
                    : LoadEngineAssemblies(filesDir, LaunchEngineVersion, LaunchBuildCVars.GetValueOrDefault("fork_id"), LaunchForceFallbackEngine);
                using var reflectionContext = AssemblyLoadContext.EnterContextualReflection(robustClient);
                if (robustShared == null) throw new Exception("robustShared assembly is null");
                if (robustClient == null) throw new Exception("robustClient assembly is null");

                var programSharedType = robustShared.GetType("Robust.Shared.ProgramShared", throwOnError: true)!;
                var pathOffsetField = programSharedType.GetField("PathOffset", BindingFlags.Public | BindingFlags.Static);
                if (pathOffsetField == null)
                    throw new MissingFieldException(programSharedType.FullName, "PathOffset");

                pathOffsetField.SetValue(null, filesDir + "/");
                if (resourceDir != filesDir)
                {
                    var resourcesPathField = programSharedType.GetField("AndroidEngineResourcesPath", BindingFlags.Public | BindingFlags.Static)
                        ?? throw new MissingFieldException(programSharedType.FullName, "AndroidEngineResourcesPath");
                    resourcesPathField.SetValue(null, resourceDir);
                }

                var mountZip = offline ? null : LaunchMountZip;
                var mountDir = offline ? null : LaunchMountDir;
                var connectAddr = offline
                    ? $"127.0.0.1:{_sandboxConfig?.Port ?? OfflineSandboxService.Port}"
                    : LaunchConnectAddress;
                var ss14Addr = offline ? null : LaunchSs14Address;
                var rawServerKey = !string.IsNullOrWhiteSpace(ss14Addr) ? ss14Addr : connectAddr;
                if (!string.IsNullOrWhiteSpace(rawServerKey))
                {
                    AppDomain.CurrentDomain.SetData("SS14_SERVER_KEY", rawServerKey.Trim().TrimEnd('/').ToLowerInvariant());
                }
                if (!string.IsNullOrWhiteSpace(LaunchServerMobileLayout))
                {
                    AppDomain.CurrentDomain.SetData("SS14_SERVER_MOBILE_LAYOUT", LaunchServerMobileLayout);
                }
                var username = offline ? "Sandbox" : LaunchUsername;
                var token = offline ? null : LaunchToken;
                var userId = offline ? null : LaunchUserId;
                var pubKey = offline ? null : LaunchPubKey;

                var authPath = Path.Combine(filesDir, "auth.json");
                if (!offline && File.Exists(authPath))
                {
                    try
                    {
                        var json = File.ReadAllText(authPath);
                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        var root = doc.RootElement;
                        if (string.IsNullOrEmpty(username) && root.TryGetProperty("username", out var u))
                            username = u.GetString();
                        if (string.IsNullOrEmpty(token) && root.TryGetProperty("token", out var tok))
                            token = tok.GetString();
                        if (string.IsNullOrEmpty(userId) && root.TryGetProperty("userId", out var uid))
                            userId = uid.GetString();
                    }
                    catch {}
                }

                if (!string.IsNullOrEmpty(token))
                {
                    System.Environment.SetEnvironmentVariable("ROBUST_AUTH_TOKEN", token);
                }
                if (!string.IsNullOrEmpty(userId))
                {
                    System.Environment.SetEnvironmentVariable("ROBUST_AUTH_USERID", userId);
                }
                if (!string.IsNullOrEmpty(pubKey))
                {
                    System.Environment.SetEnvironmentVariable("ROBUST_AUTH_PUBKEY", pubKey);
                }
                System.Environment.SetEnvironmentVariable("ROBUST_AUTH_SERVER", "https://auth.spacestation14.com/");

                var hasZip = !string.IsNullOrEmpty(mountZip) && File.Exists(mountZip);
                var hasMountDir = !string.IsNullOrEmpty(mountDir) && Directory.Exists(mountDir);

                var graphicsProfile = Intent?.GetStringExtra("graphics_profile") ?? "fast";
                var lightMode = Intent?.GetStringExtra("lighting_mode") ?? "auto";
                if (string.Equals(lightMode, "cpu", StringComparison.OrdinalIgnoreCase))
                    System.Environment.SetEnvironmentVariable("SS14_MOBILE_LIGHTMAP", "1");
                else if (string.Equals(lightMode, "gpu", StringComparison.OrdinalIgnoreCase))
                    System.Environment.SetEnvironmentVariable("SS14_MOBILE_LIGHTMAP", "0");
                else
                    System.Environment.SetEnvironmentVariable("SS14_MOBILE_LIGHTMAP", null);

                var balancedGfx = string.Equals(graphicsProfile, "balanced", StringComparison.OrdinalIgnoreCase);

                var parallelCount = Math.Clamp(System.Environment.ProcessorCount / 2, 2, 4);
                var args = new List<string>
                {
                    "--cvar", "display.windowing_api=sdl3",
                    "--cvar", $"thread.parallel_count={parallelCount}",
                    "--cvar", "light.blur=false",
                    "--cvar", "light.soft_shadows=false",
                    "--cvar", "light.ambient_occlusion=false",
                    "--cvar", $"light.wall_bleed={(balancedGfx ? "true" : "false")}",
                    "--cvar", $"light.resolution_scale={(balancedGfx ? "0.5" : "0.35")}",
                    "--cvar", $"light.max_shadowcasting_lights={(balancedGfx ? "16" : "8")}",
                    "--cvar", "parallax.enabled=true",
                    "--cvar", "viewport.scale_render=false",
                    "--cvar", "display.vsync=false",
                    "--cvar", "display.max_fps=60",
                    "--cvar", "audio.hrtf=false",
                    "--cvar", "audio.max_ambient_sources=16",
                    "--cvar", "audio.max_channels=24",
                    "--cvar", "res.prototype_reload_watch=false",
                    "--cvar", "net.logging=false",
                    "--cvar", "mobile.touch_controls=true",
                    "--cvar", "hud.fps_counter_visible=true",
#if DEBUG
                    "--cvar", "hud.version_watermark=true",
                    "--cvar", "log.level=Debug",
#else
                    "--cvar", "hud.version_watermark=false",
                    "--cvar", "log.level=Info",
#endif
                };

                if (resourceDir != filesDir)
                {
                    // Large server sprite atlases can exhaust native memory before prototypes finish loading.
                    args.Add("--cvar");
                    args.Add("res.texturepreloadingenabled=false");
                }

                if (IsConstrainedMemoryDevice())
                {
                    args.Add("--cvar");
                    args.Add("res.rsipreloadingenabled=false");
                    args.Add("--cvar");
                    args.Add("res.spritepreloadingenabled=false");
                }

                if (!string.IsNullOrEmpty(connectAddr))
                {
                    if (offline && !string.IsNullOrWhiteSpace(_sandboxConfig?.CustomServerDir) && Directory.Exists(_sandboxConfig.CustomServerDir))
                    {
                        var customDir = _sandboxConfig.CustomServerDir;
                        var customZip = Path.Combine(customDir, "resources.zip");
                        if (File.Exists(customZip))
                        {
                            args.Add("--mount-zip");
                            args.Add(customZip);
                        }
                        var customResDir = Path.Combine(customDir, "Resources");
                        if (Directory.Exists(customResDir))
                        {
                            args.Add("--mount-dir");
                            args.Add(customResDir);
                        }
                    }
                    if (hasMountDir)
                    {
                        args.Add("--mount-dir");
                        args.Add(mountDir!);
                    }
                    else if (hasZip)
                    {
                        args.Add("--mount-zip");
                        args.Add(mountZip!);
                    }
                    args.Add("--connect");
                    args.Add("--connect-address");
                    args.Add(connectAddr);
                    if (!string.IsNullOrEmpty(ss14Addr))
                    {
                        args.Add("--ss14-address");
                        args.Add(ss14Addr);
                    }
                    if (!offline)
                        args.Add("--launcher");
                    if (!string.IsNullOrEmpty(username))
                    {
                        args.Add("--username");
                        args.Add(username);
                    }

                    foreach (var (cvarName, val) in LaunchBuildCVars)
                    {
                        args.Add("--cvar");
                        args.Add($"build.{cvarName}={val}");
                        global::Android.Util.Log.Info("SS14Launch", $"[Main] Build CVar: build.{cvarName}={val}");
                    }
                }

                foreach (var (cvarName, val) in LaunchCVars)
                {
                    args.Add("--cvar");
                    args.Add($"{cvarName}={val}");
                    global::Android.Util.Log.Info("SS14Launch", $"[Main] CVar: {cvarName}={val}");
                }

                var gcType = robustClient.GetType("Robust.Client.GameController");
                if (gcType == null) throw new Exception("Robust.Client.GameController type is null");
                var startMethod = gcType.GetMethod("Start", BindingFlags.Public | BindingFlags.Static);
                if (startMethod == null) throw new Exception("Start method on GameController is null");

                var contentStart = !hasZip && !hasMountDir;
                var optsType = robustClient.GetType("Robust.Client.GameControllerOptions");
                var options = Activator.CreateInstance(optsType!);
                optsType?.GetProperty("Sandboxing")?.SetValue(options, false);
                optsType?.GetProperty("LoadContentResources")?.SetValue(options, contentStart);
                global::Android.Util.Log.Info("SS14Launch", $"[Main] Starting GameController: contentStart={contentStart}, hasMountDir={hasMountDir}, mountDir={mountDir}, hasZip={hasZip}, mountZip={mountZip}, connectAddr={connectAddr}, user={username}");

                startMethod.Invoke(null, new object?[] { args.ToArray(), options, contentStart, null });
            }

            catch (Exception ex)
            {
                JoinTestTrace.Record("client_crash");
                LogCrash("Main", ex);
                throw;
            }
        }
    }
}
