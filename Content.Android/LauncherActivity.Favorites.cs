using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.UI;
using Content.Android.Launcher.Utility;

namespace Content.Android;

public sealed partial class LauncherActivity
{
    private View _favoritesHeader = default!;
    private View _serverTableHeader = default!;
    private View _serverControls = default!;
    private Button _favoritesRefreshBtn = default!;
    private int _serverListRenderVersion;
    private CancellationTokenSource? _favoritesRefresh;
    private Dictionary<string, ServerStatus?> _favoriteStatuses = new();

    private View BuildFavoritesHeader()
    {
        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetBackgroundColor(LauncherTheme.HeaderBackground);
        header.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(4), LauncherTheme.Dp(10), LauncherTheme.Dp(4));

        var title = LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.favorite_title), 16, LauncherTheme.NanoGold);
        title.Typeface = Typeface.DefaultBold;
        header.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        _favoritesRefreshBtn = LauncherUiHelper.CreateButton(this, "↻", LauncherTheme.ControlMid, textSizeSp: 17);
        _favoritesRefreshBtn.ContentDescription = GetString(Resource.String.favorite_refresh);
        _favoritesRefreshBtn.Click += async (_, _) => await RefreshFavoritesAsync();
        header.AddView(_favoritesRefreshBtn);

        var add = LauncherUiHelper.CreateButton(this, "+", LauncherTheme.ControlMid, textSizeSp: 19);
        add.ContentDescription = GetString(Resource.String.favorite_add_title);
        ((LinearLayout.LayoutParams)add.LayoutParameters!).LeftMargin = LauncherTheme.Dp(3);
        add.Click += (_, _) => ShowFavoriteDialog();
        header.AddView(add);
        return header;
    }

    private void RenderFavorites(float density)
    {
        var favorites = _storage.GetFavorites()
            .Select(favorite =>
            {
                _favoriteStatuses.TryGetValue(favorite.Address, out var status);
                return (Server: new ServerListEntry(favorite.Address, status), favorite.Name);
            })
            .OrderBy(favorite => favorite.Name ?? favorite.Server.StatusData?.Name ?? favorite.Server.Address,
                StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        _statusCountText.Text = string.Empty;
        if (favorites.Length == 0)
        {
            var empty = new LinearLayout(this) { Orientation = Orientation.Vertical };
            empty.SetGravity(GravityFlags.Center);
            empty.SetPadding(LauncherTheme.Dp(16), 0, LauncherTheme.Dp(16), 0);
            var prompt = LauncherUiHelper.CreateBodyText(this, GetString(Resource.String.favorite_empty));
            prompt.Gravity = GravityFlags.Center;
            empty.AddView(prompt);

            var goToServers = LauncherUiHelper.CreateButton(this, GetString(Resource.String.favorite_go_to_servers), LauncherTheme.ControlMid);
            ((LinearLayout.LayoutParams)goToServers.LayoutParameters!).TopMargin = LauncherTheme.Dp(8);
            goToServers.Click += (_, _) => SwitchTab(Tab.Servers);
            empty.AddView(goToServers);
            _listLayout.AddView(empty, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));
            return;
        }

        for (var index = 0; index < favorites.Length; index++)
        {
            var (server, name) = favorites[index];
            _listLayout.AddView(CreateServerTableRow(server, index % 2 == 1, density, name));
        }
    }

    private async Task RefreshFavoritesAsync()
    {
        _favoritesRefresh?.Cancel();
        using var refresh = new CancellationTokenSource();
        _favoritesRefresh = refresh;
        _favoritesRefreshBtn.Enabled = false;

        try
        {
            var addresses = _storage.GetFavorites().Select(favorite => favorite.Address).ToArray();
            var statuses = new ServerStatus?[addresses.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, addresses.Length), refresh.Token, async (index, token) =>
            {
                statuses[index] = await _hubClient.FetchServerStatusAsync(addresses[index], token);
            });
            if (_isDestroyed || !ReferenceEquals(_favoritesRefresh, refresh))
                return;

            _favoriteStatuses = Enumerable.Range(0, addresses.Length).ToDictionary(index => addresses[index], index => statuses[index]);
            if (_activeTab == Tab.Favorites)
                RenderServerList();
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_favoritesRefresh, refresh))
            {
                _favoritesRefresh = null;
                if (!_isDestroyed)
                    _favoritesRefreshBtn.Enabled = true;
            }
        }
    }

    private void ShowFavoriteDialog(string? originalAddress = null)
    {
        var editing = originalAddress != null;
        var originalName = _storage.GetFavorites().FirstOrDefault(favorite => favorite.Address == originalAddress).Name;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(LauncherTheme.Dp(16), LauncherTheme.Dp(8), LauncherTheme.Dp(16), LauncherTheme.Dp(8));

        body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.favorite_name)));
        var name = LauncherUiHelper.CreateInput(this, GetString(Resource.String.favorite_name_optional), originalName,
            imeAction: global::Android.Views.InputMethods.ImeAction.Next);
        name.SetSingleLine();
        body.AddView(name);

        body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.favorite_address)));
        var address = LauncherUiHelper.CreateInput(this, "ss14://example.com:1212", originalAddress,
            global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationUri);
        address.SetSingleLine();
        body.AddView(address);
        var validation = LauncherUiHelper.CreateBodyText(this, "", 11, LauncherTheme.SubText);
        validation.SetPadding(0, LauncherTheme.Dp(4), 0, 0);
        body.AddView(validation);

        var submit = LauncherUiHelper.CreateButton(this, editing ? GetString(Resource.String.launcher_save) : GetString(Resource.String.favorite_add), LauncherTheme.ControlHigh);
        ((LinearLayout.LayoutParams)submit.LayoutParameters!).TopMargin = LauncherTheme.Dp(8);
        body.AddView(submit);

        var actions = new[]
        {
            new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_cancel), LauncherTheme.ControlMid, LauncherTheme.Foreground, dialog =>
            {
                HideKeyboard(address);
                dialog.Dismiss();
            })
        };
        var dialog = LauncherUiHelper.CreateThemedModal(this, editing ? GetString(Resource.String.favorite_edit_title) : GetString(Resource.String.favorite_add_title),
            body, actions, maxWidthDp: 470);

        void ValidateAddress()
        {
            var input = address.Text ?? string.Empty;
            submit.Enabled = _storage.CanSaveFavorite(input, originalAddress);
            validation.Text = string.IsNullOrWhiteSpace(input) || submit.Enabled
                ? string.Empty
                : UriHelper.TryParseSs14Uri(input, out _) ? GetString(Resource.String.favorite_duplicate) : GetString(Resource.String.favorite_invalid);
        }
        address.TextChanged += (_, _) => ValidateAddress();
        submit.Click += (_, _) =>
        {
            if (!_storage.SaveFavorite(address.Text ?? string.Empty, name.Text, originalAddress))
            {
                ValidateAddress();
                return;
            }

            HideKeyboard(address);
            dialog.Dismiss();
            RenderServerList();
            _ = RefreshFavoritesAsync();
        };
        address.EditorAction += (_, e) =>
        {
            if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Done && submit.Enabled)
                e.Handled = submit.PerformClick();
        };

        ValidateAddress();
    }
}
