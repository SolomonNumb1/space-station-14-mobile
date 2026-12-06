using System;
using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Content.Android.Launcher.UI;
using Content.Android.Launcher.Utility;

namespace Content.Android;

public sealed partial class LauncherActivity
{
    private void ShowHubSettings()
    {
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), LauncherTheme.Dp(8));
        body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.launcher_hubs_default), 0, 4));
        body.AddView(LauncherUiHelper.CreateBodyText(this, HubUrls.Default, 12f));
        body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.launcher_hubs_custom), 10, 4));

        var rows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.AddView(rows);

        var inputs = new List<EditText>();
        var status = LauncherUiHelper.CreateBodyText(this, "", 11f, LauncherTheme.DangerText);
        var add = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_hubs_add), LauncherTheme.ControlMid);

        void AddHub(string? value)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetPadding(0, 0, 0, LauncherTheme.Dp(6));

            var address = LauncherUiHelper.CreateInput(this, GetString(Resource.String.launcher_hubs_address), value,
                global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationUri, ImeAction.Done);
            address.SetSingleLine();
            address.TextChanged += (_, _) => status.Text = "";
            row.AddView(address, new LinearLayout.LayoutParams(0, LauncherTheme.Dp(36), 1f));
            inputs.Add(address);

            var remove = LauncherUiHelper.CreateButton(this, "✕", LauncherTheme.ControlMid, heightDp: 36);
            remove.ContentDescription = GetString(Resource.String.launcher_hubs_remove);
            remove.Click += (_, _) =>
            {
                inputs.Remove(address);
                rows.RemoveView(row);
                status.Text = "";
            };
            row.AddView(remove);
            rows.AddView(row);

            if (value == null)
                address.RequestFocus();
        }

        foreach (var url in _storage.Data.HubUrls.Where(hub => hub != HubUrls.Default))
            AddHub(url);
        add.Click += (_, _) => AddHub(null);
        body.AddView(add);
        body.AddView(status);
        body.FocusableInTouchMode = true;
        body.RequestFocus();

        var dialog = LauncherUiHelper.CreateThemedModal(this, GetString(Resource.String.launcher_hubs_settings), body,
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid,
                    LauncherTheme.Foreground, d => d.Dismiss()),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_save), LauncherTheme.ControlHigh,
                    LauncherTheme.Foreground, d =>
                    {
                        var hubs = new List<string> { HubUrls.Default };
                        foreach (var input in inputs)
                        {
                            if (!HubUrls.TryNormalize(input.Text, out var hub))
                            {
                                status.Text = GetString(Resource.String.launcher_hubs_invalid);
                                input.RequestFocus();
                                return;
                            }

                            if (hubs.Contains(hub, StringComparer.Ordinal))
                            {
                                status.Text = GetString(Resource.String.launcher_hubs_duplicate);
                                input.RequestFocus();
                                return;
                            }

                            hubs.Add(hub);
                        }

                        HideKeyboard(body);
                        d.Dismiss();
                        if (_storage.Data.HubUrls.SequenceEqual(hubs))
                            return;

                        _storage.Data.HubUrls = hubs;
                        _storage.Save();
                        _servers.RemoveAll(server => server.HubAddress != null && !hubs.Contains(server.HubAddress));
                        _serverInfoCache.Clear();
                        RenderServerList();
                        _ = RefreshHubServersAsync();
                    })
            ], maxWidthDp: 580, heightFraction: 0.8f);
        dialog.Window?.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateAlwaysHidden);
    }

    private string? FindServerHub(string address) =>
        _servers.FirstOrDefault(server => string.Equals(server.Address, address, StringComparison.OrdinalIgnoreCase))?.HubAddress;
}
