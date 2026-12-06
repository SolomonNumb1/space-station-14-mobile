using System.Globalization;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.UI;
using Configuration = Android.Content.Res.Configuration;

namespace Content.Android;

public sealed partial class LauncherActivity
{
    private const string LauncherPreferences = "ss14_launcher_preferences";
    private const string LauncherLanguageKey = "language";

    private static readonly (string Tag, int LabelId)[] LauncherLanguages =
    [
        ("en", Resource.String.launcher_language_english),
        ("ru", Resource.String.launcher_language_russian)
    ];

    protected override void AttachBaseContext(Context? newBase)
    {
        if (newBase?.Resources?.Configuration is { } systemConfiguration)
        {
            var language = GetLauncherLanguage(newBase);
            if (language is "en" or "ru")
            {
                var configuration = new Configuration(systemConfiguration);
                configuration.SetLocale(Java.Util.Locale.ForLanguageTag(language));
                newBase = newBase.CreateConfigurationContext(configuration);
            }
        }

        base.AttachBaseContext(newBase);
    }

    private static string GetLauncherLanguage(Context context) =>
        context.GetSharedPreferences(LauncherPreferences, FileCreationMode.Private)
            ?.GetString(LauncherLanguageKey, "") ?? "";

    private string FormatText(int resourceId, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, GetString(resourceId), values);

    private void ShowLauncherLanguageDialog()
    {
        var current = GetLauncherLanguage(this);
        var selectedLanguage = (current is "en" or "ru"
            ? current
            : Resources?.Configuration?.Locales?.Get(0)?.Language) == "ru" ? "ru" : "en";
        var options = new LinearLayout(this) { Orientation = Orientation.Vertical };
        options.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), LauncherTheme.Dp(8));

        Dialog? dialog = null;
        foreach (var (tag, labelId) in LauncherLanguages)
        {
            var selected = tag == selectedLanguage;
            var button = LauncherUiHelper.CreateButton(this, GetString(labelId),
                selected ? LauncherTheme.ControlHigh : LauncherTheme.ControlMid);
            button.Selected = selected;
            button.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(36))
            {
                BottomMargin = LauncherTheme.Dp(4)
            };
            button.Click += (_, _) =>
            {
                dialog?.Dismiss();
                if (current == tag)
                    return;

                GetSharedPreferences(LauncherPreferences, FileCreationMode.Private)
                    ?.Edit()?.PutString(LauncherLanguageKey, tag)?.Apply();
                Recreate();
            };
            options.AddView(button);
        }

        dialog = LauncherUiHelper.CreateThemedModal(this, GetString(Resource.String.launcher_language),
            options, [], maxWidthDp: 360, wrapBodyInScroll: false);
    }
}
