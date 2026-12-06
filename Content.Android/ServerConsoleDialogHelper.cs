using System;
using System.Collections.Generic;
using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Content.Android.Launcher.UI;

namespace Content.Android;

internal static class ServerConsoleDialogHelper
{
    public static void Show(
        Activity activity,
        string filesDir,
        Func<string, bool> sendCommand,
        Action? onStopServer = null)
    {
        var dp = LauncherTheme.Dp;
        var root = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        root.SetPadding(dp(12), dp(10), dp(12), dp(10));

        var statusRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = dp(6)
            }
        };
        statusRow.SetGravity(GravityFlags.CenterVertical);

        var statusTv = new TextView(activity)
        {
            TextSize = 11.5f,
            Typeface = Typeface.DefaultBold,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        statusRow.AddView(statusTv);

        var quickRow = new HorizontalScrollView(activity)
        {
            HorizontalScrollBarEnabled = false,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        };
        var quickInner = new LinearLayout(activity) { Orientation = Orientation.Horizontal };
        quickRow.AddView(quickInner);
        statusRow.AddView(quickRow);
        root.AddView(statusRow);

        var scroll = new ScrollView(activity)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        scroll.Background = LauncherTheme.CreateBox(LauncherTheme.InputBackground, 4, LauncherTheme.Separator);

        var logTv = new TextView(activity)
        {
            TextSize = 10.5f,
            Typeface = Typeface.Monospace
        };
        logTv.SetTextColor(LauncherTheme.Foreground);
        logTv.SetPadding(dp(8), dp(6), dp(8), dp(6));
        logTv.SetTextIsSelectable(true);
        scroll.AddView(logTv);
        root.AddView(scroll);

        var inputRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = dp(8)
            }
        };
        inputRow.SetGravity(GravityFlags.CenterVertical);

        var cmdInput = LauncherUiHelper.CreateInput(
            activity,
            activity.GetString(Resource.String.launcher_console_input),
            null,
            global::Android.Text.InputTypes.ClassText,
            global::Android.Views.InputMethods.ImeAction.Send);
        cmdInput.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = dp(6)
        };
        inputRow.AddView(cmdInput);

        var sendBtn = LauncherUiHelper.CreateButton(activity, activity.GetString(Resource.String.launcher_console_send), LauncherTheme.ControlHigh, Color.White, null, 11.5f, true, 36, 3f);
        sendBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, dp(36));
        inputRow.AddView(sendBtn);
        root.AddView(inputRow);

        var actions = new List<LauncherUiHelper.ModalAction>();
        if (onStopServer != null)
        {
            actions.Add(new LauncherUiHelper.ModalAction(activity.GetString(Resource.String.launcher_console_stop), LauncherTheme.ControlDanger, Color.White, _ =>
            {
                onStopServer();
            }, 1f));
        }
        actions.Add(new LauncherUiHelper.ModalAction(activity.GetString(Resource.String.launcher_close), LauncherTheme.ControlMid, LauncherTheme.Foreground, d => d.Dismiss(), 1f));

        var dialog = LauncherUiHelper.CreateThemedModal(
            activity,
            activity.GetString(Resource.String.launcher_console_title),
            root,
            actions,
            cancelable: true,
            widthFraction: 0.92f,
            maxWidthDp: 860,
            wrapBodyInScroll: false,
            heightFraction: 0.88f);

        dialog.Window?.SetSoftInputMode(SoftInput.AdjustResize);

        var lastText = string.Empty;
        var handler = new Handler(Looper.MainLooper!);
        var closed = false;

        void RefreshLog()
        {
            if (closed)
                return;

            var running = LocalServerConfig.TryGetServerStatus(activity, filesDir, out var state, out _, out var port, out var lan);
            statusTv.Text = running
                ? (lan ? $"LAN :{port} ({state})" : $"127.0.0.1:{port} ({state})")
                : "Stopped";
            statusTv.SetTextColor(running && state == "ready" ? LauncherTheme.SuccessText : LauncherTheme.NanoGold);

            var text = LocalServerConfig.ReadConsoleTail(filesDir);
            if (string.IsNullOrEmpty(text))
                text = "(no server console output yet)";

            if (text != lastText)
            {
                lastText = text;
                logTv.Text = text;
                scroll.Post(() => scroll.FullScroll(FocusSearchDirection.Down));
            }
        }

        void DispatchCommand(string command)
        {
            var trimmed = command.Trim();
            if (string.IsNullOrEmpty(trimmed))
                return;

            if (!sendCommand(trimmed))
            {
                Toast.MakeText(activity, activity.GetString(Resource.String.launcher_console_not_connected), ToastLength.Short)?.Show();
                return;
            }

            handler.PostDelayed(RefreshLog, 150);
        }

        foreach (var preset in new[] { "listplayers", "lsmap", "mem", "restartround", "help" })
        {
            var pill = LauncherUiHelper.CreateButton(activity, preset, LauncherTheme.ControlMid, LauncherTheme.Foreground, null, 10.5f, false, 28, 3f);
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, dp(28))
            {
                RightMargin = dp(5)
            };
            pill.LayoutParameters = lp;
            pill.Click += (_, _) => DispatchCommand(preset);
            quickInner.AddView(pill);
        }

        sendBtn.Click += (_, _) =>
        {
            var text = cmdInput.Text ?? string.Empty;
            cmdInput.Text = string.Empty;
            DispatchCommand(text);
        };

        cmdInput.EditorAction += (_, e) =>
        {
            if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Send ||
                e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                (e.Event?.KeyCode == Keycode.Enter && e.Event.Action == KeyEventActions.Down))
            {
                sendBtn.PerformClick();
                e.Handled = true;
            }
        };

        Action? tick = null;
        tick = () =>
        {
            if (closed)
                return;
            RefreshLog();
            handler.PostDelayed(tick!, 500);
        };

        dialog.DismissEvent += (_, _) =>
        {
            closed = true;
            handler.RemoveCallbacksAndMessages(null);
        };

        RefreshLog();
        handler.PostDelayed(tick, 500);
    }
}
