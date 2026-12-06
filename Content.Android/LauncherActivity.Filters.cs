using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using Content.Android.Launcher.Models;
using Content.Android.Launcher.UI;

namespace Content.Android;

public sealed partial class LauncherActivity
{
    private static readonly (string Tag, int LabelId)[] FilterRegions =
    [
        ("af_c", Resource.String.launcher_region_af_c),
        ("af_n", Resource.String.launcher_region_af_n),
        ("af_s", Resource.String.launcher_region_af_s),
        ("ata", Resource.String.launcher_region_ata),
        ("as_e", Resource.String.launcher_region_as_e),
        ("as_n", Resource.String.launcher_region_as_n),
        ("as_se", Resource.String.launcher_region_as_se),
        ("am_c", Resource.String.launcher_region_am_c),
        ("eu_e", Resource.String.launcher_region_eu_e),
        ("eu_w", Resource.String.launcher_region_eu_w),
        ("grl", Resource.String.launcher_region_grl),
        ("ind", Resource.String.launcher_region_ind),
        ("me", Resource.String.launcher_region_me),
        ("luna", Resource.String.launcher_region_luna),
        ("am_n_c", Resource.String.launcher_region_am_n_c),
        ("am_n_e", Resource.String.launcher_region_am_n_e),
        ("am_n_w", Resource.String.launcher_region_am_n_w),
        ("oce", Resource.String.launcher_region_oce),
        ("am_s_e", Resource.String.launcher_region_am_s_e),
        ("am_s_s", Resource.String.launcher_region_am_s_s),
        ("am_s_w", Resource.String.launcher_region_am_s_w)
    ];

    private static readonly (string Tag, int LabelId)[] FilterRolePlay =
    [
        ("none", Resource.String.launcher_roleplay_none),
        ("low", Resource.String.launcher_roleplay_low),
        ("med", Resource.String.launcher_roleplay_medium),
        ("high", Resource.String.launcher_roleplay_high)
    ];

    private void ShowServerFilters()
    {
        var filters = _storage.Data.ServerFilters;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(6), LauncherTheme.Dp(12), LauncherTheme.Dp(10));
        var columns = (Resources?.Configuration?.ScreenWidthDp ?? 600) < 600 ? 2 : 3;

        var count = LauncherUiHelper.CreateBodyText(this, _filterBtn.Text ?? "", 12f, LauncherTheme.SubText);
        body.AddView(count);

        void Refresh()
        {
            _storage.Save();
            RenderServerList();
            count.Text = _filterBtn.Text;
        }

