using System;
using System.Collections.Generic;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;

namespace Content.Android.Launcher.UI;

public static class LauncherUiHelper
{
    public sealed record ModalAction(string Text, Color Background, Color Foreground, Action<Dialog> OnClick, float Weight = 1f);

    public static Button CreateButton(
        Context ctx,
        string text,
        Color bg,
        Color? fg = null,
        Color? border = null,
        float textSizeSp = 11f,
        bool bold = false,
        int heightDp = 34,
        float radiusDp = 3f)
    {
        var btn = new Button(ctx)
        {
            Text = text,
            TextSize = textSizeSp,
            Typeface = bold ? Typeface.DefaultBold : Typeface.Default
        };
        btn.SetAllCaps(false);
        btn.Background = LauncherTheme.CreateBox(bg, radiusDp, border ?? (bg == LauncherTheme.PopupBackground ? LauncherTheme.Separator : null));
        btn.SetTextColor(fg ?? LauncherTheme.Foreground);
        btn.SetPadding(LauncherTheme.Dp(10), 0, LauncherTheme.Dp(10), 0);
        btn.SetMinHeight(0);
        btn.SetMinimumHeight(0);
        btn.SetMinWidth(0);
        btn.SetMinimumWidth(0);
        if (heightDp > 0)
        {
            btn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, LauncherTheme.Dp(heightDp));
        }
        return btn;
    }

    public static EditText CreateInput(
        Context ctx,
        string hint,
        string? initialText = null,
        InputTypes inputType = InputTypes.ClassText,
        ImeAction imeAction = ImeAction.Done)
    {
        var input = new EditText(ctx)
        {
            Text = initialText ?? string.Empty,
            Hint = hint,
            TextSize = 12,
            InputType = inputType,
            ImeOptions = (ImeAction)ImeFlags.NoExtractUi | imeAction
        };
        input.SetHintTextColor(LauncherTheme.ForegroundMuted);
        input.SetTextColor(LauncherTheme.Foreground);
        input.Background = LauncherTheme.CreateBox(LauncherTheme.InputBackground, 3, LauncherTheme.ControlMid);
        input.SetPadding(LauncherTheme.Dp(10), LauncherTheme.Dp(7), LauncherTheme.Dp(10), LauncherTheme.Dp(7));
        return input;
    }

    public static TextView CreateSectionTitle(Context ctx, string text, int topMarginDp = 10, int bottomMarginDp = 4)
    {
        var tv = new TextView(ctx)
        {
            Text = text.ToUpperInvariant(),
            TextSize = 10,
            Typeface = Typeface.DefaultBold
        };
        tv.SetTextColor(LauncherTheme.NanoGold);
        tv.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(topMarginDp),
            BottomMargin = LauncherTheme.Dp(bottomMarginDp)
        };
        return tv;
    }

    public static TextView CreateBodyText(Context ctx, string text, float sizeSp = 12f, Color? color = null)
    {
        var tv = new TextView(ctx)
        {
            Text = text,
            TextSize = sizeSp
        };
        tv.SetTextColor(color ?? LauncherTheme.Foreground);
        return tv;
    }

    public static View CreateDivider(Context ctx, int heightDp = 1, Color? color = null)
    {
        var v = new View(ctx);
        v.SetBackgroundColor(color ?? LauncherTheme.Separator);
        v.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, LauncherTheme.Dp(heightDp));
        return v;
    }

    public static LinearLayout CreateSliderRow(
        Context ctx,
        string title,
        string? subtitle,
        float min,
        float max,
        float step,
        float initial,
        Func<float, string> formatter,
        Action<float> onChanged)
    {
        var card = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical
        };
        card.Background = LauncherTheme.CreateBox(LauncherTheme.CardBackground, 4, LauncherTheme.Separator);
        card.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(9), LauncherTheme.Dp(12), LauncherTheme.Dp(9));
        card.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = LauncherTheme.Dp(6)
        };

        var topRow = new LinearLayout(ctx)
        {
            Orientation = Orientation.Horizontal
        };
        topRow.SetGravity(GravityFlags.CenterVertical);

        var textCol = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        var titleTv = new TextView(ctx)
        {
            Text = title,
            TextSize = 12,
            Typeface = Typeface.DefaultBold
        };
        titleTv.SetTextColor(LauncherTheme.Foreground);
        textCol.AddView(titleTv);

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var subTv = new TextView(ctx)
            {
                Text = subtitle,
                TextSize = 10
            };
            subTv.SetTextColor(LauncherTheme.SubText);
            textCol.AddView(subTv);
        }
        topRow.AddView(textCol);

        var clampedInitial = Math.Clamp(initial, min, max);
        var valBadge = new TextView(ctx)
        {
            Text = formatter(clampedInitial),
            TextSize = 11,
            Typeface = Typeface.DefaultBold
        };
        valBadge.SetTextColor(LauncherTheme.NanoGold);
        valBadge.Background = LauncherTheme.CreateBox(LauncherTheme.InputBackground, 3, LauncherTheme.ControlMid);
        valBadge.SetPadding(LauncherTheme.Dp(8), LauncherTheme.Dp(3), LauncherTheme.Dp(8), LauncherTheme.Dp(3));
        topRow.AddView(valBadge);

        card.AddView(topRow);

        var totalSteps = Math.Max(1, (int)MathF.Round((max - min) / step));
        var initProg = Math.Clamp((int)MathF.Round((clampedInitial - min) / step), 0, totalSteps);
        var seekBar = new SeekBar(ctx)
        {
            Max = totalSteps,
            Progress = initProg
        };
        seekBar.ProgressDrawable?.SetColorFilter(LauncherTheme.NanoGold, PorterDuff.Mode.SrcIn!);
        seekBar.Thumb?.SetColorFilter(LauncherTheme.NanoGold, PorterDuff.Mode.SrcIn!);
        seekBar.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = LauncherTheme.Dp(4)
        };
        seekBar.ProgressChanged += (_, e) =>
        {
            if (!e.FromUser)
                return;
            var val = Math.Clamp(min + e.Progress * step, min, max);
            val = MathF.Round(val / step) * step;
            valBadge.Text = formatter(val);
            onChanged(val);
        };
        card.AddView(seekBar);

        return card;
    }

    public static Dialog CreateThemedModal(
        Activity activity,
        string title,
        View content,
        IReadOnlyList<ModalAction> actions,
        bool cancelable = true,
        Action? onCancel = null,
        float widthFraction = 0.88f,
        int maxWidthDp = 760,
        bool wrapBodyInScroll = true,
        float? heightFraction = null)
    {
        var dialog = new Dialog(activity);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        dialog.SetCancelable(cancelable);
        dialog.SetCanceledOnTouchOutside(cancelable);
        if (onCancel != null)
            dialog.SetOnCancelListener(new ModalCancelListener(onCancel));

        var frame = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        frame.Background = LauncherTheme.CreateBox(LauncherTheme.PopupBackground, 5, LauncherTheme.Separator, 1.5f);

        var header = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal
        };
        header.SetBackgroundColor(LauncherTheme.HeaderBackground);
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(LauncherTheme.Dp(16), LauncherTheme.Dp(10), LauncherTheme.Dp(12), LauncherTheme.Dp(10));

        var titleTv = new TextView(activity)
        {
            Text = title,
            TextSize = 15,
            Typeface = Typeface.DefaultBold,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        titleTv.SetTextColor(LauncherTheme.NanoGold);
        header.AddView(titleTv);

        if (cancelable)
        {
            var closeX = CreateButton(activity, "✕", LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 11f, true, 26, 3f);
            closeX.ContentDescription = activity.GetString(Resource.String.launcher_close);
            closeX.SetPadding(LauncherTheme.Dp(9), 0, LauncherTheme.Dp(9), 0);
            closeX.Click += (_, _) =>
            {
                onCancel?.Invoke();
                dialog.Dismiss();
            };
            header.AddView(closeX);
        }

        frame.AddView(header);
        frame.AddView(CreateDivider(activity, 2, LauncherTheme.NanoGold));

        var bodyHostLayout = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f);
        if (wrapBodyInScroll)
        {
            var scroll = new ScrollView(activity)
            {
                LayoutParameters = bodyHostLayout,
                FillViewport = true
            };
            scroll.AddView(content);
            frame.AddView(scroll);
        }
        else
        {
            content.LayoutParameters = bodyHostLayout;
            frame.AddView(content);
        }

        if (actions.Count > 0)
        {
            frame.AddView(CreateDivider(activity, 1, LauncherTheme.Separator));
            var footer = new LinearLayout(activity)
            {
                Orientation = Orientation.Horizontal
            };
            footer.SetBackgroundColor(LauncherTheme.HeaderBackground);
            footer.SetPadding(LauncherTheme.Dp(12), LauncherTheme.Dp(8), LauncherTheme.Dp(12), LauncherTheme.Dp(8));

            for (var i = 0; i < actions.Count; i++)
            {
                var act = actions[i];
                var btn = CreateButton(activity, act.Text, act.Background, act.Foreground, null, 11.5f, true, 34, 3f);
                var lp = new LinearLayout.LayoutParams(0, LauncherTheme.Dp(34), act.Weight);
                if (i < actions.Count - 1)
                    lp.RightMargin = LauncherTheme.Dp(8);
                btn.LayoutParameters = lp;
                btn.Click += (_, _) => act.OnClick(dialog);
                footer.AddView(btn);
            }
            frame.AddView(footer);
        }

        dialog.SetContentView(frame);

        var dm = activity.Resources?.DisplayMetrics;
        var winW = dm != null
            ? Math.Min((int)(dm.WidthPixels * widthFraction), LauncherTheme.Dp(maxWidthDp))
            : ViewGroup.LayoutParams.MatchParent;
        var winH = heightFraction.HasValue && dm != null
            ? (int)(dm.HeightPixels * heightFraction.Value)
            : ViewGroup.LayoutParams.WrapContent;

        dialog.Show();
        if (dialog.Window != null)
        {
            dialog.Window.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
            dialog.Window.SetLayout(winW, winH);
            ApplyImmersiveToWindow(dialog.Window);
        }

        return dialog;
    }

    public static void ApplyImmersiveToWindow(Window? window)
    {
        if (window == null)
            return;
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                window.InsetsController?.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
            }
            else
            {
#pragma warning disable CS0618
                window.DecorView.SystemUiVisibility = (StatusBarVisibility)(
                    SystemUiFlags.Fullscreen |
                    SystemUiFlags.HideNavigation |
                    SystemUiFlags.ImmersiveSticky |
                    SystemUiFlags.LayoutStable);
#pragma warning restore CS0618
            }
        }
        catch { }
    }

    private sealed class ModalCancelListener(Action onCancel) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => onCancel();
    }
}
