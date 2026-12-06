using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.Services;
using Content.Android.Launcher.UI;
using Content.Android.Launcher.Utility;

namespace Content.Android;

public sealed partial class LauncherActivity
{
    private static bool _cacheActionInProgress;

    private void AddDownloadSettings(LinearLayout column)
    {
        column.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.launcher_storage_cache), 8, 6));
        var location = LauncherUiHelper.CreateButton(this, "", LauncherTheme.ControlMid);
        var path = LauncherUiHelper.CreateBodyText(this, "", 10.5f);
        path.SetTextIsSelectable(true);
        var clearEngines = LauncherUiHelper.CreateButton(this, "", LauncherTheme.ControlDanger);
        var clearServers = LauncherUiHelper.CreateButton(this, "", LauncherTheme.ControlDanger);
        column.AddView(location);
        column.AddView(path);
        column.AddView(clearEngines);
        column.AddView(clearServers);

        void Refresh()
        {
            var root = DownloadCacheStorage.CurrentRoot(this);
            var external = !string.Equals(root, DownloadCacheStorage.InternalRoot(this), StringComparison.Ordinal);
            location.Text = FormatText(Resource.String.launcher_download_location,
                GetString(external ? Resource.String.launcher_download_external : Resource.String.launcher_download_internal));
            path.Text = root;
            var serverSize = ContentCacheManager.GetServerCacheSizeBytes(this);
            var engineSize = ContentCacheManager.GetEngineCacheSizeBytes(this);
            clearEngines.Text = FormatText(Resource.String.launcher_clear_engines, ContentCacheManager.FormatBytes(engineSize));
            clearServers.Text = FormatText(Resource.String.launcher_clear_cache, ContentCacheManager.FormatBytes(serverSize));
            location.Enabled = !_cacheActionInProgress;
            clearEngines.Enabled = !_cacheActionInProgress && engineSize > 0;
            clearServers.Enabled = !_cacheActionInProgress && serverSize > 0;
        }

        async Task RunCacheAction(Func<long?> action)
        {
            if (_cacheActionInProgress || ContentDownloadService.IsDownloading ||
                _overlayBox.Visibility == ViewStates.Visible || IsGameActive())
            {
                ShowCacheMessage(Resource.String.launcher_downloads_busy);
                return;
            }

            _cacheActionInProgress = true;
            Refresh();
            path.Text = GetString(Resource.String.launcher_downloads_working);
            try
            {
                var freed = await Task.Run(action);
                if (!IsDestroyed)
                {
                    if (freed is { } bytes)
                        ShowCacheMessage(Resource.String.launcher_downloads_cleared, ContentCacheManager.FormatBytes(bytes));
                    else
                        ShowCacheMessage(Resource.String.launcher_download_location_saved);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                global::Android.Util.Log.Warn("SS14Cache", $"Could not update download storage: {ex.Message}");
                if (!IsDestroyed)
                    ShowCacheMessage(Resource.String.launcher_downloads_failed);
            }
            finally
            {
                _cacheActionInProgress = false;
                if (!IsDestroyed)
                    Refresh();
            }
        }

        location.Click += (_, _) => ShowDownloadLocation(external => _ = RunCacheAction(() =>
        {
            DownloadCacheStorage.ChangeLocation(this, external);
            return null;
        }));
        clearEngines.Click += (_, _) => ConfirmCacheClear(Resource.String.launcher_clear_engines_confirm,
            () => _ = RunCacheAction(() => ContentCacheManager.ClearEngineCache(this)));
        clearServers.Click += (_, _) => ConfirmCacheClear(Resource.String.launcher_clear_servers_confirm,
            () => _ = RunCacheAction(() => ContentCacheManager.ClearServerCache(this, _storage)));
        Refresh();
    }

    private bool IsGameActive() =>
        GetSystemService(ActivityService) is ActivityManager manager &&
        manager.RunningAppProcesses?.Any(process =>
            process.ProcessName == $"{PackageName}:game" && process.Importance < Importance.Cached) == true;

    private void ShowDownloadLocation(Action<bool> onSelected)
    {
        var externalRoot = DownloadCacheStorage.ExternalRoot(this);
        var useExternal = DownloadCacheStorage.IsExternalSelected(this);
        var description = LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.launcher_download_location_help));
        description.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), LauncherTheme.Dp(8));
        var actions = new System.Collections.Generic.List<LauncherUiHelper.ModalAction>
        {
            new(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss()),
            new(GetString(Resource.String.launcher_download_internal), useExternal ? LauncherTheme.ControlMid : LauncherTheme.ControlHigh,
                LauncherTheme.Foreground, d =>
                {
                    d.Dismiss();
                    if (useExternal)
                        onSelected(false);
                })
        };
        if (externalRoot != null)
            actions.Add(new(GetString(Resource.String.launcher_download_external),
                useExternal ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid, LauncherTheme.Foreground, d =>
                {
                    d.Dismiss();
                    if (!useExternal)
                        onSelected(true);
                }));

        LauncherUiHelper.CreateThemedModal(this, GetString(Resource.String.launcher_download_location_title),
            description, actions, maxWidthDp: 580, heightFraction: 0.6f);
    }

    private void ConfirmCacheClear(int explanation, Action onConfirmed)
    {
        var description = LauncherUiHelper.CreateBodyText(this, GetString(explanation));
        description.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), LauncherTheme.Dp(8));
        LauncherUiHelper.CreateThemedModal(this, GetString(Resource.String.launcher_storage_cache), description,
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid,
                    LauncherTheme.Foreground, d => d.Dismiss()),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_downloads_clear), LauncherTheme.ControlDanger, Color.White, d =>
                {
                    d.Dismiss();
                    onConfirmed();
                })
            ], maxWidthDp: 500, heightFraction: 0.6f);
    }

    private void ShowCacheMessage(int resource, params object[] args) =>
        Toast.MakeText(this, args.Length == 0 ? GetString(resource) : FormatText(resource, args), ToastLength.Short)?.Show();
}
