using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.Api;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.Services;
using Content.Android.Launcher.Storage;
using Content.Android.Launcher.UI;
using Content.Android.Launcher.Utility;
using Path = System.IO.Path;
using Environment = System.Environment;

namespace Content.Android;

[Activity(
    Label = "Space Station 14",
    MainLauncher = true,
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar.Fullscreen",
    LaunchMode = global::Android.Content.PM.LaunchMode.SingleTop,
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
public sealed class LauncherActivity : Activity
{
    private enum Tab
    {
        Servers,
        Favorites,
        DirectConnect
    }

    private readonly LauncherStorage _storage = new();
    private readonly HubClient _hubClient = new();
    private readonly AuthClient _authClient = new();
    private readonly AczClient _aczClient = new();
    private readonly EngineDownloader _engineDownloader = new();

    private List<ServerListEntry> _servers = new();
    private Tab _activeTab = Tab.Servers;
    private string _searchFilter = string.Empty;

    private Button _accountBtn = default!;
    private Button _tabServersBtn = default!;
    private Button _tabFavsBtn = default!;
    private Button _tabDirectBtn = default!;
    private EditText _searchInput = default!;
    private TextView _statusCountText = default!;
    private LinearLayout _listLayout = default!;
    private ScrollView _scroll = default!;

    private LinearLayout _overlayBox = default!;
    private TextView _overlayText = default!;
    private ProgressBar _overlayProgress = default!;

    private ServerInfo? _pendingServerInfo;
    private string? _pendingServerAddress;
    private bool _pendingForceFallback;

    private string? _expandedServerAddress;
    private readonly Dictionary<string, ServerInfo> _serverInfoCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loadingServerInfo = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (LinearLayout Container, TextView Chevron, ServerListEntry Server)> _renderedServerRows = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _hubRetryCts;
    private string _hubStatusSuffix = string.Empty;
    private bool _isDestroyed;

    private bool _filtersVisible;
    private string _filterLanguage = "all";
    private string _filterRegion = "all";
    private bool _filterHideEmpty;
    private bool _filterHideFull;
    private Button _filterBtn = default!;
    private LinearLayout _filtersPanel = default!;

    private const int RequestCodePickServerFolder = 1003;
    private OfflineSandboxConnection? _launcherServerConn;
    private EditText? _sandboxCustomDirInput;
    private TextView? _sandboxFolderStatusText;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        AczClient.InitNative();

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            if (CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != global::Android.Content.PM.Permission.Granted)
            {
                RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, 101);
            }
        }

        ContentDownloadService.ProgressChanged += OnServiceProgressChanged;
        ContentDownloadService.DownloadCompleted += OnServiceDownloadCompleted;
        ContentDownloadService.DownloadFailed += OnServiceDownloadFailed;

        ApplyImmersiveMode();
        BuildOfficialUi();
        var cachedServers = LoadCachedHubServers();
        if (cachedServers.Count > 0)
        {
            _servers = cachedServers;
            _hubStatusSuffix = " (cached — refreshing...)";
            RenderServerList();
        }
        _ = RefreshHubServersAsync();

        if (!_storage.Data.DisclaimerAccepted)
        {
            ShowDisclaimerDialog();
        }
        else
        {
            _ = CheckForUpdatesAsync();
        }

        CheckForCrashAndPrompt();
        _ = Task.Run(() => ContentCacheManager.PruneStaleCache(this, _storage));
    }

    protected override void OnResume()
    {
        base.OnResume();
        ApplyImmersiveMode();
        MobileControlsLayoutCodec.SyncFromClientConfigIfNewer(
            GetSharedPreferences("ss14_mobile_config", FileCreationMode.Private),
            FilesDir?.AbsolutePath);
        UpdateAccountButton();

        if (ContentDownloadService.IsDownloading)
        {
            Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            _overlayBox.Visibility = ViewStates.Visible;
            var tot = ContentDownloadService.TotalProgress;
            var cur = ContentDownloadService.CurrentProgress;
            _overlayProgress.Indeterminate = tot <= 0;
            if (tot > 0)
            {
                _overlayProgress.Max = tot;
                _overlayProgress.Progress = cur;
            }
            _overlayText.Text = ContentDownloadService.CurrentStatus ?? "Downloading content...";
        }
    }

    protected override void OnDestroy()
    {
        _isDestroyed = true;
        _hubRetryCts?.Cancel();
        _hubRetryCts?.Dispose();
        _hubRetryCts = null;
        _launcherServerConn?.Stop();
        _launcherServerConn = null;
        base.OnDestroy();
        ContentDownloadService.ProgressChanged -= OnServiceProgressChanged;
        ContentDownloadService.DownloadCompleted -= OnServiceDownloadCompleted;
        ContentDownloadService.DownloadFailed -= OnServiceDownloadFailed;
    }

    private void ApplyImmersiveMode()
    {
        try
        {
            if (Window == null) return;
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                Window.InsetsController?.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
            }
            else
            {
#pragma warning disable CS0618
                Window.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                    SystemUiFlags.Fullscreen |
                    SystemUiFlags.HideNavigation |
                    SystemUiFlags.ImmersiveSticky |
                    SystemUiFlags.LayoutStable);
#pragma warning restore CS0618
            }
        }
        catch {}
    }

    private void BuildOfficialUi()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;

        var root = new FrameLayout(this);
        root.SetBackgroundColor(LauncherTheme.Background);

        var mainLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        mainLayout.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

        var header = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        header.SetBackgroundColor(LauncherTheme.HeaderBackground);
        header.SetPadding((int)(12 * density), (int)(6 * density), (int)(12 * density), (int)(6 * density));
        header.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(52 * density));

        var logoImage = new ImageView(this);
        logoImage.SetScaleType(ImageView.ScaleType.FitCenter);
        logoImage.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent);
        LoadLogo(logoImage);
        header.AddView(logoImage);

        var headerSpacer = new View(this);
        headerSpacer.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f);
        header.AddView(headerSpacer);

        var discordBtn = CreateHeaderLinkButton("Discord", () => OpenUrl("https://discord.ss14.io/"));
        header.AddView(discordBtn);

        var websiteBtn = CreateHeaderLinkButton("Website", () => OpenUrl("https://spacestation14.com"));
        header.AddView(websiteBtn);

        var githubBtn = CreateHeaderLinkButton("GitHub", () => OpenUrl("https://github.com/SolomonNumb1/space-station-14-mobile"));
        header.AddView(githubBtn);

        _accountBtn = LauncherUiHelper.CreateButton(this, "", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, true, 32, 3f);
        _accountBtn.SetPadding((int)(12 * density), 0, (int)(12 * density), 0);
        _accountBtn.Click += (_, _) => ShowAccountDialog();
        UpdateAccountButton();
        header.AddView(_accountBtn);

        mainLayout.AddView(header);

        var goldLine = new View(this);
        goldLine.SetBackgroundColor(LauncherTheme.NanoGold);
        goldLine.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(2 * density));
        mainLayout.AddView(goldLine);

        var controlsRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        controlsRow.SetBackgroundColor(LauncherTheme.HeaderBackground);
        controlsRow.SetPadding((int)(10 * density), (int)(4 * density), (int)(10 * density), (int)(4 * density));
        controlsRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(42 * density));

        _tabServersBtn = CreateTabButton("Servers", true);
        _tabFavsBtn = CreateTabButton("Favorites", false);
        _tabDirectBtn = CreateTabButton("Direct Connect", false);

        _tabServersBtn.Click += (_, _) => SwitchTab(Tab.Servers);
        _tabFavsBtn.Click += (_, _) => SwitchTab(Tab.Favorites);
        _tabDirectBtn.Click += (_, _) => SwitchTab(Tab.DirectConnect);

        controlsRow.AddView(_tabServersBtn);
        controlsRow.AddView(_tabFavsBtn);
        controlsRow.AddView(_tabDirectBtn);

        var tabSpacer = new View(this);
        tabSpacer.LayoutParameters = new LinearLayout.LayoutParams((int)(12 * density), ViewGroup.LayoutParams.MatchParent);
        controlsRow.AddView(tabSpacer);

        _searchInput = new EditText(this)
        {
            Hint = "Search servers...",
            TextSize = 12,
            InputType = global::Android.Text.InputTypes.ClassText,
            ImeOptions = (global::Android.Views.InputMethods.ImeAction)global::Android.Views.InputMethods.ImeFlags.NoExtractUi | global::Android.Views.InputMethods.ImeAction.Search
        };
        _searchInput.SetHintTextColor(LauncherTheme.ForegroundMuted);
        _searchInput.SetTextColor(LauncherTheme.Foreground);
        _searchInput.Background = LauncherTheme.CreateBox(LauncherTheme.PopupBackground, 3, LauncherTheme.ControlMid);
        _searchInput.SetPadding((int)(10 * density), (int)(4 * density), (int)(10 * density), (int)(4 * density));
        _searchInput.LayoutParameters = new LinearLayout.LayoutParams(0, (int)(32 * density), 1f);
        _searchInput.TextChanged += (_, e) =>
        {
            _searchFilter = e?.Text?.ToString() ?? string.Empty;
            RenderServerList();
        };
        _searchInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Search ||
                e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
            {
                HideKeyboard(_searchInput);
            }
        };
        controlsRow.AddView(_searchInput);

        var filterLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(32 * density));
        filterLp.SetMargins((int)(6 * density), 0, (int)(6 * density), 0);
        _filterBtn = LauncherUiHelper.CreateButton(this, "Filters", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, true, 32, 3f);
        _filterBtn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
        _filterBtn.LayoutParameters = filterLp;
        _filterBtn.Click += (_, _) =>
        {
            _filtersVisible = !_filtersVisible;
            _filtersPanel.Visibility = _filtersVisible ? ViewStates.Visible : ViewStates.Gone;
            UpdateFilterButtonState();
        };
        controlsRow.AddView(_filterBtn);

        var refreshBtn = LauncherUiHelper.CreateButton(this, "↻", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 14f, true, 32, 3f);
        refreshBtn.LayoutParameters = new LinearLayout.LayoutParams((int)(34 * density), (int)(32 * density));
        refreshBtn.SetPadding(0, 0, 0, 0);
        refreshBtn.Click += async (_, _) => await RefreshHubServersAsync();
        controlsRow.AddView(refreshBtn);

        mainLayout.AddView(controlsRow);

        _filtersPanel = BuildFiltersPanel(density);
        _filtersPanel.Visibility = ViewStates.Gone;
        mainLayout.AddView(_filtersPanel);

        var sep = new View(this);
        sep.SetBackgroundColor(LauncherTheme.Separator);
        sep.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(1 * density));
        mainLayout.AddView(sep);

        var tableHeader = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        tableHeader.SetBackgroundColor(LauncherTheme.HeaderBackground);
        tableHeader.SetPadding((int)(12 * density), (int)(4 * density), (int)(12 * density), (int)(4 * density));

        var thName = CreateTableHeaderText("SERVER NAME", 1f);
        var thTime = CreateTableHeaderText("TIME", 0.35f);
        var thPlayers = CreateTableHeaderText("PLAYERS", 0.25f);
        var thAction = CreateTableHeaderText("CONNECT", 0.3f);

        tableHeader.AddView(thName);
        tableHeader.AddView(thTime);
        tableHeader.AddView(thPlayers);
        tableHeader.AddView(thAction);
        mainLayout.AddView(tableHeader);

        _scroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        _listLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        _scroll.AddView(_listLayout);
        mainLayout.AddView(_scroll);

        var bottomBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        bottomBar.SetBackgroundColor(LauncherTheme.HeaderBackground);
        bottomBar.SetPadding((int)(12 * density), (int)(4 * density), (int)(12 * density), (int)(4 * density));
        bottomBar.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(36 * density));

        _statusCountText = new TextView(this)
        {
            Text = "Loading servers...",
            TextSize = 11
        };
        _statusCountText.SetTextColor(LauncherTheme.SubText);
        _statusCountText.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        bottomBar.AddView(_statusCountText);

        var settingsBtn = LauncherUiHelper.CreateButton(this, "Controls & Settings", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, true, 0, 3f);
        settingsBtn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
        var settingsLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        settingsLp.SetMargins(0, 0, (int)(8 * density), 0);
        settingsBtn.LayoutParameters = settingsLp;
        settingsBtn.Click += (_, _) => ShowSettingsDialog();
        bottomBar.AddView(settingsBtn);

        var sandboxBtn = LauncherUiHelper.CreateButton(this, "Offline Sandbox", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 0, 3f);
        sandboxBtn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
        var sandboxLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        sandboxLp.SetMargins(0, 0, (int)(8 * density), 0);
        sandboxBtn.LayoutParameters = sandboxLp;
        sandboxBtn.Click += (_, _) => ShowSandboxDialog();
        bottomBar.AddView(sandboxBtn);

        var logsBtn = LauncherUiHelper.CreateButton(this, "Logs", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 0, 3f);
        logsBtn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
        var logsLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        logsLp.SetMargins(0, 0, (int)(8 * density), 0);
        logsBtn.LayoutParameters = logsLp;
        logsBtn.Click += (_, _) => ShowCrashReporterDialog();
        // Long-press writes a test entry so you can verify the reporter
        // without waiting for a real crash.
        logsBtn.LongClick += (s, e) =>
        {
            try
            {
                CrashReporter.WriteCrash("ManualTest",
                    new Exception("Test crash entry (long-pressed Logs button). If you can read this, the reporter works."));
            }
            catch { }
            e.Handled = true;
            ShowCrashReporterDialog();
        };
        bottomBar.AddView(logsBtn);

        var versionBtn = LauncherUiHelper.CreateButton(this, GetCurrentAppVersion(), LauncherTheme.ControlMid, LauncherTheme.SubText, null, 10f, false, 0, 3f);
        versionBtn.SetPadding((int)(8 * density), 0, (int)(8 * density), 0);
        versionBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        versionBtn.Click += async (_, _) => await CheckForUpdatesAsync(userInitiated: true);
        bottomBar.AddView(versionBtn);

        mainLayout.AddView(bottomBar);
        root.AddView(mainLayout);

        _overlayBox = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone
        };
        _overlayBox.SetBackgroundColor(Color.ParseColor("#CC18181A"));
        _overlayBox.SetGravity(GravityFlags.Center);
        _overlayBox.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);

        var modal = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        modal.Background = LauncherTheme.CreateBox(LauncherTheme.PopupBackground, 6, LauncherTheme.NanoGold);
        modal.SetPadding((int)(24 * density), (int)(20 * density), (int)(24 * density), (int)(20 * density));
        modal.LayoutParameters = new LinearLayout.LayoutParams((int)(340 * density), ViewGroup.LayoutParams.WrapContent);

        _overlayText = new TextView(this)
        {
            Text = "Connecting...",
            TextSize = 14,
            Typeface = Typeface.DefaultBold
        };
        _overlayText.SetTextColor(LauncherTheme.Foreground);
        _overlayText.Gravity = GravityFlags.Center;
        modal.AddView(_overlayText);

        _overlayProgress = new ProgressBar(this, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Indeterminate = true,
            Max = 100
        };
        _overlayProgress.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(14 * density));
        modal.AddView(_overlayProgress);

        var cancelBtn = LauncherUiHelper.CreateButton(this, "Cancel", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, false, 32, 3f);
        var cancelLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(32 * density))
        {
            TopMargin = (int)(12 * density)
        };
        cancelBtn.LayoutParameters = cancelLp;
        cancelBtn.Click += (_, _) =>
        {
            ContentDownloadService.Cancel();
            _overlayBox.Visibility = ViewStates.Gone;
            Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        };
        modal.AddView(cancelBtn);

        _overlayBox.AddView(modal);
        root.AddView(_overlayBox);

        SetContentView(root);
    }

    private void LoadLogo(ImageView imageView)
    {
        try
        {
            var resName = typeof(LauncherActivity).Assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("logo-long.png", StringComparison.OrdinalIgnoreCase));
            if (resName != null)
            {
                using var stream = typeof(LauncherActivity).Assembly.GetManifestResourceStream(resName);
                if (stream != null)
                {
                    var bmp = BitmapFactory.DecodeStream(stream);
                    imageView.SetImageBitmap(bmp);
                    return;
                }
            }
        }
        catch {}
    }

    private Button CreateHeaderLinkButton(string text, Action onClick)
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var btn = LauncherUiHelper.CreateButton(this, text, LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 32, 3f);
        btn.SetPadding((int)(10 * density), 0, (int)(10 * density), 0);
        btn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(32 * density))
        {
            RightMargin = (int)(6 * density)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button CreateTabButton(string text, bool active)
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var btn = LauncherUiHelper.CreateButton(this, text, LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, true, 32, 3f);
        btn.SetPadding((int)(14 * density), 0, (int)(14 * density), 0);
        btn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(32 * density))
        {
            RightMargin = (int)(4 * density)
        };
        ApplyTabStyle(btn, active);
        return btn;
    }

    private void ApplyTabStyle(Button btn, bool active)
    {
        if (active)
        {
            btn.Background = LauncherTheme.CreateBox(LauncherTheme.ControlHigh, 3);
            btn.SetTextColor(Color.White);
        }
        else
        {
            btn.Background = LauncherTheme.CreateBox(LauncherTheme.ControlMid, 3);
            btn.SetTextColor(LauncherTheme.SubText);
        }
    }

    private TextView CreateTableHeaderText(string title, float weight)
    {
        var tv = new TextView(this)
        {
            Text = title,
            TextSize = 10,
            Typeface = Typeface.DefaultBold
        };
        tv.SetTextColor(LauncherTheme.NanoGold);
        tv.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, weight);
        return tv;
    }

    private void SwitchTab(Tab tab)
    {
        _activeTab = tab;
        ApplyTabStyle(_tabServersBtn, tab == Tab.Servers);
        ApplyTabStyle(_tabFavsBtn, tab == Tab.Favorites);
        ApplyTabStyle(_tabDirectBtn, tab == Tab.DirectConnect);
        RenderServerList();
    }

    private void UpdateAccountButton()
    {
        if (_accountBtn == null) return;
        var acc = _storage.GetActiveAccount();
        if (acc != null && !string.IsNullOrEmpty(acc.Token))
        {
            _accountBtn.Text = $"{acc.Username}";
            _accountBtn.SetTextColor(Color.ParseColor("#86efac"));
        }
        else if (!string.IsNullOrEmpty(_storage.Data.GuestUsername))
        {
            _accountBtn.Text = $"{_storage.Data.GuestUsername} (Guest)";
            _accountBtn.SetTextColor(LauncherTheme.Foreground);
        }
        else
        {
            _accountBtn.Text = "Log in";
            _accountBtn.SetTextColor(LauncherTheme.SubText);
        }
    }

    private string GetHubCachePath() =>
        Path.Combine(FilesDir?.AbsolutePath ?? AppContext.BaseDirectory, "ss14_hub_cache.json");

    private List<ServerListEntry> LoadCachedHubServers()
    {
        try
        {
            var path = GetHubCachePath();
            if (!File.Exists(path)) return new List<ServerListEntry>();
            var json = File.ReadAllText(path);
            return System.Text.Json.JsonSerializer.Deserialize<List<ServerListEntry>>(json) ?? new List<ServerListEntry>();
        }
        catch
        {
            return new List<ServerListEntry>();
        }
    }

    private void SaveCachedHubServers(List<ServerListEntry> servers)
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(servers);
            File.WriteAllText(GetHubCachePath(), json);
        }
        catch
        {
        }
    }

    private void ScheduleHubAutoRetry(int nextAttempt)
    {
        if (_isDestroyed || nextAttempt > 3) return;
        _hubRetryCts?.Cancel();
        _hubRetryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _hubRetryCts = cts;
        var delaySec = nextAttempt * 3;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && !_isDestroyed)
                {
                    await RefreshHubServersAsync(nextAttempt).ConfigureAwait(false);
                }
            }
            catch (System.OperationCanceledException)
            {
            }
        });
    }

    private Task RefreshHubServersAsync() => RefreshHubServersAsync(0);

    private async Task RefreshHubServersAsync(int autoRetryAttempt)
    {
        if (_isDestroyed) return;
        _hubRetryCts?.Cancel();
        RunOnUiThread(() =>
        {
            if (_servers.Count == 0)
                _statusCountText.Text = "Querying Space Station 14 servers...";
            else
                _hubStatusSuffix = autoRetryAttempt > 0 ? $" (cached — retrying #{autoRetryAttempt}...)" : " (cached — refreshing...)";
        });
        try
        {
            var res = await _hubClient.FetchAllServersWithStatusAsync(_storage.Data.HubUrls);
            if (_isDestroyed) return;
            RunOnUiThread(() =>
            {
                if (_isDestroyed) return;
                if (res.AnyHubSucceeded)
                {
                    _servers = res.Servers;
                    _hubStatusSuffix = string.Empty;
                    var snapshot = new List<ServerListEntry>(_servers);
                    _ = Task.Run(() => SaveCachedHubServers(snapshot));
                    if (_activeTab == Tab.DirectConnect)
                    {
                        var totalPlayers = _servers.Sum(server => server.StatusData?.Players ?? 0);
                        _statusCountText.Text = $"{_servers.Count} servers online, {totalPlayers} players total";
                    }
                    else
                    {
                        RenderServerList();
                    }
                    return;
                }

                if (_servers.Count == 0)
                {
                    var cached = LoadCachedHubServers();
                    if (cached.Count > 0) _servers = cached;
                }

                var nextAttempt = autoRetryAttempt + 1;
                if (nextAttempt <= 3)
                {
                    _hubStatusSuffix = _servers.Count > 0
                        ? $" (hub unreachable — cached, retry in {nextAttempt * 3}s)"
                        : "";
                    ScheduleHubAutoRetry(nextAttempt);
                }
                else
                {
                    _hubStatusSuffix = _servers.Count > 0
                        ? " (hub unreachable — cached, tap ↻)"
                        : "";
                }

                if (_servers.Count > 0)
                {
                    if (_activeTab == Tab.DirectConnect)
                    {
                        var totalPlayers = _servers.Sum(server => server.StatusData?.Players ?? 0);
                        _statusCountText.Text = $"{_servers.Count} servers online, {totalPlayers} players total{_hubStatusSuffix}";
                    }
                    else
                    {
                        RenderServerList();
                    }
                }
                else
                {
                    _statusCountText.Text = nextAttempt <= 3
                        ? $"Hub unreachable — retrying in {nextAttempt * 3}s..."
                        : "Hub unreachable — tap ↻ to retry or use Direct Connect";
                }
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                if (_isDestroyed) return;
                _statusCountText.Text = $"Failed to load hub servers: {ex.Message}";
            });
        }
    }

    private void RenderServerList()
    {
        _listLayout.RemoveAllViews();
        var density = Resources?.DisplayMetrics?.Density ?? 1f;

        if (_activeTab == Tab.DirectConnect)
        {
            RenderDirectConnectView(density);
            return;
        }

        IEnumerable<ServerListEntry> items = _servers;
        if (_activeTab == Tab.Favorites)
        {
            items = items.Where(s => _storage.IsFavorite(s.Address));
        }

        if (!string.IsNullOrWhiteSpace(_searchFilter))
        {
            var q = _searchFilter.Trim();
            items = items.Where(s =>
                (s.StatusData?.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                s.Address.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (s.StatusData?.Tags != null && s.StatusData.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))) ||
                (_serverInfoCache.TryGetValue(s.Address, out var inf) && (inf.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)));
        }

        // Language filter
        if (_filterLanguage == "ru")
        {
            items = items.Where(s => s.StatusData?.Tags != null && s.StatusData.Tags.Any(t =>
                t.Equals("lang:ru", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("lang:ru-", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("ru", StringComparison.OrdinalIgnoreCase)));
        }
        else if (_filterLanguage == "en")
        {
            items = items.Where(s => s.StatusData?.Tags != null && s.StatusData.Tags.Any(t =>
                t.Equals("lang:en", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("lang:en-", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("en", StringComparison.OrdinalIgnoreCase)));
        }

        // Region filter
        if (_filterRegion == "eu")
        {
            items = items.Where(s => s.StatusData?.Tags != null && s.StatusData.Tags.Any(t =>
                t.StartsWith("region:eu", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("ru_central", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("luna", StringComparison.OrdinalIgnoreCase)));
        }
        else if (_filterRegion == "na")
        {
            items = items.Where(s => s.StatusData?.Tags != null && s.StatusData.Tags.Any(t =>
                t.StartsWith("region:na", StringComparison.OrdinalIgnoreCase)));
        }

        // Hide empty / hide full
        if (_filterHideEmpty)
        {
            items = items.Where(s => (s.StatusData?.Players ?? 0) > 0);
        }

        if (_filterHideFull)
        {
            items = items.Where(s =>
            {
                var p = s.StatusData?.Players ?? 0;
                var max = s.StatusData?.SoftMaxPlayers ?? 0;
                return max <= 0 || p < max;
            });
        }

        var sorted = items.OrderByDescending(s => s.StatusData?.Players ?? 0).ToList();
        var totalPlayers = sorted.Sum(s => s.StatusData?.Players ?? 0);
        _statusCountText.Text = $"{sorted.Count} servers online, {totalPlayers} players total{_hubStatusSuffix}";

        if (_filterBtn != null)
        {
            _filterBtn.Text = $"Filters ({sorted.Count} / {_servers.Count})";
        }

        _renderedServerRows.Clear();

        const int batchSize = 35;
        var firstBatch = sorted.Take(batchSize).ToList();
        var idx = 0;
        foreach (var server in firstBatch)
        {
            var row = CreateServerTableRow(server, idx % 2 == 1, density);
            _listLayout.AddView(row);
            idx++;
        }

        if (sorted.Count > batchSize)
        {
            void AppendBatch(int startIdx)
            {
                if (startIdx >= sorted.Count) return;
                var currentBatch = sorted.Skip(startIdx).Take(batchSize).ToList();
                foreach (var server in currentBatch)
                {
                    var row = CreateServerTableRow(server, startIdx % 2 == 1, density);
                    _listLayout.AddView(row);
                    startIdx++;
                }

                if (startIdx < sorted.Count)
                {
                    _listLayout.Post(() => AppendBatch(startIdx));
                }
            }

            _listLayout.Post(() => AppendBatch(batchSize));
        }
    }

    private View CreateServerTableRow(ServerListEntry server, bool alternate, float density)
    {
        var container = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        container.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

        var isExpanded = string.Equals(_expandedServerAddress, server.Address, StringComparison.OrdinalIgnoreCase);

        var row = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        row.SetBackgroundColor(alternate ? LauncherTheme.RowAlternate : LauncherTheme.Background);
        row.SetPadding((int)(12 * density), (int)(6 * density), (int)(12 * density), (int)(6 * density));
        row.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

        var nameCol = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        nameCol.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        var chevron = new TextView(this)
        {
            Text = isExpanded ? "▼ " : "▶ ",
            TextSize = 11
        };
        chevron.SetTextColor(isExpanded ? LauncherTheme.NanoGold : LauncherTheme.ForegroundMuted);
        chevron.Clickable = true;
        chevron.Click += (_, _) => ToggleExpandServer(server.Address);
        nameCol.AddView(chevron);

        var isFav = _storage.IsFavorite(server.Address);
        var starBtn = new TextView(this)
        {
            Text = isFav ? "★ " : "☆ ",
            TextSize = 14
        };
        starBtn.SetTextColor(isFav ? LauncherTheme.NanoGold : LauncherTheme.ForegroundMuted);
        starBtn.Clickable = true;
        starBtn.Click += (_, _) =>
        {
            _storage.ToggleFavorite(server.Address);
            var isFavNow = _storage.IsFavorite(server.Address);
            starBtn.Text = isFavNow ? "★ " : "☆ ";
            starBtn.SetTextColor(isFavNow ? LauncherTheme.NanoGold : LauncherTheme.ForegroundMuted);
            if (_activeTab == Tab.Favorites)
            {
                _listLayout.RemoveView(container);
                _renderedServerRows.Remove(server.Address);
            }
        };
        nameCol.AddView(starBtn);

        var titleLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        titleLayout.Clickable = true;
        titleLayout.Click += (_, _) => ToggleExpandServer(server.Address);

        var titleText = new TextView(this)
        {
            Text = server.StatusData?.Name ?? server.Address,
            TextSize = 13,
            Typeface = Typeface.DefaultBold
        };
        titleText.SetTextColor(LauncherTheme.Foreground);
        titleLayout.AddView(titleText);

        var addrText = new TextView(this)
        {
            Text = server.Address,
            TextSize = 10
        };
        addrText.SetTextColor(LauncherTheme.SubText);
        titleLayout.AddView(addrText);

        nameCol.AddView(titleLayout);
        row.AddView(nameCol);

        var timeCol = new TextView(this)
        {
            Text = FormatRoundTime(server.StatusData),
            TextSize = 11
        };
        timeCol.SetTextColor(LauncherTheme.SubText);
        timeCol.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 0.35f);
        timeCol.Clickable = true;
        timeCol.Click += (_, _) => ToggleExpandServer(server.Address);
        row.AddView(timeCol);

        var players = server.StatusData?.Players ?? 0;
        var maxPlayers = server.StatusData?.SoftMaxPlayers ?? 0;
        var playersCol = new TextView(this)
        {
            Text = $"{players} / {maxPlayers}",
            TextSize = 12,
            Typeface = Typeface.DefaultBold
        };
        playersCol.SetTextColor(players > 0 ? Color.ParseColor("#22c55e") : LauncherTheme.SubText);
        playersCol.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 0.25f);
        row.AddView(playersCol);

        var connectBtn = LauncherUiHelper.CreateButton(this, "Connect", LauncherTheme.ControlHigh, Color.White, null, 11f, true, 30, 3f);
        connectBtn.SetPadding((int)(8 * density), 0, (int)(8 * density), 0);
        connectBtn.LayoutParameters = new LinearLayout.LayoutParams(0, (int)(30 * density), 0.3f);
        connectBtn.Click += async (_, _) => await StartConnectingAsync(server.Address);
        row.AddView(connectBtn);

        container.AddView(row);

        _renderedServerRows[server.Address] = (container, chevron, server);

        if (isExpanded)
        {
            var detailsBox = BuildServerDetailsView(server, density);
            container.AddView(detailsBox);
        }

        return container;
    }

    private View BuildServerDetailsView(ServerListEntry server, float density)
    {
        var detailsBox = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        detailsBox.SetBackgroundColor(LauncherTheme.PopupBackground);
        detailsBox.SetPadding((int)(26 * density), (int)(10 * density), (int)(16 * density), (int)(12 * density));
        detailsBox.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

        if (_serverInfoCache.TryGetValue(server.Address, out var info))
        {
            if (!string.IsNullOrWhiteSpace(info.Description))
            {
                var descText = new TextView(this)
                {
                    Text = info.Description.Trim(),
                    TextSize = 11
                };
                descText.SetTextColor(LauncherTheme.Foreground);
                descText.SetTextIsSelectable(true);
                descText.SetPadding(0, 0, 0, (int)(8 * density));
                detailsBox.AddView(descText);
            }

            var metaSb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(server.StatusData?.Map)) metaSb.Append($"Map: {server.StatusData.Map}   ");
            if (!string.IsNullOrEmpty(server.StatusData?.Preset)) metaSb.Append($"Mode: {server.StatusData.Preset}   ");
            if (metaSb.Length > 0)
            {
                var metaText = new TextView(this)
                {
                    Text = metaSb.ToString(),
                    TextSize = 10
                };
                metaText.SetTextColor(LauncherTheme.NanoGold);
                metaText.SetPadding(0, 0, 0, (int)(8 * density));
                detailsBox.AddView(metaText);
            }

            if (info.Links != null && info.Links.Count > 0)
            {
                var linksLayout = new LinearLayout(this)
                {
                    Orientation = Orientation.Horizontal
                };
                linksLayout.SetPadding(0, 0, 0, (int)(8 * density));
                foreach (var link in info.Links)
                {
                    if (string.IsNullOrEmpty(link.Url)) continue;
                    var linkBtn = LauncherUiHelper.CreateButton(this, link.Name ?? link.Icon ?? "Link", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 10f, false, 28, 3f);
                    var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(28 * density))
                    {
                        RightMargin = (int)(8 * density)
                    };
                    linkBtn.LayoutParameters = lp;
                    var url = link.Url;
                    linkBtn.Click += (_, _) => OpenUrl(url);
                    linksLayout.AddView(linkBtn);
                }
                detailsBox.AddView(linksLayout);
            }
        }
        else
        {
            var loadingText = new TextView(this)
            {
                Text = "Loading server details...",
                TextSize = 11
            };
            loadingText.SetTextColor(LauncherTheme.SubText);
            loadingText.SetPadding(0, 0, 0, (int)(8 * density));
            detailsBox.AddView(loadingText);
        }

        return detailsBox;
    }

    private void ToggleExpandServer(string address)
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;

        // If another server was previously expanded, collapse it in-place
        if (!string.IsNullOrEmpty(_expandedServerAddress) && 
            !string.Equals(_expandedServerAddress, address, StringComparison.OrdinalIgnoreCase))
        {
            if (_renderedServerRows.TryGetValue(_expandedServerAddress, out var prev))
            {
                prev.Chevron.Text = "▶ ";
                prev.Chevron.SetTextColor(LauncherTheme.ForegroundMuted);
                if (prev.Container.ChildCount > 1)
                {
                    prev.Container.RemoveViewAt(1);
                }
            }
        }

        if (string.Equals(_expandedServerAddress, address, StringComparison.OrdinalIgnoreCase))
        {
            _expandedServerAddress = null;
            if (_renderedServerRows.TryGetValue(address, out var cur))
            {
                cur.Chevron.Text = "▶ ";
                cur.Chevron.SetTextColor(LauncherTheme.ForegroundMuted);
                if (cur.Container.ChildCount > 1)
                {
                    cur.Container.RemoveViewAt(1);
                }
            }
            return;
        }

        _expandedServerAddress = address;
        if (_renderedServerRows.TryGetValue(address, out var entry))
        {
            entry.Chevron.Text = "▼ ";
            entry.Chevron.SetTextColor(LauncherTheme.NanoGold);
            if (entry.Container.ChildCount > 1)
            {
                entry.Container.RemoveViewAt(1);
            }
            var detailsBox = BuildServerDetailsView(entry.Server, density);
            entry.Container.AddView(detailsBox);
        }

        if (!_serverInfoCache.ContainsKey(address) && !_loadingServerInfo.Contains(address))
        {
            _loadingServerInfo.Add(address);
            Task.Run(async () =>
            {
                try
                {
                    var info = await _hubClient.FetchServerInfoAsync(address);
                    if (info != null)
                    {
                        _serverInfoCache[address] = info;
                    }
                }
                catch { }
                finally
                {
                    _loadingServerInfo.Remove(address);
                    RunOnUiThread(() =>
                    {
                        if (string.Equals(_expandedServerAddress, address, StringComparison.OrdinalIgnoreCase))
                        {
                            if (_renderedServerRows.TryGetValue(address, out var e))
                            {
                                if (e.Container.ChildCount > 1)
                                {
                                    e.Container.RemoveViewAt(1);
                                }
                                var updatedBox = BuildServerDetailsView(e.Server, density);
                                e.Container.AddView(updatedBox);
                            }
                        }
                    });
                }
            });
        }
    }

    private string FormatRoundTime(ServerStatus? status)
    {
        if (status == null) return "—";
        if (status.RunLevel == 0) return "Lobby";
        if (status.RunLevel == 2) return "Ending";

        if (!string.IsNullOrEmpty(status.RoundStartTime) &&
            DateTime.TryParse(status.RoundStartTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var startTime))
        {
            var elapsed = DateTime.UtcNow - startTime.ToUniversalTime();
            if (elapsed.TotalMinutes < 0) return "0m";
            if (elapsed.TotalHours < 1)
                return $"{Math.Max(0, (int)elapsed.TotalMinutes)}m";
            return $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m";
        }

        return status.RunLevel == 1 ? "In-Round" : "Online";
    }

    private LinearLayout BuildFiltersPanel(float density)
    {
        var panel = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        panel.SetBackgroundColor(LauncherTheme.PopupBackground);
        panel.SetPadding((int)(12 * density), (int)(8 * density), (int)(12 * density), (int)(8 * density));
        panel.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

        // Language row
        var langRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        langRow.SetPadding(0, 0, 0, (int)(6 * density));
        var langLabel = new TextView(this)
        {
            Text = "Language:",
            TextSize = 11,
            Typeface = Typeface.DefaultBold
        };
        langLabel.SetTextColor(LauncherTheme.NanoGold);
        langLabel.LayoutParameters = new LinearLayout.LayoutParams((int)(75 * density), ViewGroup.LayoutParams.WrapContent);
        langRow.AddView(langLabel);

        langRow.AddView(CreateFilterChip("All", _filterLanguage == "all", density, () => { _filterLanguage = "all"; ApplyFilterChange(); }));
        langRow.AddView(CreateFilterChip("Russian (RU)", _filterLanguage == "ru", density, () => { _filterLanguage = "ru"; ApplyFilterChange(); }));
        langRow.AddView(CreateFilterChip("English (EN)", _filterLanguage == "en", density, () => { _filterLanguage = "en"; ApplyFilterChange(); }));
        panel.AddView(langRow);

        // Region row
        var regRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        regRow.SetPadding(0, 0, 0, (int)(6 * density));
        var regLabel = new TextView(this)
        {
            Text = "Region:",
            TextSize = 11,
            Typeface = Typeface.DefaultBold
        };
        regLabel.SetTextColor(LauncherTheme.NanoGold);
        regLabel.LayoutParameters = new LinearLayout.LayoutParams((int)(75 * density), ViewGroup.LayoutParams.WrapContent);
        regRow.AddView(regLabel);

        regRow.AddView(CreateFilterChip("All", _filterRegion == "all", density, () => { _filterRegion = "all"; ApplyFilterChange(); }));
        regRow.AddView(CreateFilterChip("Europe / RU", _filterRegion == "eu", density, () => { _filterRegion = "eu"; ApplyFilterChange(); }));
        regRow.AddView(CreateFilterChip("North America", _filterRegion == "na", density, () => { _filterRegion = "na"; ApplyFilterChange(); }));
        panel.AddView(regRow);

        // Options row (Hide empty, Hide full, Reset)
        var optRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var optLabel = new TextView(this)
        {
            Text = "Players:",
            TextSize = 11,
            Typeface = Typeface.DefaultBold
        };
        optLabel.SetTextColor(LauncherTheme.NanoGold);
        optLabel.LayoutParameters = new LinearLayout.LayoutParams((int)(75 * density), ViewGroup.LayoutParams.WrapContent);
        optRow.AddView(optLabel);

        optRow.AddView(CreateFilterChip("Hide Empty", _filterHideEmpty, density, () => { _filterHideEmpty = !_filterHideEmpty; ApplyFilterChange(); }));
        optRow.AddView(CreateFilterChip("Hide Full", _filterHideFull, density, () => { _filterHideFull = !_filterHideFull; ApplyFilterChange(); }));
        optRow.AddView(CreateFilterChip("Reset All", false, density, () =>
        {
            _filterLanguage = "all";
            _filterRegion = "all";
            _filterHideEmpty = false;
            _filterHideFull = false;
            ApplyFilterChange();
        }));
        panel.AddView(optRow);

        return panel;
    }

    private Button CreateFilterChip(string text, bool isActive, float density, Action onClick)
    {
        var btn = LauncherUiHelper.CreateButton(
            this,
            text,
            isActive ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid,
            isActive ? Color.White : LauncherTheme.Foreground,
            null,
            10f,
            isActive,
            26,
            3f);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, (int)(26 * density));
        lp.SetMargins(0, 0, (int)(6 * density), 0);
        btn.LayoutParameters = lp;
        btn.SetPadding((int)(8 * density), 0, (int)(8 * density), 0);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyFilterChange()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        if (_filtersPanel != null && _filtersPanel.Parent is ViewGroup parent)
        {
            var idx = parent.IndexOfChild(_filtersPanel);
            parent.RemoveViewAt(idx);
            _filtersPanel = BuildFiltersPanel(density);
            _filtersPanel.Visibility = _filtersVisible ? ViewStates.Visible : ViewStates.Gone;
            parent.AddView(_filtersPanel, idx);
        }
        UpdateFilterButtonState();
        RenderServerList();
    }

    private void UpdateFilterButtonState()
    {
        if (_filterBtn == null) return;
        var hasActiveFilters = _filterLanguage != "all" || _filterRegion != "all" || _filterHideEmpty || _filterHideFull;
        _filterBtn.SetTextColor(hasActiveFilters ? LauncherTheme.NanoGold : LauncherTheme.Foreground);
        _filterBtn.Background = hasActiveFilters
            ? LauncherTheme.CreateBox(LauncherTheme.ControlHigh, 3)
            : LauncherTheme.CreateBox(LauncherTheme.ControlMid, 3);
    }

    private void RenderDirectConnectView(float density)
    {
        var box = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        box.Background = LauncherTheme.CreateBox(LauncherTheme.PopupBackground, 6, LauncherTheme.Separator);
        box.SetPadding((int)(20 * density), (int)(16 * density), (int)(20 * density), (int)(16 * density));
        box.LayoutParameters = new LinearLayout.LayoutParams((int)(400 * density), ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(20 * density),
            Gravity = GravityFlags.CenterHorizontal
        };

        var label = new TextView(this)
        {
            Text = "Direct Server Address (ss14:// or host:port):",
            TextSize = 12
        };
        label.SetTextColor(LauncherTheme.SubText);
        box.AddView(label);

        var directInput = new EditText(this)
        {
            Text = _storage.Data.LastServer ?? "central.spacestation14.io:1212",
            TextSize = 13,
            InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationUri,
            ImeOptions = (global::Android.Views.InputMethods.ImeAction)global::Android.Views.InputMethods.ImeFlags.NoExtractUi | global::Android.Views.InputMethods.ImeAction.Go
        };
        directInput.SetTextColor(LauncherTheme.Foreground);
        directInput.Background = LauncherTheme.CreateBox(LauncherTheme.Background, 3, LauncherTheme.ControlMid);
        directInput.SetPadding((int)(10 * density), (int)(8 * density), (int)(10 * density), (int)(8 * density));
        box.AddView(directInput);

        var connectBtn = LauncherUiHelper.CreateButton(this, "Connect to Server", LauncherTheme.ControlHigh, Color.White, null, 13f, true, 38, 4f);
        connectBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(38 * density))
        {
            TopMargin = (int)(12 * density)
        };
        connectBtn.Click += async (_, _) =>
        {
            HideKeyboard(directInput);
            var addr = directInput.Text?.Trim();
            if (!string.IsNullOrEmpty(addr))
            {
                await StartConnectingAsync(addr);
            }
        };
        directInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Go ||
                e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
            {
                connectBtn.PerformClick();
            }
        };
        box.AddView(connectBtn);

        _listLayout.AddView(box);
    }

    private string FormatRunLevel(int? runLevel)
    {
        return runLevel switch
        {
            0 => "Lobby",
            1 => "In-Round",
            2 => "Post-Round",
            _ => "Online"
        };
    }

    // [SolomonNumb1] hides on screen IME keyboard when closing login or search dialogs to prevent UI overlap
    private void HideKeyboard(View? view)
    {
        try
        {
            var imm = (global::Android.Views.InputMethods.InputMethodManager?)GetSystemService(global::Android.Content.Context.InputMethodService);
            var token = view?.WindowToken ?? Window?.DecorView?.WindowToken;
            if (imm != null && token != null)
            {
                imm.HideSoftInputFromWindow(token, 0);
            }
        }
        catch {}
    }

    private void ShowAccountDialog()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
        view.SetPadding((int)(18 * density), (int)(14 * density), (int)(18 * density), (int)(14 * density));

        Dialog? modal = null;
        var current = _storage.GetActiveAccount();
        if (current != null && !string.IsNullOrEmpty(current.Token))
        {
            var card = new LinearLayout(this) { Orientation = Orientation.Vertical };
            card.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
            card.SetPadding((int)(12 * density), (int)(10 * density), (int)(12 * density), (int)(10 * density));
            var userText = new TextView(this)
            {
                Text = $"Active Account: {current.Username}\nUser ID: {current.UserId}",
                TextSize = 12.5f
            };
            userText.SetTextColor(LauncherTheme.SuccessText);
            card.AddView(userText);
            view.AddView(card);

            var switchGuestBtn = LauncherUiHelper.CreateButton(this, "Play as Guest", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 12f, true, 36, 3f);
            switchGuestBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(36 * density))
            {
                TopMargin = (int)(10 * density)
            };
            switchGuestBtn.Click += (_, _) =>
            {
                _storage.Data.ActiveUserId = null;
                _storage.Save();
                UpdateAccountButton();
                Toast.MakeText(this, "Switched to Guest mode", ToastLength.Short)?.Show();
                modal?.Dismiss();
            };
            view.AddView(switchGuestBtn);

            var logoutBtn = LauncherUiHelper.CreateButton(this, "Log Out", LauncherTheme.ControlDanger, Color.White, null, 12f, true, 36, 3f);
            logoutBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(36 * density))
            {
                TopMargin = (int)(8 * density)
            };
            logoutBtn.Click += async (_, _) =>
            {
                await _authClient.LogoutAsync(current.Token);
                _storage.RemoveAccount(current.UserId);
                try { File.Delete(Path.Combine(FilesDir?.AbsolutePath ?? "", "auth.json")); } catch {}
                UpdateAccountButton();
                Toast.MakeText(this, "Logged out", ToastLength.Short)?.Show();
                modal?.Dismiss();
            };
            view.AddView(logoutBtn);
        }
        else
        {
            view.AddView(LauncherUiHelper.CreateSectionTitle(this, "SS14 Account Login", 0, 6));

            var uInput = LauncherUiHelper.CreateInput(
                this,
                "Username or Email",
                null,
                global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationEmailAddress,
                global::Android.Views.InputMethods.ImeAction.Next);
            view.AddView(uInput);

            var pInput = LauncherUiHelper.CreateInput(
                this,
                "Password",
                null,
                global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPassword,
                global::Android.Views.InputMethods.ImeAction.Done);
            pInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * density)
            };
            view.AddView(pInput);

            var tfaInput = LauncherUiHelper.CreateInput(
                this,
                "2FA Code (Authenticator)",
                null,
                global::Android.Text.InputTypes.ClassNumber,
                global::Android.Views.InputMethods.ImeAction.Done);
            tfaInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * density)
            };
            tfaInput.Visibility = ViewStates.Gone;
            view.AddView(tfaInput);

            var authStatusText = new TextView(this)
            {
                TextSize = 11.5f,
                Visibility = ViewStates.Gone
            };
            authStatusText.SetTextColor(LauncherTheme.NanoGold);
            authStatusText.SetPadding(0, (int)(6 * density), 0, 0);
            view.AddView(authStatusText);

            uInput.EditorAction += (_, e) =>
            {
                if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Next ||
                    (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
                {
                    pInput.RequestFocus();
                }
            };

            var loginBtn = LauncherUiHelper.CreateButton(this, "Log In", LauncherTheme.ControlHigh, Color.White, null, 12.5f, true, 36, 3f);
            loginBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(36 * density))
            {
                TopMargin = (int)(10 * density)
            };
            loginBtn.Click += async (_, _) =>
            {
                var tfaVisible = tfaInput.Visibility == ViewStates.Visible;
                HideKeyboard(tfaVisible ? tfaInput : pInput);
                loginBtn.Enabled = false;
                loginBtn.Text = "Logging in...";
                authStatusText.Visibility = ViewStates.Gone;
                try
                {
                    var code = tfaVisible ? tfaInput.Text : null;
                    var res = await _authClient.AuthenticateAsync(uInput.Text ?? "", pInput.Text ?? "", code);
                    if (res.Success && res.Account != null)
                    {
                        _storage.AddOrUpdateAccount(res.Account);
                        try
                        {
                            var authFile = Path.Combine(FilesDir?.AbsolutePath ?? "", "auth.json");
                            var json = System.Text.Json.JsonSerializer.Serialize(new
                            {
                                token = res.Account.Token,
                                username = res.Account.Username,
                                userId = res.Account.UserId
                            });
                            File.WriteAllText(authFile, json);
                        }
                        catch {}
                        UpdateAccountButton();
                        Toast.MakeText(this, $"Logged in as {res.Account.Username}", ToastLength.Short)?.Show();
                        modal?.Dismiss();
                    }
                    else if (res.TfaRequired)
                    {
                        tfaInput.Visibility = ViewStates.Visible;
                        tfaInput.RequestFocus();
                        authStatusText.Text = "Enter the 6-digit 2FA code from your authenticator app and press Log In.";
                        authStatusText.Visibility = ViewStates.Visible;
                    }
                    else
                    {
                        authStatusText.Text = res.ErrorMessage ?? "Authentication failed.";
                        authStatusText.Visibility = ViewStates.Visible;
                        Toast.MakeText(this, $"Error: {res.ErrorMessage}", ToastLength.Long)?.Show();
                    }
                }
                finally
                {
                    loginBtn.Enabled = true;
                    loginBtn.Text = "Log In";
                }
            };
            view.AddView(loginBtn);

            pInput.EditorAction += (_, e) =>
            {
                if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                    e.ActionId == global::Android.Views.InputMethods.ImeAction.Go ||
                    (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
                {
                    loginBtn.PerformClick();
                }
            };

            tfaInput.EditorAction += (_, e) =>
            {
                if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                    e.ActionId == global::Android.Views.InputMethods.ImeAction.Go ||
                    (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
                {
                    loginBtn.PerformClick();
                }
            };

            var regBtn = LauncherUiHelper.CreateButton(this, "Register SS14 Account (Web)", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11.5f, false, 34, 3f);
            regBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(34 * density))
            {
                TopMargin = (int)(6 * density)
            };
            regBtn.Click += (_, _) => OpenUrl("https://account.spacestation14.com/Identity/Account/Register");
            view.AddView(regBtn);

            view.AddView(LauncherUiHelper.CreateSectionTitle(this, "Or Play as Guest", 12, 6));

            var guestInput = LauncherUiHelper.CreateInput(
                this,
                "Guest Player Name",
                _storage.Data.GuestUsername,
                global::Android.Text.InputTypes.ClassText,
                global::Android.Views.InputMethods.ImeAction.Done);
            view.AddView(guestInput);

            var guestSaveBtn = LauncherUiHelper.CreateButton(this, "Save Guest Name", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11.5f, true, 34, 3f);
            guestSaveBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(34 * density))
            {
                TopMargin = (int)(8 * density)
            };
            guestSaveBtn.Click += (_, _) =>
            {
                HideKeyboard(guestInput);
                _storage.SetGuestUsername(guestInput.Text ?? "AndroidPlayer");
                UpdateAccountButton();
                Toast.MakeText(this, "Guest name saved", ToastLength.Short)?.Show();
                modal?.Dismiss();
            };
            guestInput.EditorAction += (_, e) =>
            {
                if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                    e.ActionId == global::Android.Views.InputMethods.ImeAction.Go ||
                    (e.Event?.KeyCode == global::Android.Views.Keycode.Enter && e.Event.Action == global::Android.Views.KeyEventActions.Down))
                {
                    guestSaveBtn.PerformClick();
                }
            };
            view.AddView(guestSaveBtn);
        }

        modal = LauncherUiHelper.CreateThemedModal(
            this,
            "Space Station 14 Account",
            view,
            [new LauncherUiHelper.ModalAction("Close", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss())],
            maxWidthDp: 460);
    }

    private void SaveControlsStateToPrefs(ISharedPreferences? prefs, MobileLayoutState state)
    {
        var serialized = MobileControlsLayoutCodec.SerializeState(state);
        var ed = prefs?.Edit();
        ed?.PutString("mobile_layout", serialized);
        ed?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks);
        ed?.Apply();
        MainActivity.LaunchCVars["mobile.controls_layout"] = serialized;
    }

    private void ShowSettingsDialog()
    {
        var prefs = GetSharedPreferences("ss14_mobile_config", FileCreationMode.Private);
        var filesDir = FilesDir?.AbsolutePath;
        MobileControlsLayoutCodec.SyncFromClientConfigIfNewer(prefs, filesDir);
        var state = MobileControlsLayoutCodec.LoadState(prefs, this, filesDir);
        var density = Resources?.DisplayMetrics?.Density ?? 1f;

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding((int)(14 * density), (int)(10 * density), (int)(14 * density), (int)(10 * density));

        var tabBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        tabBar.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(8 * density)
        };

        var tabLayoutBtn = LauncherUiHelper.CreateButton(this, "Layout Editor", LauncherTheme.ControlHigh, Color.White, null, 11f, true, 30, 3f);
        var tabButtonsBtn = LauncherUiHelper.CreateButton(this, "Buttons & Keys", LauncherTheme.ControlMid, LauncherTheme.SubText, null, 11f, true, 30, 3f);
        var tabTuningBtn = LauncherUiHelper.CreateButton(this, "Sensitivity & Video", LauncherTheme.ControlMid, LauncherTheme.SubText, null, 11f, true, 30, 3f);

        foreach (var (tb, margin) in new[] { (tabLayoutBtn, 6), (tabButtonsBtn, 6), (tabTuningBtn, 0) })
        {
            tb.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1f)
            {
                RightMargin = LauncherTheme.Dp(margin)
            };
            tabBar.AddView(tb);
        }
        root.AddView(tabBar);

        var contentHost = new FrameLayout(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        root.AddView(contentHost);

        // --- TAB 1: Interactive Layout Editor (2-column split: canvas left, inspector/tools right) ---
        var layoutTab = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };

        var previewCanvas = new HudPreviewCanvas(this, state)
        {
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1.55f)
            {
                RightMargin = LauncherTheme.Dp(8)
            }
        };
        layoutTab.AddView(previewCanvas);

        var sideScroll = new ScrollView(this)
        {
            FillViewport = true,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 0.85f)
        };
        var sideCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        sideScroll.AddView(sideCol);
        layoutTab.AddView(sideScroll);

        var selectedCard = new LinearLayout(this) { Orientation = Orientation.Vertical };
        selectedCard.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        selectedCard.SetPadding((int)(10 * density), (int)(7 * density), (int)(10 * density), (int)(7 * density));
        selectedCard.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(6 * density)
        };
        selectedCard.AddView(LauncherUiHelper.CreateSectionTitle(this, "Selected Control", 0, 2));

        var selectedInfoTv = new TextView(this)
        {
            TextSize = 11,
            Typeface = Typeface.DefaultBold
        };
        selectedInfoTv.SetTextColor(LauncherTheme.Foreground);
        selectedCard.AddView(selectedInfoTv);
        sideCol.AddView(selectedCard);

        var editRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        editRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(5 * density)
        };
        var selEditBtn = LauncherUiHelper.CreateButton(this, "Edit", LauncherTheme.ControlHigh, Color.White, null, 10.5f, true, 30, 3f);
        var selToggleBtn = LauncherUiHelper.CreateButton(this, "Hide", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 10.5f, false, 30, 3f);
        selEditBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1.1f) { RightMargin = LauncherTheme.Dp(5) };
        selToggleBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 0.9f);
        editRow.AddView(selEditBtn);
        editRow.AddView(selToggleBtn);
        sideCol.AddView(editRow);

        var sizeRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        sizeRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(5 * density)
        };
        var selMinusBtn = LauncherUiHelper.CreateButton(this, "Size -", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 10.5f, false, 30, 3f);
        var selPlusBtn = LauncherUiHelper.CreateButton(this, "Size +", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 10.5f, false, 30, 3f);
        selMinusBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1f) { RightMargin = LauncherTheme.Dp(5) };
        selPlusBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1f);
        sizeRow.AddView(selMinusBtn);
        sizeRow.AddView(selPlusBtn);
        sideCol.AddView(sizeRow);

        var utilRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        utilRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(5 * density)
        };
        var snapBtn = LauncherUiHelper.CreateButton(this, "Snap: ON", LauncherTheme.ControlHigh, Color.White, null, 10.5f, true, 30, 3f);
        snapBtn.Click += (_, _) =>
        {
            previewCanvas.SnapToGrid = !previewCanvas.SnapToGrid;
            snapBtn.Text = previewCanvas.SnapToGrid ? "Snap: ON" : "Snap: OFF";
            snapBtn.Background = LauncherTheme.CreateBox(previewCanvas.SnapToGrid ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3);
            snapBtn.SetTextColor(previewCanvas.SnapToGrid ? Color.White : LauncherTheme.SubText);
            previewCanvas.Invalidate();
        };
        var quickResetPosBtn = LauncherUiHelper.CreateButton(this, "Reset", LauncherTheme.ControlMid, LauncherTheme.SubText, null, 10.5f, false, 30, 3f);
        snapBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1.1f) { RightMargin = LauncherTheme.Dp(5) };
        quickResetPosBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 0.9f);
        utilRow.AddView(snapBtn);
        utilRow.AddView(quickResetPosBtn);
        sideCol.AddView(utilRow);

        var quickAddBtn = LauncherUiHelper.CreateButton(this, "+ Add Custom Button", LauncherTheme.ControlMid, LauncherTheme.NanoGold, LauncherTheme.AccentBorder, 10.5f, true, 32, 3f);
        quickAddBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(32))
        {
            BottomMargin = (int)(6 * density)
        };
        sideCol.AddView(quickAddBtn);

        var layoutTip = LauncherUiHelper.CreateBodyText(
            this,
            "Drag stick or buttons on the canvas. Dashed boxes mark in-game HUD/chat safe zones.",
            9.5f,
            LauncherTheme.SubText);
        sideCol.AddView(layoutTip);

        // --- TAB 2: Buttons & Keys List ---
        var buttonsTab = new ScrollView(this) { FillViewport = true, Visibility = ViewStates.Gone };
        var buttonsCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        buttonsTab.AddView(buttonsCol);

        var buttonsContainer = new LinearLayout(this) { Orientation = Orientation.Vertical };
        buttonsCol.AddView(buttonsContainer);

        var buttonsBottomRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        buttonsBottomRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * density)
        };
        var addListBtn = LauncherUiHelper.CreateButton(this, "+ Add Custom Button", LauncherTheme.ControlHigh, Color.White, null, 11f, true, 34, 3f);
        addListBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(34), 1.1f) { RightMargin = LauncherTheme.Dp(6) };
        var resetAllBtn = LauncherUiHelper.CreateButton(this, "Reset All to Default", LauncherTheme.ControlMid, LauncherTheme.SubText, null, 11f, false, 34, 3f);
        resetAllBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(34), 1f);
        buttonsBottomRow.AddView(addListBtn);
        buttonsBottomRow.AddView(resetAllBtn);
        buttonsCol.AddView(buttonsBottomRow);

        // --- TAB 3: Sensitivity & Video ---
        var tuningTab = new ScrollView(this) { FillViewport = true, Visibility = ViewStates.Gone };
        var tuningCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        tuningTab.AddView(tuningCol);

        tuningCol.AddView(LauncherUiHelper.CreateSectionTitle(this, "Touch Controls Tuning", 0, 6));

        var touchEnabled = prefs?.GetBoolean("mobile_touch_enabled", true) ?? true;
        var touchRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        touchRow.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        touchRow.SetGravity(GravityFlags.CenterVertical);
        touchRow.SetPadding((int)(12 * density), (int)(8 * density), (int)(12 * density), (int)(8 * density));
        touchRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(6 * density)
        };
        var touchLabel = LauncherUiHelper.CreateBodyText(this, "On-Screen Touch Controls", 12f, LauncherTheme.Foreground);
        touchLabel.Typeface = Typeface.DefaultBold;
        touchLabel.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        touchRow.AddView(touchLabel);
        var touchToggleBtn = LauncherUiHelper.CreateButton(
            this,
            touchEnabled ? "Enabled" : "Disabled",
            touchEnabled ? LauncherTheme.ControlHigh : LauncherTheme.ControlDanger,
            Color.White,
            null,
            11f,
            true,
            28,
            3f);
        touchToggleBtn.Click += (_, _) =>
        {
            touchEnabled = !touchEnabled;
            prefs?.Edit()?.PutBoolean("mobile_touch_enabled", touchEnabled)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
            MainActivity.LaunchCVars["mobile.touch_controls"] = touchEnabled ? "true" : "false";
            touchToggleBtn.Text = touchEnabled ? "Enabled" : "Disabled";
            touchToggleBtn.Background = LauncherTheme.CreateBox(touchEnabled ? LauncherTheme.ControlHigh : LauncherTheme.ControlDanger, 3);
        };
        touchRow.AddView(touchToggleBtn);
        tuningCol.AddView(touchRow);

        var floatingStick = prefs?.GetBoolean("mobile_floating_stick", true) ?? true;
        var floatRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        floatRow.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        floatRow.SetGravity(GravityFlags.CenterVertical);
        floatRow.SetPadding((int)(12 * density), (int)(8 * density), (int)(12 * density), (int)(8 * density));
        floatRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(6 * density)
        };
        var floatLabel = LauncherUiHelper.CreateBodyText(this, "Floating Dynamic Thumbstick", 12f, LauncherTheme.Foreground);
        floatLabel.Typeface = Typeface.DefaultBold;
        floatLabel.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        floatRow.AddView(floatLabel);
        var floatToggleBtn = LauncherUiHelper.CreateButton(
            this,
            floatingStick ? "Enabled" : "Fixed",
            floatingStick ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid,
            Color.White,
            null,
            11f,
            true,
            28,
            3f);
        floatToggleBtn.Click += (_, _) =>
        {
            floatingStick = !floatingStick;
            prefs?.Edit()?.PutBoolean("mobile_floating_stick", floatingStick)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
            MainActivity.LaunchCVars["mobile.floating_stick"] = floatingStick ? "true" : "false";
            floatToggleBtn.Text = floatingStick ? "Enabled" : "Fixed";
            floatToggleBtn.Background = LauncherTheme.CreateBox(floatingStick ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3);
        };
        floatRow.AddView(floatToggleBtn);
        tuningCol.AddView(floatRow);

        tuningCol.AddView(LauncherUiHelper.CreateSliderRow(
            this,
            "Controls Scale",
            "Overall size of on-screen action buttons",
            0.8f, 2.8f, 0.05f,
            state.ControlsScale,
            v => $"{MathF.Round(v * 100)}%",
            val =>
            {
                state.ControlsScale = val;
                state.StickDiameter = MobileControlsLayoutCodec.ComputeStickDiameter(state.ViewportSize, val, state.StickScale);
                prefs?.Edit()?.PutFloat("mobile_scale", val)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
                MainActivity.LaunchCVars["mobile.controls_scale"] = val.ToString("F2", CultureInfo.InvariantCulture);
                previewCanvas.Invalidate();
            }));

        tuningCol.AddView(LauncherUiHelper.CreateSliderRow(
            this,
            "Controls Opacity",
            "Transparency of joystick and overlay buttons",
            0.3f, 1.0f, 0.05f,
            state.ControlsOpacity,
            v => $"{MathF.Round(v * 100)}%",
            val =>
            {
                state.ControlsOpacity = val;
                prefs?.Edit()?.PutFloat("mobile_opacity", val)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
                MainActivity.LaunchCVars["mobile.controls_opacity"] = val.ToString("F2", CultureInfo.InvariantCulture);
                previewCanvas.Invalidate();
            }));

        tuningCol.AddView(LauncherUiHelper.CreateSliderRow(
            this,
            "Joystick Scale",
            "Radius multiplier for virtual movement stick",
            0.6f, 1.6f, 0.05f,
            state.StickScale,
            v => $"{MathF.Round(v * 100)}%",
            val =>
            {
                state.StickScale = val;
                state.StickDiameter = MobileControlsLayoutCodec.ComputeStickDiameter(state.ViewportSize, state.ControlsScale, val);
                prefs?.Edit()?.PutFloat("mobile_stick_scale", val)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
                MainActivity.LaunchCVars["mobile.thumbstick_scale"] = val.ToString("F2", CultureInfo.InvariantCulture);
                previewCanvas.Invalidate();
            }));

        tuningCol.AddView(LauncherUiHelper.CreateSectionTitle(this, "Display & Performance", 8, 6));

        var currentGuiScale = prefs?.GetFloat("gui_scale", 1.0f) ?? 1.0f;
        tuningCol.AddView(LauncherUiHelper.CreateSliderRow(
            this,
            "In-Game UI Scale",
            "Scale of chat, inventory, windows and menus",
            0.75f, 1.5f, 0.05f,
            currentGuiScale,
            v => $"{MathF.Round(v * 100)}%",
            val =>
            {
                prefs?.Edit()?.PutFloat("gui_scale", val)?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
                MainActivity.LaunchCVars["display.uiScale"] = val.ToString("F2", CultureInfo.InvariantCulture);
            }));

        var resCard = new LinearLayout(this) { Orientation = Orientation.Vertical };
        resCard.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        resCard.SetPadding((int)(12 * density), (int)(9 * density), (int)(12 * density), (int)(9 * density));
        resCard.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(6 * density)
        };
        var resLabel = LauncherUiHelper.CreateBodyText(this, "Render Surface Resolution", 12f, LauncherTheme.Foreground);
        resLabel.Typeface = Typeface.DefaultBold;
        resCard.AddView(resLabel);

        var currentRes = prefs?.GetString("display_resolution", "native") ?? "native";
        var resBtnsLayout = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        resBtnsLayout.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * density)
        };
        var resBtnList = new List<Button>();
        foreach (var (text, val) in new (string text, string val)[] { ("Native", "native"), ("900p", "900p"), ("720p", "720p") })
        {
            var isSel = currentRes == val;
            var btn = LauncherUiHelper.CreateButton(this, text, isSel ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, isSel ? Color.White : LauncherTheme.Foreground, null, 11f, true, 30, 3f);
            btn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1f) { RightMargin = LauncherTheme.Dp(4) };
            btn.Click += (_, _) =>
            {
                currentRes = val;
                prefs?.Edit()?.PutString("display_resolution", val)?.Apply();
                foreach (var b in resBtnList)
                {
                    var active = b == btn;
                    b.Background = LauncherTheme.CreateBox(active ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3);
                    b.SetTextColor(active ? Color.White : LauncherTheme.Foreground);
                }
            };
            resBtnList.Add(btn);
            resBtnsLayout.AddView(btn);
        }
        resCard.AddView(resBtnsLayout);
        tuningCol.AddView(resCard);

        var gfxCard = new LinearLayout(this) { Orientation = Orientation.Vertical };
        gfxCard.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        gfxCard.SetPadding((int)(12 * density), (int)(9 * density), (int)(12 * density), (int)(9 * density));
        gfxCard.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(6 * density)
        };
        var gfxLabel = LauncherUiHelper.CreateBodyText(this, "Lighting & Graphics", 12f, LauncherTheme.Foreground);
        gfxLabel.Typeface = Typeface.DefaultBold;
        gfxCard.AddView(gfxLabel);

        var currentGfx = prefs?.GetString("graphics_profile", "fast") ?? "fast";
        var gfxBtnsLayout = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        gfxBtnsLayout.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * density)
        };
        var gfxBtnList = new List<Button>();
        foreach (var (text, val) in new (string text, string val)[] { ("Fast (FPS)", "fast"), ("Balanced", "balanced") })
        {
            var isSel = currentGfx == val;
            var btn = LauncherUiHelper.CreateButton(this, text, isSel ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, isSel ? Color.White : LauncherTheme.Foreground, null, 11f, true, 30, 3f);
            btn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(30), 1f) { RightMargin = LauncherTheme.Dp(4) };
            btn.Click += (_, _) =>
            {
                currentGfx = val;
                prefs?.Edit()?.PutString("graphics_profile", val)?.Apply();
                foreach (var b in gfxBtnList)
                {
                    var active = b == btn;
                    b.Background = LauncherTheme.CreateBox(active ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3);
                    b.SetTextColor(active ? Color.White : LauncherTheme.Foreground);
                }
            };
            gfxBtnList.Add(btn);
            gfxBtnsLayout.AddView(btn);
        }
        gfxCard.AddView(gfxBtnsLayout);
        tuningCol.AddView(gfxCard);

        tuningCol.AddView(LauncherUiHelper.CreateSectionTitle(this, "Storage & Cache", 8, 6));
        var cacheSizeBytes = ContentCacheManager.GetTotalCacheSizeBytes(this);
        var clearCacheBtn = LauncherUiHelper.CreateButton(
            this,
            $"Clear Server Cache ({ContentCacheManager.FormatBytes(cacheSizeBytes)})",
            LauncherTheme.ControlDanger,
            Color.White,
            null,
            11.5f,
            true,
            34,
            3f);
        clearCacheBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(34));
        clearCacheBtn.Click += (_, _) =>
        {
            var freed = ContentCacheManager.ClearAllCache(this, _storage);
            clearCacheBtn.Text = "Clear Server Cache (0 MB)";
            Toast.MakeText(this, $"Cleared {ContentCacheManager.FormatBytes(freed)} of server assets", ToastLength.Short)?.Show();
        };
        tuningCol.AddView(clearCacheBtn);

        contentHost.AddView(layoutTab);
        contentHost.AddView(buttonsTab);
        contentHost.AddView(tuningTab);

        void UpdateSelectedInfo()
        {
            if (previewCanvas.SelectedId == "stick")
            {
                var sp = state.StickCustomPosition ?? state.StickDefaultPosition;
                selectedInfoTv.Text = $"STICK (Joystick) • X:{sp.X:F0} Y:{sp.Y:F0}";
                selEditBtn.Enabled = false;
                selEditBtn.Alpha = 0.45f;
                selToggleBtn.Enabled = false;
                selToggleBtn.Alpha = 0.45f;
                selMinusBtn.Enabled = false;
                selMinusBtn.Alpha = 0.45f;
                selPlusBtn.Enabled = false;
                selPlusBtn.Alpha = 0.45f;
                return;
            }

            var sel = state.Buttons.Find(b => b.Id == previewCanvas.SelectedId && !b.IsDeleted)
                      ?? state.Buttons.FirstOrDefault(b => !b.IsDeleted);
            if (sel == null)
            {
                selectedInfoTv.Text = "No active button selected";
                return;
            }
            previewCanvas.SelectedId = sel.Id;
            selectedInfoTv.Text = $"{sel.Label} [{sel.Key}] • {sel.Size:F0}px • ({sel.X:F0}, {sel.Y:F0})";
            selEditBtn.Enabled = true;
            selEditBtn.Alpha = 1f;
            selToggleBtn.Enabled = true;
            selToggleBtn.Alpha = 1f;
            selToggleBtn.Text = sel.IsCustom ? "Delete" : "Hide";
            selMinusBtn.Enabled = true;
            selMinusBtn.Alpha = 1f;
            selPlusBtn.Enabled = true;
            selPlusBtn.Alpha = 1f;
        }

        void PopulateButtonsList()
        {
            buttonsContainer.RemoveAllViews();
            foreach (var b in state.Buttons)
            {
                var card = new LinearLayout(this)
                {
                    Orientation = Orientation.Horizontal,
                    BaselineAligned = false
                };
                card.Background = LauncherTheme.CreateBox(b.IsDeleted ? LauncherTheme.HeaderBackground : LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
                card.SetGravity(GravityFlags.CenterVertical);
                card.SetPadding((int)(10 * density), (int)(6 * density), (int)(10 * density), (int)(6 * density));
                card.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = (int)(4 * density)
                };

                var dot = new View(this);
                dot.Background = LauncherTheme.CreateBox(b.Accent, 6);
                dot.LayoutParameters = new LinearLayout.LayoutParams(LauncherTheme.Dp(10), LauncherTheme.Dp(10))
                {
                    RightMargin = LauncherTheme.Dp(8)
                };
                card.AddView(dot);

                var textCol = new LinearLayout(this)
                {
                    Orientation = Orientation.Vertical,
                    LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                };
                var title = LauncherUiHelper.CreateBodyText(this, b.Label + (b.IsDeleted ? " (Hidden)" : ""), 12f, b.IsDeleted ? LauncherTheme.SubText : LauncherTheme.Foreground);
                title.Typeface = Typeface.DefaultBold;
                textCol.AddView(title);
                var subtitle = LauncherUiHelper.CreateBodyText(this, $"Key: {b.Key} | Size: {b.Size:F0}px | Pos: {b.X:F0},{b.Y:F0}" + (b.IsCustom ? " | Custom" : ""), 10f, LauncherTheme.SubText);
                textCol.AddView(subtitle);
                card.AddView(textCol);

                var curBtn = b;
                var editBtn = LauncherUiHelper.CreateButton(this, "Edit", LauncherTheme.ControlHigh, Color.White, null, 10f, true, 28, 3f);
                editBtn.LayoutParameters = new LinearLayout.LayoutParams(LauncherTheme.Dp(54), LauncherTheme.Dp(28)) { RightMargin = LauncherTheme.Dp(4) };
                editBtn.Click += (_, _) => ShowButtonEditorModal(curBtn, _ =>
                {
                    SaveControlsStateToPrefs(prefs, state);
                    PopulateButtonsList();
                    previewCanvas.Invalidate();
                    UpdateSelectedInfo();
                });
                card.AddView(editBtn);

                var toggleBtn = LauncherUiHelper.CreateButton(
                    this,
                    curBtn.IsDeleted ? "Show" : (curBtn.IsCustom ? "Del" : "Hide"),
                    curBtn.IsDeleted ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid,
                    curBtn.IsDeleted ? Color.White : LauncherTheme.SubText,
                    null,
                    10f,
                    true,
                    28,
                    3f);
                toggleBtn.LayoutParameters = new LinearLayout.LayoutParams(LauncherTheme.Dp(54), LauncherTheme.Dp(28));
                toggleBtn.Click += (_, _) =>
                {
                    if (curBtn.IsCustom && !curBtn.IsDeleted)
                        state.Buttons.Remove(curBtn);
                    else
                        curBtn.IsDeleted = !curBtn.IsDeleted;
                    SaveControlsStateToPrefs(prefs, state);
                    PopulateButtonsList();
                    previewCanvas.Invalidate();
                    UpdateSelectedInfo();
                };
                card.AddView(toggleBtn);
                buttonsContainer.AddView(card);
            }
        }

        previewCanvas.OnSelectionChanged = _ => UpdateSelectedInfo();
        previewCanvas.OnLayoutCommitted = () =>
        {
            SaveControlsStateToPrefs(prefs, state);
            PopulateButtonsList();
            UpdateSelectedInfo();
        };

        selEditBtn.Click += (_, _) =>
        {
            var sel = state.Buttons.Find(b => b.Id == previewCanvas.SelectedId && !b.IsDeleted);
            if (sel == null) return;
            ShowButtonEditorModal(sel, _ =>
            {
                SaveControlsStateToPrefs(prefs, state);
                PopulateButtonsList();
                previewCanvas.Invalidate();
                UpdateSelectedInfo();
            });
        };

        selToggleBtn.Click += (_, _) =>
        {
            var sel = state.Buttons.Find(b => b.Id == previewCanvas.SelectedId && !b.IsDeleted);
            if (sel == null) return;
            if (sel.IsCustom)
                state.Buttons.Remove(sel);
            else
                sel.IsDeleted = true;
            SaveControlsStateToPrefs(prefs, state);
            PopulateButtonsList();
            previewCanvas.Invalidate();
            UpdateSelectedInfo();
        };

        void AdjustSelectedSize(float delta)
        {
            var sel = state.Buttons.Find(b => b.Id == previewCanvas.SelectedId && !b.IsDeleted);
            if (sel == null) return;
            sel.Size = Math.Clamp(sel.Size + delta, 40f, 180f);
            sel.HasCustomSize = true;
            SaveControlsStateToPrefs(prefs, state);
            PopulateButtonsList();
            previewCanvas.Invalidate();
            UpdateSelectedInfo();
        }

        selMinusBtn.Click += (_, _) => AdjustSelectedSize(-6f);
        selPlusBtn.Click += (_, _) => AdjustSelectedSize(6f);

        void HandleAddNewButton()
        {
            ShowButtonEditorModal(null, created =>
            {
                created.X = Math.Clamp(state.ViewportSize.X * 0.5f - created.Size * 0.5f, 0f, state.ViewportSize.X);
                created.Y = Math.Clamp(state.ViewportSize.Y * 0.5f - created.Size * 0.5f, 0f, state.ViewportSize.Y);
                state.Buttons.Add(created);
                previewCanvas.SelectedId = created.Id;
                SaveControlsStateToPrefs(prefs, state);
                PopulateButtonsList();
                previewCanvas.Invalidate();
                UpdateSelectedInfo();
            });
        }

        void HandleResetAll()
        {
            prefs?.Edit()?.Remove("mobile_layout")?.PutLong("mobile_last_launcher_edit_ticks", DateTime.UtcNow.Ticks)?.Apply();
            MainActivity.LaunchCVars["mobile.controls_layout"] = "";
            var fresh = MobileControlsLayoutCodec.LoadState(prefs, this, filesDir);
            state.StickCustomPosition = null;
            state.StickDefaultPosition = fresh.StickDefaultPosition;
            state.Buttons.Clear();
            state.Buttons.AddRange(fresh.Buttons);
            previewCanvas.SelectedId = "use";
            PopulateButtonsList();
            previewCanvas.Invalidate();
            UpdateSelectedInfo();
            Toast.MakeText(this, "Controls layout reset to default", ToastLength.Short)?.Show();
        }

        quickAddBtn.Click += (_, _) => HandleAddNewButton();
        addListBtn.Click += (_, _) => HandleAddNewButton();
        quickResetPosBtn.Click += (_, _) => HandleResetAll();
        resetAllBtn.Click += (_, _) => HandleResetAll();

        void SwitchSettingsTab(int idx)
        {
            layoutTab.Visibility = idx == 0 ? ViewStates.Visible : ViewStates.Gone;
            buttonsTab.Visibility = idx == 1 ? ViewStates.Visible : ViewStates.Gone;
            tuningTab.Visibility = idx == 2 ? ViewStates.Visible : ViewStates.Gone;

            Button[] tabs = [tabLayoutBtn, tabButtonsBtn, tabTuningBtn];
            for (var i = 0; i < tabs.Length; i++)
            {
                var active = i == idx;
                tabs[i].Background = LauncherTheme.CreateBox(active ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3);
                tabs[i].SetTextColor(active ? Color.White : LauncherTheme.SubText);
            }
        }

        tabLayoutBtn.Click += (_, _) => SwitchSettingsTab(0);
        tabButtonsBtn.Click += (_, _) => SwitchSettingsTab(1);
        tabTuningBtn.Click += (_, _) => SwitchSettingsTab(2);

        PopulateButtonsList();
        UpdateSelectedInfo();

        LauncherUiHelper.CreateThemedModal(
            this,
            "Controls & Settings",
            root,
            [new LauncherUiHelper.ModalAction("Done", LauncherTheme.ControlHigh, Color.White, d => d.Dismiss())],
            widthFraction: 0.92f,
            maxWidthDp: 820,
            wrapBodyInScroll: false,
            heightFraction: 0.90f);
    }

    private void ShowButtonEditorModal(MobileButtonConfig? existing, Action<MobileButtonConfig> onSaved)
    {
        var isNew = existing == null;
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
        view.SetPadding((int)(16 * density), (int)(12 * density), (int)(16 * density), (int)(12 * density));

        view.AddView(LauncherUiHelper.CreateSectionTitle(this, "Button Label", 0, 4));
        var nameInput = LauncherUiHelper.CreateInput(this, "Label (e.g. USE, TAB, E)", existing?.Label ?? "E");
        view.AddView(nameInput);

        view.AddView(LauncherUiHelper.CreateSectionTitle(this, "Key Code / Action", 10, 4));
        var keyInput = LauncherUiHelper.CreateInput(this, "Key (E, Z, Q, Space, Shift, Control, Alt, Tab, 1-4)", existing?.Key ?? "E");
        view.AddView(keyInput);

        var lastQuickKey = existing?.Key ?? "E";
        var presetRows = new (string Label, string Key)[][]
        {
            [("Use (Z)", "Z"), ("Inter (E)", "E"), ("Hand (X)", "X"), ("Drop (Q)", "Q"), ("Bag (V)", "V")],
            [("Combat (1)", "Num1"), ("Hotkey 2", "Num2"), ("Hotkey 3", "Num3"), ("Point (O)", "O"), ("Chat (T)", "T")],
            [("Flash (F)", "F"), ("Swap (X)", "X"), ("Radio (;)", "Semicolon"), ("Space", "Space"), ("Tab", "Tab")],
            [("Shift", "Shift"), ("Control", "Control"), ("Alt", "Alt"), ("Escape", "Escape"), ("Return", "Return")]
        };

        view.AddView(LauncherUiHelper.CreateSectionTitle(this, "Quick Action Presets", 10, 4));
        foreach (var row in presetRows)
        {
            var rowLayout = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            rowLayout.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = (int)(4 * density)
            };
            for (var i = 0; i < row.Length; i++)
            {
                var (pLabel, pKey) = row[i];
                var qBtn = LauncherUiHelper.CreateButton(this, pLabel, LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 9.5f, false, 28, 2f);
                qBtn.SetPadding(LauncherTheme.Dp(4), 0, LauncherTheme.Dp(4), 0);
                qBtn.LayoutParameters = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(28), 1f)
                {
                    RightMargin = i < row.Length - 1 ? LauncherTheme.Dp(4) : 0
                };
                qBtn.Click += (_, _) =>
                {
                    keyInput.Text = pKey;
                    var shortName = pLabel.Contains('(') ? pLabel.Substring(0, pLabel.IndexOf('(')).Trim().ToUpperInvariant() : pLabel.ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(nameInput.Text) || nameInput.Text == lastQuickKey)
                        nameInput.Text = shortName;
                    lastQuickKey = shortName;
                };
                rowLayout.AddView(qBtn);
            }
            view.AddView(rowLayout);
        }

        var selectedSize = existing?.Size ?? 96f;
        view.AddView(LauncherUiHelper.CreateSliderRow(
            this,
            "Button Size",
            "Diameter in logical UI pixels",
            40f, 180f, 4f,
            selectedSize,
            v => $"{v:F0} px",
            val => selectedSize = val));

        LauncherUiHelper.CreateThemedModal(
            this,
            isNew ? "Add Screen Button" : $"Edit Button: {existing!.Label}",
            view,
            [
                new LauncherUiHelper.ModalAction("Cancel", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss(), 0.8f),
                new LauncherUiHelper.ModalAction(isNew ? "Add Button" : "Save", LauncherTheme.ControlHigh, Color.White, d =>
                {
                    var btnText = string.IsNullOrWhiteSpace(nameInput.Text) ? "BTN" : nameInput.Text.Trim();
                    var btnKey = string.IsNullOrWhiteSpace(keyInput.Text) ? btnText : keyInput.Text.Trim();
                    var target = existing ?? new MobileButtonConfig
                    {
                        Id = $"custom_{Guid.NewGuid().ToString()[..6]}",
                        IsCustom = true,
                        Accent = LauncherTheme.NanoGold
                    };
                    target.Label = btnText;
                    target.Key = btnKey;
                    target.Size = selectedSize;
                    target.HasCustomSize = true;
                    onSaved(target);
                    Toast.MakeText(this, isNew ? $"Button \"{btnText}\" added" : $"Saved \"{btnText}\"", ToastLength.Short)?.Show();
                    d.Dismiss();
                }, 1.2f)
            ],
            widthFraction: 0.84f,
            maxWidthDp: 560);
    }

    private async Task StartConnectingAsync(string address)
    {
        _storage.SetLastServer(address);
        _overlayBox.Visibility = ViewStates.Visible;
        _overlayProgress.Indeterminate = true;
        _overlayText.Text = "Resolving server build info...";
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        try
        {
            if (!UriHelper.TryParseSs14Uri(address, out var parsedAddress))
            {
                throw new FormatException($"Invalid server address: {address}");
            }

            ServerInfo? serverInfo = null;
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                if (attempt > 1)
                {
                    _overlayText.Text = "Server preparing content, retrying...";
                    await Task.Delay(2000);
                }
                serverInfo = await _hubClient.FetchServerInfoAsync(address);
                if (serverInfo?.Build != null)
                    break;
            }

            var build = serverInfo?.Build;

            global::Android.Util.Log.Info("SS14Launcher", $"Server info: connectAddr={serverInfo?.ConnectAddress}, hasBuild={build != null}, acz={build?.Acz}, engineVer={build?.EngineVersion}, manifestHash={build?.ManifestHash}");

            if (build == null)
            {
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
                _overlayBox.Visibility = ViewStates.Gone;
                var errMsg = serverInfo == null
                    ? "Failed to reach server. Please ensure the server is online and try again."
                    : "Server did not provide build or content information.";
                global::Android.Util.Log.Warn("SS14Launcher", errMsg);
                Toast.MakeText(this, errMsg, ToastLength.Long)?.Show();
                return;
            }

            var (engineOk, forceFallback) = await EnsureEngineReadyAsync(build, address);
            if (!engineOk)
            {
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
                _overlayBox.Visibility = ViewStates.Gone;
                return;
            }

            var cacheDir = Path.Combine(FilesDir?.AbsolutePath ?? AppContext.BaseDirectory, "content_cache");
            Directory.CreateDirectory(cacheDir);
            var serverAddress = parsedAddress.ToString();
            var connectAddress = UriHelper.GetConnectAddress(serverInfo, parsedAddress);

            string? targetZip = null;

            var expectedHash = build.ManifestHash?.ToUpperInvariant() ?? build.Hash?.ToUpperInvariant();
            if (!string.IsNullOrEmpty(expectedHash))
            {
                var cachedZip = Path.Combine(cacheDir, $"{expectedHash}.zip");
                if (File.Exists(cachedZip) && new FileInfo(cachedZip).Length > 0)
                {
                    global::Android.Util.Log.Info("SS14Launcher", $"Found cached content zip: {cachedZip}");
                    targetZip = cachedZip;
                }
            }

            if (targetZip != null && File.Exists(targetZip))
            {
                ContentCacheManager.PurgeOldBuildForServer(this, _storage, serverAddress, connectAddress, targetZip);
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
                _overlayText.Text = "Launching game...";
                LaunchGameWithZip(targetZip, serverInfo, serverAddress, forceFallback);
                return;
            }

            _pendingServerInfo = serverInfo;
            _pendingServerAddress = serverAddress;
            _pendingForceFallback = forceFallback;

            _overlayProgress.Indeterminate = true;
            _overlayText.Text = "Downloading server content (check notification)...";

            var previousZipName = ContentCacheManager.FindDeltaBase(_storage, serverAddress, connectAddress, cacheDir);
            ContentDownloadService.Start(this, build, address, cacheDir, previousZipName, forceFallback);
        }
        catch (Exception ex)
        {
            Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
            _overlayBox.Visibility = ViewStates.Gone;
            global::Android.Util.Log.Error("SS14Launcher", $"StartConnectingAsync error: {ex}");
            RunOnUiThread(() =>
            {
                Toast.MakeText(this, $"Connection error: {ex.Message}", ToastLength.Long)?.Show();
            });
        }
    }

    private void OnServiceProgressChanged(int cur, int tot, string status)
    {
        RunOnUiThread(() =>
        {
            if (_overlayBox.Visibility != ViewStates.Visible)
            {
                _overlayBox.Visibility = ViewStates.Visible;
                Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            }

            _overlayProgress.Indeterminate = tot <= 0;
            if (tot > 0)
            {
                _overlayProgress.Max = tot;
                _overlayProgress.Progress = cur;
            }
            _overlayText.Text = status;
        });
    }

    private async Task<(bool Proceed, bool ForceFallback)> EnsureEngineReadyAsync(ServerBuildInfo build, string serverAddress)
    {
        if (string.IsNullOrWhiteSpace(build.EngineVersion))
            return (true, false);

        var filesDir = FilesDir?.AbsolutePath ?? AppContext.BaseDirectory;
        while (true)
        {
            var result = await _engineDownloader.ResolveOrDownloadAsync(
                filesDir,
                build.EngineVersion,
                build.ForkId,
                _storage.Data.EngineReleaseBaseUrl,
                OnServiceProgressChanged);

            if (result.Status == EngineResolveStatus.Available)
                return (true, false);

            var choice = await ShowMissingEngineDialogAsync(build, serverAddress, result);
            if (choice == 1)
                return (true, true);
            if (choice == 2)
                continue;
            return (false, false);
        }
    }

    private Task<int> ShowMissingEngineDialogAsync(ServerBuildInfo build, string serverAddress, EngineResolveResult result)
    {
        var tcs = new TaskCompletionSource<int>();
        RunOnUiThread(() =>
        {
            var density = Resources?.DisplayMetrics?.Density ?? 1f;
            var ver = build.EngineVersion ?? "unknown";
            var fork = string.IsNullOrWhiteSpace(build.ForkId) ? "none" : build.ForkId;
            var fallbackVer = MainActivity.BundledEngineVersion ?? "bundled";
            var isNetworkError = result.Status == EngineResolveStatus.NetworkError;

            var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
            view.SetPadding((int)(16 * density), (int)(12 * density), (int)(16 * density), (int)(12 * density));

            var msg = LauncherUiHelper.CreateBodyText(
                this,
                isNetworkError
                    ? $"Failed to download engine '{ver}'.\nYou can retry the download, launch anyway on the built-in fallback engine ({fallbackVer}), or cancel."
                    : $"Engine '{ver}' is not available for download yet.\nYou can try launching anyway on the built-in fallback engine ({fallbackVer}), or report this missing engine.",
                12f,
                LauncherTheme.Foreground);
            msg.SetPadding(0, 0, 0, (int)(10 * density));
            view.AddView(msg);

            var diagLines = $"Engine: {ver}\nFork: {fork}\nServer: {serverAddress}\nApp: {GetCurrentAppVersion()} (bundled {fallbackVer})";
            if (isNetworkError && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                diagLines += $"\nError: {result.ErrorMessage}";

            var diagView = LauncherUiHelper.CreateBodyText(this, diagLines, 11f, LauncherTheme.SubText);
            diagView.SetTextIsSelectable(true);
            diagView.Background = LauncherTheme.CreateBox(LauncherTheme.HeaderBackground, 3, LauncherTheme.Separator, 1);
            diagView.SetPadding((int)(10 * density), (int)(8 * density), (int)(10 * density), (int)(8 * density));
            view.AddView(diagView);

            LauncherUiHelper.CreateThemedModal(
                this,
                isNetworkError ? "Engine Download Failed" : "Engine Not Found",
                view,
                [
                    new LauncherUiHelper.ModalAction(
                        isNetworkError ? "Retry" : "Report Issue",
                        LauncherTheme.ControlMid,
                        LauncherTheme.Foreground,
                        d =>
                        {
                            d.Dismiss();
                            if (isNetworkError)
                            {
                                tcs.TrySetResult(2);
                            }
                            else
                            {
                                OpenMissingEngineIssue(ver, build.ForkId, serverAddress);
                                tcs.TrySetResult(0);
                            }
                        },
                        1.1f),
                    new LauncherUiHelper.ModalAction(
                        "Cancel",
                        LauncherTheme.RowAlternate,
                        LauncherTheme.Foreground,
                        d =>
                        {
                            d.Dismiss();
                            tcs.TrySetResult(0);
                        },
                        0.9f),
                    new LauncherUiHelper.ModalAction(
                        "Run Anyway",
                        LauncherTheme.ControlHigh,
                        Color.White,
                        d =>
                        {
                            d.Dismiss();
                            tcs.TrySetResult(1);
                        },
                        1.1f)
                ],
                cancelable: true,
                onCancel: () => tcs.TrySetResult(0),
                widthFraction: 0.86f,
                maxWidthDp: 560);
        });
        return tcs.Task;
    }

    private void OpenMissingEngineIssue(string engineVersion, string? forkId, string serverAddress)
    {
        try
        {
            var title = Uri.EscapeDataString($"Missing engine: {engineVersion}");
            var summary = CrashReporter.GetDeviceSummary().Trim();
            var body = Uri.EscapeDataString(
                $"### Missing Android Engine Request\n" +
                $"- **Engine Version:** `{engineVersion}`\n" +
                $"- **Fork ID:** `{(string.IsNullOrWhiteSpace(forkId) ? "none" : forkId)}`\n" +
                $"- **Server Address:** `{serverAddress}`\n\n" +
                $"```text\n{summary}\n```\n");
            var url = $"{LauncherData.DefaultIssuesNewUrl}?title={title}&body={body}";
            StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url)));
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("SS14Launcher", $"Failed to open issue URL: {ex.Message}");
            Toast.MakeText(this, "Could not open browser for GitHub issue.", ToastLength.Short)?.Show();
        }
    }

    private void OnServiceDownloadCompleted(string targetZip)
    {
        RunOnUiThread(() =>
        {
            var serverAddress = _pendingServerAddress ?? "";
            var connectAddress = UriHelper.TryParseSs14Uri(serverAddress, out var parsedAddress)
                ? UriHelper.GetConnectAddress(_pendingServerInfo, parsedAddress)
                : "";
            ContentCacheManager.PurgeOldBuildForServer(this, _storage, serverAddress, connectAddress, targetZip);
            Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
            _overlayText.Text = "Launching game...";
            LaunchGameWithZip(targetZip, _pendingServerInfo, serverAddress, _pendingForceFallback);
        });
    }

    private void OnServiceDownloadFailed(string error)
    {
        RunOnUiThread(() =>
        {
            Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
            _overlayBox.Visibility = ViewStates.Gone;
            Toast.MakeText(this, $"Download failed: {error}", ToastLength.Long)?.Show();
        });
    }

    private void LaunchGameWithZip(string? targetZip, ServerInfo? serverInfo, string ss14Address, bool forceFallback = false)
    {
        _overlayBox.Visibility = ViewStates.Gone;

        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        intent.PutExtra("force_fallback_engine", forceFallback);
        if (targetZip != null && File.Exists(targetZip))
        {
            intent.PutExtra("mount_zip", targetZip);
        }

        var parsedAddr = UriHelper.TryParseSs14Uri(ss14Address, out var pAddr) ? pAddr : new Uri("ss14://127.0.0.1:1212");
        var realConnectAddr = UriHelper.GetConnectAddress(serverInfo, parsedAddr);

        try
        {
            if (Uri.TryCreate(realConnectAddr, UriKind.Absolute, out var connUri) &&
                !System.Net.IPAddress.TryParse(connUri.Host, out _))
            {
                var addrs = System.Threading.Tasks.Task
                    .Run(() => Java.Net.InetAddress.GetAllByName(connUri.Host))
                    .WaitAsync(TimeSpan.FromSeconds(4))
                    .GetAwaiter()
                    .GetResult();
                if (addrs != null && addrs.Length > 0)
                {
                    var chosenAddr = addrs.FirstOrDefault(a => a is Java.Net.Inet4Address)?.HostAddress
                                     ?? addrs[0].HostAddress;
                    if (!string.IsNullOrEmpty(chosenAddr))
                    {
                        var pct = chosenAddr.IndexOf('%');
                        if (pct >= 0) chosenAddr = chosenAddr.Substring(0, pct);
                        var formattedHost = chosenAddr.Contains(':') ? $"[{chosenAddr}]" : chosenAddr;
                        var port = connUri.Port > 0 ? connUri.Port : 1212;
                        var path = string.IsNullOrEmpty(connUri.AbsolutePath) ? "/" : connUri.AbsolutePath;
                        realConnectAddr = $"{connUri.Scheme}://{formattedHost}:{port}{path}";
                        global::Android.Util.Log.Info("SS14Launcher", $"Pre-resolved '{connUri.Host}' -> '{chosenAddr}': {realConnectAddr}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("SS14Launcher", $"Pre-resolve DNS failed for {realConnectAddr}: {ex.Message}");
        }

        global::Android.Util.Log.Info("SS14Launcher", $"Launching MainActivity: connect_addr={realConnectAddr}, ss14_addr={ss14Address}, mount_zip={targetZip}");

        intent.PutExtra("connect_addr", realConnectAddr);
        intent.PutExtra("ss14_addr", ss14Address);
        if (serverInfo?.MobileLayoutRaw is { ValueKind: JsonValueKind.Object } mobileLayoutEl)
        {
            intent.PutExtra("server_mobile_layout", mobileLayoutEl.GetRawText());
        }

        var prefs = GetSharedPreferences("ss14_mobile_config", FileCreationMode.Private);
        if (prefs != null)
        {
            ApplyMobilePrefsToIntent(intent, prefs);
        }

        if (!string.IsNullOrEmpty(serverInfo?.Auth?.PublicKey))
        {
            intent.PutExtra("pubkey", serverInfo.Auth.PublicKey);
            Environment.SetEnvironmentVariable("ROBUST_AUTH_PUBKEY", serverInfo.Auth.PublicKey);
        }

        var build = serverInfo?.Build;
        if (build != null)
        {
            if (!string.IsNullOrEmpty(build.EngineVersion))
            {
                intent.PutExtra("engine_version", build.EngineVersion);
                intent.PutExtra("cvar_build_engine_version", build.EngineVersion);
                var cluster = MainActivity.DetectEngineCluster(build.EngineVersion, build.ForkId, FilesDir?.AbsolutePath, forceFallback);
                if (!string.IsNullOrEmpty(cluster))
                {
                    intent.PutExtra("engine_cluster", cluster);
                    MainActivity.EnsureEngineInstalled(FilesDir?.AbsolutePath, build.EngineVersion, build.ForkId, forceFallback);
                }
            }
            if (!string.IsNullOrEmpty(build.ManifestHash)) intent.PutExtra("cvar_build_manifest_hash", build.ManifestHash);
            if (!string.IsNullOrEmpty(build.ForkId)) intent.PutExtra("cvar_build_fork_id", build.ForkId);
            if (!string.IsNullOrEmpty(build.Version)) intent.PutExtra("cvar_build_version", build.Version);
            if (!string.IsNullOrEmpty(build.Hash)) intent.PutExtra("cvar_build_hash", build.Hash);
            if (!string.IsNullOrEmpty(build.DownloadUrl)) intent.PutExtra("cvar_build_download_url", build.DownloadUrl);
            if (!string.IsNullOrEmpty(build.ManifestUrl)) intent.PutExtra("cvar_build_manifest_url", build.ManifestUrl);
            if (!string.IsNullOrEmpty(build.ManifestDownloadUrl)) intent.PutExtra("cvar_build_manifest_download_url", build.ManifestDownloadUrl);
        }

        var acc = _storage.GetActiveAccount();
        if (acc != null && !string.IsNullOrEmpty(acc.Token))
        {
            intent.PutExtra("username", acc.Username);
            intent.PutExtra("token", acc.Token);
            intent.PutExtra("userid", acc.UserId);
            Environment.SetEnvironmentVariable("ROBUST_AUTH_TOKEN", acc.Token);
            Environment.SetEnvironmentVariable("ROBUST_AUTH_USERID", acc.UserId);
            Environment.SetEnvironmentVariable("ROBUST_AUTH_SERVER", "https://auth.spacestation14.com/");
        }
        else
        {
            string? fallbackUser = null;
            try
            {
                var authPath = Path.Combine(FilesDir?.AbsolutePath ?? "", "auth.json");
                if (File.Exists(authPath))
                {
                    var json = File.ReadAllText(authPath);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    var user = root.TryGetProperty("username", out var u) ? u.GetString() : null;
                    var token = root.TryGetProperty("token", out var t) ? t.GetString() : null;
                    var userid = root.TryGetProperty("userId", out var id) ? id.GetString() : (root.TryGetProperty("userid", out var id2) ? id2.GetString() : null);
                    if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(token))
                    {
                        fallbackUser = user;
                        intent.PutExtra("username", user);
                        intent.PutExtra("token", token);
                        if (!string.IsNullOrEmpty(userid)) intent.PutExtra("userid", userid);
                        Environment.SetEnvironmentVariable("ROBUST_AUTH_TOKEN", token);
                        if (!string.IsNullOrEmpty(userid)) Environment.SetEnvironmentVariable("ROBUST_AUTH_USERID", userid);
                        Environment.SetEnvironmentVariable("ROBUST_AUTH_SERVER", "https://auth.spacestation14.com/");
                    }
                }
            }
            catch {}

            if (fallbackUser == null)
            {
                intent.PutExtra("username", _storage.Data.GuestUsername);
            }
        }

        StartActivity(intent);
    }

    #region Crash Reporter
    // [SolomonNumb1] prompts user with crash diagnostics if previous game session terminated unexpectedly
    private void CheckForCrashAndPrompt()
    {
        try
        {
            if (!CrashReporter.HasNewCrash())
                return;
            RunOnUiThread(() =>
            {
                try
                {
                    var density = Resources?.DisplayMetrics?.Density ?? 1f;
                    var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
                    view.SetPadding((int)(18 * density), (int)(14 * density), (int)(18 * density), (int)(14 * density));
                    view.AddView(LauncherUiHelper.CreateBodyText(
                        this,
                        "The game crashed last time. You can view the crash report and share it with developers.\n\n" + CrashReporter.GetStatusLine(),
                        12f,
                        LauncherTheme.Foreground));
                    LauncherUiHelper.CreateThemedModal(
                        this,
                        "Last Session Crashed",
                        view,
                        [
                            new LauncherUiHelper.ModalAction("Dismiss", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => { CrashReporter.MarkSeen(); d.Dismiss(); }, 0.9f),
                            new LauncherUiHelper.ModalAction("View Report", LauncherTheme.ControlHigh, Color.White, d => { d.Dismiss(); ShowCrashReporterDialog(); }, 1.2f)
                        ],
                        onCancel: CrashReporter.MarkSeen,
                        widthFraction: 0.80f,
                        maxWidthDp: 500);
                }
                catch { }
            });
        }
        catch { }
    }

    private void ShowCrashReporterDialog()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        string report;
        try { report = CrashReporter.GetFullReport(); }
        catch (Exception ex) { report = $"Failed to load report: {ex.Message}"; }
        // Keep the on-screen preview short; Share sends the fuller text.
        var preview = report.Length > 15000
            ? "[... showing tail ...]\n" + report.Substring(report.Length - 15000)
            : report;

        var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
        view.SetPadding((int)(16 * density), (int)(12 * density), (int)(16 * density), (int)(12 * density));

        var status = LauncherUiHelper.CreateBodyText(this, CrashReporter.GetStatusLine(), 11f, LauncherTheme.SubText);
        status.SetPadding(0, 0, 0, (int)(8 * density));
        view.AddView(status);

        var btnRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        btnRow.SetPadding(0, 0, 0, (int)(8 * density));

        var logView = LauncherUiHelper.CreateBodyText(this, string.IsNullOrWhiteSpace(preview) ? "(empty)" : preview, 10f, LauncherTheme.Foreground);
        logView.SetTextIsSelectable(true);
        logView.Background = LauncherTheme.CreateBox(LauncherTheme.InputBackground, 4, LauncherTheme.Separator);
        logView.SetPadding((int)(10 * density), (int)(8 * density), (int)(10 * density), (int)(8 * density));

        var clearBtn = LauncherUiHelper.CreateButton(this, "Clear Logs", LauncherTheme.ControlDanger, Color.White, null, 11f, true, 32, 3f);
        clearBtn.LayoutParameters = new LinearLayout.LayoutParams(0, (int)(32 * density), 1f)
        {
            RightMargin = (int)(6 * density)
        };
        clearBtn.Click += (_, _) =>
        {
            ClearCrashReports();
            status.Text = CrashReporter.GetStatusLine();
            logView.Text = "(cleared)";
        };
        btnRow.AddView(clearBtn);

        var issuesBtn = LauncherUiHelper.CreateButton(this, "GitHub Issues", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 32, 3f);
        issuesBtn.LayoutParameters = new LinearLayout.LayoutParams(0, (int)(32 * density), 1f);
        issuesBtn.Click += (_, _) => OpenUrl("https://github.com/SolomonNumb1/space-station-14-mobile/issues");
        btnRow.AddView(issuesBtn);
        view.AddView(btnRow);

        view.AddView(logView);

        LauncherUiHelper.CreateThemedModal(
            this,
            "Crash Report & Logs",
            view,
            [
                new LauncherUiHelper.ModalAction("Copy", LauncherTheme.ControlMid, LauncherTheme.Foreground, _ => CopyCrashReport(), 0.9f),
                new LauncherUiHelper.ModalAction("Share", LauncherTheme.ControlHigh, Color.White, _ => ShareCrashReport(), 1f),
                new LauncherUiHelper.ModalAction("Close", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => { CrashReporter.MarkSeen(); d.Dismiss(); }, 0.9f)
            ],
            onCancel: CrashReporter.MarkSeen,
            widthFraction: 0.90f,
            maxWidthDp: 720,
            heightFraction: 0.85f);
        CrashReporter.MarkSeen();
    }

    private void ShareCrashReport()
    {
        try
        {
            var report = CrashReporter.GetFullReport();
            var intent = new Intent(Intent.ActionSend);
            intent.SetType("text/plain");
            intent.PutExtra(Intent.ExtraSubject, $"SS14 Android crash report {GetCurrentAppVersion()}");
            intent.PutExtra(Intent.ExtraText, report);
            StartActivity(Intent.CreateChooser(intent, "Share crash report"));
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, $"Share failed: {ex.Message}", ToastLength.Short)?.Show();
        }
    }

    private void CopyCrashReport()
    {
        try
        {
            var report = CrashReporter.GetFullReport();
            var clipboard = GetSystemService(ClipboardService) as ClipboardManager;
            if (clipboard != null)
                clipboard.PrimaryClip = ClipData.NewPlainText("SS14 crash report", report);
            Toast.MakeText(this, "Crash report copied to clipboard", ToastLength.Short)?.Show();
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, $"Copy failed: {ex.Message}", ToastLength.Short)?.Show();
        }
    }

    private void ClearCrashReports()
    {
        try
        {
            CrashReporter.Clear();
            Toast.MakeText(this, "Crash reports cleared", ToastLength.Short)?.Show();
        }
        catch { }
    }

    #endregion

    private OfflineSandboxConnection EnsureLauncherServerBound()
    {
        var filesDir = FilesDir?.AbsolutePath ?? "/data/data/io.spacestation14.android/files";
        if (_launcherServerConn == null)
        {
            _launcherServerConn = new OfflineSandboxConnection(this, filesDir) { KeepAliveOnStop = true };
            _launcherServerConn.Start(bindOnly: true);
        }
        return _launcherServerConn;
    }

    private void StartManagedLocalServer(LocalServerConfig cfg)
    {
        var filesDir = FilesDir?.AbsolutePath ?? "/data/data/io.spacestation14.android/files";
        OfflineSandboxConnection.StartForeground(this, cfg);
        _launcherServerConn?.Stop();
        _launcherServerConn = new OfflineSandboxConnection(this, filesDir) { KeepAliveOnStop = true };
        _launcherServerConn.Start(cfg, bindOnly: true);
    }

    private void StopManagedLocalServer()
    {
        if (_launcherServerConn != null)
        {
            _launcherServerConn.RequestStopServer();
            _launcherServerConn.Stop();
            _launcherServerConn = null;
        }
        else
        {
            OfflineSandboxConnection.StopForeground(this);
        }
    }

    private void ShowSandboxDialog()
    {
        var filesDir = FilesDir?.AbsolutePath ?? "/data/data/io.spacestation14.android/files";
        var cfg = LocalServerConfig.Load(this);
        var dp = LauncherTheme.Dp;

        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(dp(14), dp(10), dp(14), dp(10));

        var statusCard = new LinearLayout(this) { Orientation = Orientation.Vertical };
        statusCard.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        statusCard.SetPadding(dp(12), dp(8), dp(12), dp(8));
        statusCard.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = dp(8)
        };
        var serverStatusTv = LauncherUiHelper.CreateBodyText(this, "Status: Checking...", 12f, LauncherTheme.Foreground);
        serverStatusTv.Typeface = Typeface.DefaultBold;
        var lanInfoTv = LauncherUiHelper.CreateBodyText(this, "", 11f, LauncherTheme.SubText);
        statusCard.AddView(serverStatusTv);
        statusCard.AddView(lanInfoTv);
        body.AddView(statusCard);

        // Map selection
        body.AddView(LauncherUiHelper.CreateSectionTitle(this, "Map", 2, 4));
        var mapRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = dp(8)
            }
        };
        mapRow.SetGravity(GravityFlags.CenterVertical);

        static string FormatMapLabel(string mapId)
        {
            foreach (var (id, label) in LocalServerConfig.BundledMaps)
            {
                if (string.Equals(id, mapId, StringComparison.OrdinalIgnoreCase))
                    return label;
            }
            return string.IsNullOrWhiteSpace(mapId) ? "Server / Config Default" : mapId;
        }

        var mapValueBtn = LauncherUiHelper.CreateButton(
            this,
            FormatMapLabel(cfg.MapId),
            LauncherTheme.InputBackground,
            LauncherTheme.Foreground,
            LauncherTheme.ControlMid,
            12f,
            false,
            36,
            3f);
        mapValueBtn.LayoutParameters = new LinearLayout.LayoutParams(0, dp(36), 1f);
        mapValueBtn.Click += (_, _) =>
        {
            ShowSandboxMapPicker(cfg.MapId, selectedId =>
            {
                cfg.MapId = selectedId;
                cfg.Save(this);
                mapValueBtn.Text = FormatMapLabel(cfg.MapId);
            });
        };
        mapRow.AddView(mapValueBtn);
        body.AddView(mapRow);

        // Port and LAN row
        body.AddView(LauncherUiHelper.CreateSectionTitle(this, "Network (LAN / Port)", 2, 4));
        var netRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = dp(8)
            }
        };
        netRow.SetGravity(GravityFlags.CenterVertical);

        var portInput = LauncherUiHelper.CreateInput(
            this,
            "Port (32124)",
            cfg.Port.ToString(CultureInfo.InvariantCulture),
            global::Android.Text.InputTypes.ClassNumber,
            global::Android.Views.InputMethods.ImeAction.Done);
        portInput.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 0.9f)
        {
            RightMargin = dp(8)
        };
        netRow.AddView(portInput);

        var lanToggleBtn = LauncherUiHelper.CreateButton(
            this,
            cfg.LanEnabled ? "LAN (Wi-Fi): ON" : "LAN (Wi-Fi): OFF",
            cfg.LanEnabled ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid,
            Color.White,
            null,
            11.5f,
            true,
            36,
            3f);
        lanToggleBtn.LayoutParameters = new LinearLayout.LayoutParams(0, dp(36), 1.3f);
        lanToggleBtn.Click += (_, _) =>
        {
            cfg.LanEnabled = !cfg.LanEnabled;
            cfg.Save(this);
            lanToggleBtn.Text = cfg.LanEnabled ? "LAN (Wi-Fi): ON" : "LAN (Wi-Fi): OFF";
            lanToggleBtn.Background = LauncherTheme.CreateBox(cfg.LanEnabled ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, 3f);
        };
        netRow.AddView(lanToggleBtn);
        body.AddView(netRow);

        // Custom Server Folder
        body.AddView(LauncherUiHelper.CreateSectionTitle(this, "Custom Server Folder (Optional)", 2, 4));
        var customDirInput = LauncherUiHelper.CreateInput(
            this,
            "Leave empty for built-in server, or pick a folder",
            cfg.CustomServerDir,
            global::Android.Text.InputTypes.ClassText,
            global::Android.Views.InputMethods.ImeAction.Done);
        customDirInput.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = dp(6)
        };
        _sandboxCustomDirInput = customDirInput;
        body.AddView(customDirInput);

        var folderBtnRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = dp(4)
            }
        };
        var pickFolderBtn = LauncherUiHelper.CreateButton(this, "Browse Folder", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, false, 32, 3f);
        pickFolderBtn.LayoutParameters = new LinearLayout.LayoutParams(0, dp(32), 1f) { RightMargin = dp(6) };
        pickFolderBtn.Click += (_, _) =>
        {
            try
            {
                var picker = new Intent(Intent.ActionOpenDocumentTree);
                picker.AddFlags(ActivityFlags.GrantReadUriPermission);
                StartActivityForResult(picker, RequestCodePickServerFolder);
            }
            catch (Exception ex)
            {
                Toast.MakeText(this, $"Folder picker unavailable: {ex.Message}", ToastLength.Short)?.Show();
            }
        };
        folderBtnRow.AddView(pickFolderBtn);

        var clearFolderBtn = LauncherUiHelper.CreateButton(this, "Use Built-in", LauncherTheme.ControlMid, LauncherTheme.SubText, null, 11f, false, 32, 3f);
        clearFolderBtn.LayoutParameters = new LinearLayout.LayoutParams(0, dp(32), 1f);
        clearFolderBtn.Click += (_, _) =>
        {
            customDirInput.Text = string.Empty;
            cfg.CustomServerDir = string.Empty;
            cfg.Save(this);
            if (_sandboxFolderStatusText != null)
                _sandboxFolderStatusText.Text = "Using built-in RobustToolbox 298.0.0 server.";
        };
        folderBtnRow.AddView(clearFolderBtn);
        body.AddView(folderBtnRow);

        var folderHintTv = LauncherUiHelper.CreateBodyText(
            this,
            string.IsNullOrWhiteSpace(cfg.CustomServerDir)
                ? "Supports folder with Resources/, resources.zip, server.toml, or Content.Server.dll."
                : $"Active custom folder: {cfg.CustomServerDir}",
            10.5f,
            LauncherTheme.SubText);
        _sandboxFolderStatusText = folderHintTv;
        body.AddView(folderHintTv);

        LocalServerConfig ReadUiConfig()
        {
            if (int.TryParse(portInput.Text?.Trim(), out var parsedPort) && parsedPort is >= 1024 and <= 65535)
                cfg.Port = parsedPort;
            else
                cfg.Port = 32124;

            cfg.CustomServerDir = customDirInput.Text?.Trim() ?? string.Empty;
            cfg.Save(this);
            return cfg;
        }

        var actions = new List<LauncherUiHelper.ModalAction>
        {
            new("Start & Play", LauncherTheme.ControlHigh, Color.White, d =>
            {
                var currentCfg = ReadUiConfig();
                if (!LocalServerConfig.IsServerRunning(this, filesDir))
                    StartManagedLocalServer(currentCfg);
                d.Dismiss();
                if (AndroidMagicAczProvider.HasCustomClientAssemblies(currentCfg.CustomServerDir))
                {
                    _ = PlayLocalServerViaLauncherAsync(currentCfg);
                }
                else
                {
                    LaunchOfflineSandbox(currentCfg, keepAlive: true);
                }
            }, 1.25f),
            new("Start / Stop", LauncherTheme.ControlMid, Color.White, d =>
            {
                var currentCfg = ReadUiConfig();
                if (LocalServerConfig.IsServerRunning(this, filesDir))
                {
                    StopManagedLocalServer();
                }
                else
                {
                    StartManagedLocalServer(currentCfg);
                }
            }, 1f),
            new("Console", LauncherTheme.ControlMid, LauncherTheme.NanoGold, d =>
            {
                var conn = EnsureLauncherServerBound();
                ServerConsoleDialogHelper.Show(
                    this,
                    filesDir,
                    cmd => conn.SendCommand(cmd),
                    StopManagedLocalServer);
            }, 0.9f)
        };

        var modal = LauncherUiHelper.CreateThemedModal(
            this,
            "Offline Sandbox & Local Server",
            body,
            actions,
            cancelable: true,
            widthFraction: 0.90f,
            maxWidthDp: 760,
            wrapBodyInScroll: true);

        var handler = new Handler(Looper.MainLooper!);
        var closed = false;
        Action? refresh = null;
        refresh = () =>
        {
            if (closed || _isDestroyed)
                return;

            var running = LocalServerConfig.TryGetServerStatus(this, filesDir, out var state, out _, out var activePort, out var activeLan);
            if (running)
            {
                serverStatusTv.Text = state == "ready"
                    ? $"Status: Running ({(activeLan ? "LAN" : "Local")} • :{activePort})"
                    : $"Status: Starting server on :{activePort}...";
                serverStatusTv.SetTextColor(state == "ready" ? LauncherTheme.SuccessText : LauncherTheme.NanoGold);
                if (activeLan)
                {
                    var ips = LocalServerConfig.GetLocalIpv4Addresses();
                    lanInfoTv.Text = ips.Count > 0
                        ? $"Connect from LAN: {string.Join(", ", ips.Select(ip => $"{ip}:{activePort}"))}"
                        : $"Listening on 0.0.0.0:{activePort} (check Wi-Fi connection)";
                }
                else
                {
                    lanInfoTv.Text = $"Local loopback only: 127.0.0.1:{activePort}";
                }
            }
            else
            {
                serverStatusTv.Text = "Status: Stopped";
                serverStatusTv.SetTextColor(LauncherTheme.SubText);
                var ips = LocalServerConfig.GetLocalIpv4Addresses();
                lanInfoTv.Text = ips.Count > 0
                    ? $"Device LAN IP: {string.Join(", ", ips)}"
                    : "Tap Start & Play to launch game, or Start Server to host.";
            }

            handler.PostDelayed(refresh!, 500);
        };

        modal.DismissEvent += (_, _) =>
        {
            closed = true;
            handler.RemoveCallbacksAndMessages(null);
            _sandboxCustomDirInput = null;
            _sandboxFolderStatusText = null;
        };

        refresh();
    }

    private void ShowSandboxMapPicker(string currentMapId, Action<string> onSelected)
    {
        var dp = LauncherTheme.Dp;
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding(dp(12), dp(8), dp(12), dp(8));

        Dialog? pickerDialog = null;
        foreach (var (id, label) in LocalServerConfig.BundledMaps)
        {
            var isCurrent = string.Equals(id, currentMapId, StringComparison.OrdinalIgnoreCase);
            var btn = LauncherUiHelper.CreateButton(
                this,
                isCurrent ? $"✓ {label}" : label,
                isCurrent ? LauncherTheme.ControlHigh : LauncherTheme.CardBackground,
                Color.White,
                LauncherTheme.Separator,
                12f,
                isCurrent,
                36,
                3f);
            btn.Gravity = GravityFlags.Left | GravityFlags.CenterVertical;
            btn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, dp(36))
            {
                BottomMargin = dp(4)
            };
            btn.Click += (_, _) =>
            {
                onSelected(id);
                pickerDialog?.Dismiss();
            };
            list.AddView(btn);
        }

        pickerDialog = LauncherUiHelper.CreateThemedModal(
            this,
            "Select Sandbox Map",
            list,
            [new LauncherUiHelper.ModalAction("Cancel", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss())],
            cancelable: true,
            widthFraction: 0.72f,
            maxWidthDp: 520,
            wrapBodyInScroll: true,
            heightFraction: 0.80f);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != RequestCodePickServerFolder || resultCode != Result.Ok || data?.Data == null)
            return;

        var treeUri = data.Data;
        var filesDir = FilesDir?.AbsolutePath;
        if (string.IsNullOrEmpty(filesDir))
            return;

        var importDir = LocalServerConfig.GetCustomServerImportDir(filesDir);
        if (_sandboxFolderStatusText != null)
            _sandboxFolderStatusText.Text = "Importing folder into app storage...";

        Task.Run(() =>
        {
            try
            {
                var count = LocalServerConfig.ImportSafTree(this, treeUri, importDir);
                RunOnUiThread(() =>
                {
                    if (_sandboxCustomDirInput != null)
                        _sandboxCustomDirInput.Text = importDir;
                    var cfg = LocalServerConfig.Load(this);
                    cfg.CustomServerDir = importDir;
                    cfg.Save(this);
                    if (_sandboxFolderStatusText != null)
                        _sandboxFolderStatusText.Text = $"Imported {count} files to {importDir}";
                    Toast.MakeText(this, $"Imported {count} files", ToastLength.Short)?.Show();
                });
            }
            catch (Exception ex)
            {
                RunOnUiThread(() =>
                {
                    if (_sandboxFolderStatusText != null)
                        _sandboxFolderStatusText.Text = $"Import failed: {ex.Message}";
                    Toast.MakeText(this, $"Import failed: {ex.Message}", ToastLength.Long)?.Show();
                });
            }
        });
    }

    private async Task PlayLocalServerViaLauncherAsync(LocalServerConfig cfg)
    {
        var filesDir = FilesDir?.AbsolutePath ?? "/data/data/io.spacestation14.android/files";
        _overlayBox.Visibility = ViewStates.Visible;
        _overlayProgress.Indeterminate = true;
        _overlayText.Text = "Starting local server (ACZ)...";

        var conn = EnsureLauncherServerBound();
        var ready = await Task.Run(() => conn.WaitForServer());
        if (!ready)
        {
            _overlayBox.Visibility = ViewStates.Gone;
            Toast.MakeText(this, "Local server failed to start.", ToastLength.Long)?.Show();
            return;
        }

        await StartConnectingAsync($"ss14://127.0.0.1:{cfg.Port}");
    }

    private void LaunchOfflineSandbox(LocalServerConfig? cfg = null, bool keepAlive = false)
    {
        cfg ??= LocalServerConfig.Load(this);
        var intent = new Intent(this, typeof(MainActivity));
        intent.PutExtra(OfflineSandboxService.LaunchExtra, true);
        intent.PutExtra(OfflineSandboxService.KeepAliveExtra, keepAlive);
        intent.PutExtra(OfflineSandboxService.MapExtra, cfg.MapId ?? string.Empty);
        intent.PutExtra(OfflineSandboxService.PortExtra, cfg.Port);
        intent.PutExtra(OfflineSandboxService.LanExtra, cfg.LanEnabled);
        intent.PutExtra(OfflineSandboxService.CustomDirExtra, cfg.CustomServerDir ?? string.Empty);
        var prefs = GetSharedPreferences("ss14_mobile_config", FileCreationMode.Private);
        if (prefs != null)
        {
            ApplyMobilePrefsToIntent(intent, prefs);
        }
        StartActivity(intent);
    }

    private void ApplyMobilePrefsToIntent(Intent intent, ISharedPreferences prefs)
    {
        MobileControlsLayoutCodec.SyncFromClientConfigIfNewer(prefs, FilesDir?.AbsolutePath);
        MobileControlsLayoutCodec.EnsureScaleMigrated(prefs);

        var s = prefs.GetFloat("mobile_scale", MobileControlsLayoutCodec.DefaultControlsScale);
        intent.PutExtra("cvar_raw_mobile.controls_scale", s.ToString("F2", CultureInfo.InvariantCulture));
        var o = prefs.GetFloat("mobile_opacity", 0.85f);
        intent.PutExtra("cvar_raw_mobile.controls_opacity", o.ToString("F2", CultureInfo.InvariantCulture));
        var stickScale = prefs.GetFloat("mobile_stick_scale", 1.0f);
        intent.PutExtra("cvar_raw_mobile.thumbstick_scale", stickScale.ToString("F2", CultureInfo.InvariantCulture));
        var touchEnabled = prefs.GetBoolean("mobile_touch_enabled", true);
        intent.PutExtra("cvar_raw_mobile.touch_controls", touchEnabled ? "true" : "false");
        var floatingStick = prefs.GetBoolean("mobile_floating_stick", true);
        intent.PutExtra("cvar_raw_mobile.floating_stick", floatingStick ? "true" : "false");
        var guiScale = prefs.GetFloat("gui_scale", 1.0f);
        intent.PutExtra("cvar_raw_display.uiScale", guiScale.ToString("F2", CultureInfo.InvariantCulture));
        if (prefs.Contains("mobile_layout"))
        {
            var layout = prefs.GetString("mobile_layout", "") ?? "";
            intent.PutExtra("cvar_raw_mobile.controls_layout", layout);
        }
        var dispRes = prefs.GetString("display_resolution", "native") ?? "native";
        intent.PutExtra("display_resolution", dispRes);
        var gfxProfile = prefs.GetString("graphics_profile", "fast") ?? "fast";
        intent.PutExtra("graphics_profile", gfxProfile);
    }

    private void OpenUrl(string url)
    {
        try
        {
            var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url));
            StartActivity(intent);
        }
        catch {}
    }

    public const string CurrentAppVersion = "v1.5.0";


    public string GetCurrentAppVersion()
    {
        try
        {
            var pInfo = PackageManager?.GetPackageInfo(PackageName ?? "", 0);
            if (!string.IsNullOrEmpty(pInfo?.VersionName))
            {
                var ver = pInfo.VersionName.Trim();
                return ver.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? ver : "v" + ver;
            }
        }
        catch {}
        return CurrentAppVersion;
    }

    private void ShowDisclaimerDialog()
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
        view.SetPadding((int)(18 * density), (int)(14 * density), (int)(18 * density), (int)(14 * density));

        var msgText = LauncherUiHelper.CreateBodyText(
            this,
            "This Space Station 14 Android port is an UNOFFICIAL, community-driven client modification.\n\n" +
            "• It is NOT developed, provided, or supported by Wizard's Den or Space Wizards Federation.\n\n" +
            "• Play at your own risk: Stability, controls, and performance vary depending on your device.\n\n" +
            "• DO NOT report mobile-specific issues (crashes, low FPS, touch UI bugs) via in-game 'ahelp' or to official Wizard's Den staff/mentors.\n\n" +
            "• If you encounter bugs or performance problems, report them directly to the GitHub Issues section.",
            12f,
            LauncherTheme.Foreground);
        view.AddView(msgText);

        LauncherUiHelper.CreateThemedModal(
            this,
            "Unofficial Mobile Client",
            view,
            [
                new LauncherUiHelper.ModalAction("GitHub Issues", LauncherTheme.ControlMid, LauncherTheme.Foreground, _ => OpenUrl("https://github.com/SolomonNumb1/space-station-14-mobile/issues"), 1f),
                new LauncherUiHelper.ModalAction("I Understand & Agree", LauncherTheme.ControlHigh, Color.White, d =>
                {
                    _storage.Data.DisclaimerAccepted = true;
                    _storage.Save();
                    d.Dismiss();
                    _ = CheckForUpdatesAsync();
                }, 1.3f)
            ],
            cancelable: false,
            widthFraction: 0.86f,
            maxWidthDp: 560);
    }

    private async Task CheckForUpdatesAsync(bool userInitiated = false)
    {
        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(10);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SS14-Android-Launcher");

            var json = await http.GetStringAsync("https://api.github.com/repos/SolomonNumb1/space-station-14-mobile/releases/latest");
            var release = JsonSerializer.Deserialize<GitHubReleaseInfo>(json);
            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
            {
                if (userInitiated)
                {
                    RunOnUiThread(() => Toast.MakeText(this, "Could not check for updates.", ToastLength.Short)?.Show());
                }
                return;
            }

            var currentVer = GetCurrentAppVersion();
            if (IsNewerVersion(release.TagName, currentVer))
            {
                RunOnUiThread(() => ShowUpdateDialog(release, currentVer));
            }
            else if (userInitiated)
            {
                RunOnUiThread(() => Toast.MakeText(this, $"You are on the latest version ({currentVer})", ToastLength.Short)?.Show());
            }
        }
        catch (Exception ex)
        {
            if (userInitiated)
            {
                RunOnUiThread(() => Toast.MakeText(this, $"Update check failed: {ex.Message}", ToastLength.Short)?.Show());
            }
        }
    }

    private static bool IsNewerVersion(string latestTag, string currentTag)
    {
        var lStr = latestTag.TrimStart('v', 'V').Trim();
        var cStr = currentTag.TrimStart('v', 'V').Trim();

        if (Version.TryParse(lStr, out var lVer) && Version.TryParse(cStr, out var cVer))
        {
            return lVer > cVer;
        }

        var lParts = lStr.Split('.');
        var cParts = cStr.Split('.');
        var len = Math.Max(lParts.Length, cParts.Length);
        for (var i = 0; i < len; i++)
        {
            var lNum = i < lParts.Length && int.TryParse(lParts[i], out var p1) ? p1 : 0;
            var cNum = i < cParts.Length && int.TryParse(cParts[i], out var p2) ? p2 : 0;
            if (lNum > cNum) return true;
            if (lNum < cNum) return false;
        }

        return string.Compare(latestTag, currentTag, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private void ShowUpdateDialog(GitHubReleaseInfo release, string currentVer)
    {
        var density = Resources?.DisplayMetrics?.Density ?? 1f;
        var view = new LinearLayout(this) { Orientation = Orientation.Vertical };
        view.SetPadding((int)(18 * density), (int)(14 * density), (int)(18 * density), (int)(14 * density));

        var verText = LauncherUiHelper.CreateBodyText(this, $"Current: {currentVer}  →  New: {release.TagName}", 12f, LauncherTheme.SubText);
        verText.SetPadding(0, 0, 0, (int)(10 * density));
        view.AddView(verText);

        if (!string.IsNullOrWhiteSpace(release.Body))
        {
            view.AddView(LauncherUiHelper.CreateSectionTitle(this, "Changelog", 0, 6));
            var notesText = LauncherUiHelper.CreateBodyText(this, release.Body.Trim(), 11.5f, LauncherTheme.Foreground);
            notesText.Background = LauncherTheme.CreateBox(LauncherTheme.InputBackground, 4, LauncherTheme.Separator);
            notesText.SetPadding((int)(10 * density), (int)(8 * density), (int)(10 * density), (int)(8 * density));
            view.AddView(notesText);
        }

        var apkAsset = release.Assets?.FirstOrDefault(a => a.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase));
        var downloadUrl = apkAsset?.BrowserDownloadUrl ?? release.HtmlUrl ?? "https://github.com/SolomonNumb1/space-station-14-mobile/releases/latest";

        LauncherUiHelper.CreateThemedModal(
            this,
            $"New Update Available: {release.TagName}",
            view,
            [
                new LauncherUiHelper.ModalAction("Later", LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss(), 1f),
                new LauncherUiHelper.ModalAction("Download APK", LauncherTheme.NanoGold, Color.ParseColor("#111827"), d =>
                {
                    d.Dismiss();
                    OpenUrl(downloadUrl);
                }, 1.2f)
            ],
            widthFraction: 0.86f,
            maxWidthDp: 560);
    }
}