        void AddChoices<T>(int titleId, IEnumerable<(T Value, string Label)> choices, HashSet<T> selected)
        {
            var options = choices.ToArray();
            if (options.Length == 0)
                return;

            body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(titleId), 10, 4));
            foreach (var group in options.Chunk(columns))
            {
                var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                foreach (var (value, label) in group)
                {
                    var toggle = CreateFilterCheckBox(label, selected.Contains(value));
                    toggle.CheckedChange += (_, args) =>
                    {
                        if (args.IsChecked)
                            selected.Add(value);
                        else
                            selected.Remove(value);
                        Refresh();
                    };
                    row.AddView(toggle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
                }
                for (var index = group.Length; index < columns; index++)
                    row.AddView(new View(this), new LinearLayout.LayoutParams(0, 0, 1));
                body.AddView(row);
            }
        }

        IEnumerable<(string, string)> NamedTags(ServerFilterGroup group, (string Tag, int LabelId)[] names)
        {
            var available = ServerFilters.GetOptions(_servers, group).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return names.Where(option => available.Contains(option.Tag))
                .Select(option => (option.Tag, GetString(option.LabelId)));
        }

        IEnumerable<(string, string)> WithUnspecified(IEnumerable<(string, string)> options) =>
            options.Append((ServerFilters.Unspecified, GetString(Resource.String.launcher_filter_unspecified)));

        var languages = ServerFilters.GetOptions(_servers, ServerFilterGroup.Language)
            .Select(tag => (tag, FilterLanguageLabel(tag)))
            .Where(item => item.Item2 != null)
            .Select(item => (item.tag, item.Item2!))
            .OrderBy(item => item.Item2, StringComparer.CurrentCultureIgnoreCase);
        var regions = NamedTags(ServerFilterGroup.Region, FilterRegions)
            .OrderBy(item => item.Item2, StringComparer.CurrentCultureIgnoreCase);
        AddChoices(Resource.String.launcher_filter_language, WithUnspecified(languages), filters.Languages);
        AddChoices(Resource.String.launcher_filter_region, WithUnspecified(regions), filters.Regions);
        AddChoices(Resource.String.launcher_filter_roleplay,
            WithUnspecified(NamedTags(ServerFilterGroup.RolePlay, FilterRolePlay)), filters.RolePlay);

        body.AddView(LauncherUiHelper.CreateSectionTitle(this, GetString(Resource.String.launcher_filter_players), 10, 4));
        var bounds = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        void AddBound(int labelId, int? current, Action<int?> setBound)
        {
            var field = new LinearLayout(this) { Orientation = Orientation.Vertical };
            field.SetPadding(LauncherTheme.Dp(4), 0, LauncherTheme.Dp(4), 0);
            var label = GetString(labelId);
            field.AddView(LauncherUiHelper.CreateBodyText(this, label, 11f, LauncherTheme.SubText));
            var input = LauncherUiHelper.CreateInput(this, GetString(Resource.String.launcher_filter_no_limit),
                current?.ToString(CultureInfo.InvariantCulture), global::Android.Text.InputTypes.ClassNumber, ImeAction.Done);
            input.ContentDescription = label;
            input.SetSingleLine();
            input.SetFilters([new global::Android.Text.InputFilterLengthFilter(9)]);
            input.TextChanged += (_, _) =>
            {
                setBound(int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null);
                Refresh();
            };
            input.EditorAction += (_, args) =>
            {
                if (args.ActionId != ImeAction.Done)
                    return;
                HideKeyboard(input);
                input.ClearFocus();
                args.Handled = true;
            };
            field.AddView(input);
            bounds.AddView(field, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        }

        AddBound(Resource.String.launcher_filter_min_players, filters.MinimumPlayers, value => filters.MinimumPlayers = value);
        AddBound(Resource.String.launcher_filter_max_players, filters.MaximumPlayers, value => filters.MaximumPlayers = value);
        body.AddView(bounds);

        var occupancy = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var empty = CreateFilterCheckBox(GetString(Resource.String.launcher_filter_hide_empty), filters.HideEmpty);
        empty.CheckedChange += (_, args) => { filters.HideEmpty = args.IsChecked; Refresh(); };
        occupancy.AddView(empty, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        var full = CreateFilterCheckBox(GetString(Resource.String.launcher_filter_hide_full), filters.HideFull);
        full.CheckedChange += (_, args) => { filters.HideFull = args.IsChecked; Refresh(); };
        occupancy.AddView(full, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        body.AddView(occupancy);

        AddChoices(Resource.String.launcher_filter_age,
            [(true, GetString(Resource.String.launcher_filter_adults)), (false, GetString(Resource.String.launcher_filter_not_adults))],
            filters.AgeRestrictions);
        AddChoices(Resource.String.launcher_filter_whitelist,
            [(true, GetString(Resource.String.launcher_filter_with_whitelist)), (false, GetString(Resource.String.launcher_filter_without_whitelist))],
            filters.Whitelist);

        var hubs = ServerFilters.GetOptions(_servers, ServerFilterGroup.Hub)
            .Select(hub => (hub, Uri.TryCreate(hub, UriKind.Absolute, out var uri) ? uri.Host : hub))
            .OrderBy(item => item.Item2, StringComparer.CurrentCultureIgnoreCase);
        AddChoices(Resource.String.launcher_filter_hub, hubs, filters.Hubs);
        global::Android.App.Dialog? dialog = null;
        var manageHubs = LauncherUiHelper.CreateButton(this, GetString(Resource.String.launcher_hubs_settings), LauncherTheme.ControlMid);
        manageHubs.Click += (_, _) => { dialog?.Dismiss(); ShowHubSettings(); };
        body.AddView(manageHubs);

        dialog = LauncherUiHelper.CreateThemedModal(this, GetString(Resource.String.launcher_filters), body,
            [
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_filter_reset), LauncherTheme.ControlMid,
                    LauncherTheme.Foreground, d =>
                    {
                        _storage.Data.ServerFilters = new ServerFilters();
                        Refresh();
                        d.Dismiss();
                        ShowServerFilters();
                    }),
                new LauncherUiHelper.ModalAction(GetString(Resource.String.launcher_done), LauncherTheme.ControlHigh,
                    LauncherTheme.Foreground, d => d.Dismiss())
            ],
            widthFraction: 0.9f, maxWidthDp: 680, heightFraction: 0.9f);
        dialog.Window?.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateAlwaysHidden);
    }

    private CheckBox CreateFilterCheckBox(string label, bool enabled)
    {
        var checkBox = new CheckBox(this) { Text = label, TextSize = 12f, Checked = enabled };
        checkBox.SetTextColor(LauncherTheme.Foreground);
        checkBox.SetMinHeight(LauncherTheme.Dp(38));
        return checkBox;
    }

    private string? FilterLanguageLabel(string tag)
    {
        if (tag == "en") return GetString(Resource.String.launcher_filter_english);
        if (tag == "ru") return GetString(Resource.String.launcher_filter_russian);

        try
        {
            var culture = CultureInfo.GetCultureInfo(tag);
            return culture.TextInfo.ToTitleCase(culture.NativeName);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}
