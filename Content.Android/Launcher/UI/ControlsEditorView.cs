using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Path = System.IO.Path;

namespace Content.Android.Launcher.UI;

public sealed class MobileButtonConfig
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Key { get; set; } = "";
    public float Size { get; set; } = 50f;
    public bool IsDeleted { get; set; }
    public bool IsCustom { get; set; }
    public bool IsToggle { get; set; }
    public Color Accent { get; set; } = Color.Rgb(210, 210, 210);
    public float X { get; set; }
    public float Y { get; set; }
    public bool HasCustomPosition { get; set; }
    public bool HasCustomSize { get; set; }
}

public sealed class MobileLayoutState
{
    public Vector2 ViewportSize { get; set; } = new(1000f, 450f);
    public Vector2? StickCustomPosition { get; set; }
    public Vector2 StickDefaultPosition { get; set; }
    public float StickDiameter { get; set; } = 170f;
    public float ControlsScale { get; set; } = 1.0f;
    public float ControlsOpacity { get; set; } = 0.85f;
    public float StickScale { get; set; } = 1.0f;
    public List<MobileButtonConfig> Buttons { get; set; } = new();
}

public static class MobileControlsLayoutCodec
{
    private static readonly string[] ProtectedIds = ["edit", "hide", "esc", "keyb", "more"];

    public const float DefaultControlsScale = 2.0f;

    public static void EnsureScaleMigrated(ISharedPreferences? prefs)
    {
        if (prefs == null || prefs.GetBoolean("mobile_scale_migrated_v2", false))
            return;
        var ed = prefs.Edit();
        if (ed == null)
            return;
        if (prefs.Contains("mobile_scale"))
        {
            var cur = prefs.GetFloat("mobile_scale", DefaultControlsScale);
            if (cur <= 1.25f)
                ed.PutFloat("mobile_scale", DefaultControlsScale);
        }
        ed.PutBoolean("mobile_scale_migrated_v2", true);
        ed.Apply();
    }

    public static Vector2 EstimateGameViewport(Context ctx, string? filesDir, string resolution, float guiScale)
    {
        var effectiveUiScale = guiScale > 0.1f ? guiScale : 1.0f;

        // First try exact viewport reported by MobileControlsOverlay on last game launch if resolution matches default.
        if (!string.IsNullOrEmpty(filesDir) && resolution == "native" && MathF.Abs(effectiveUiScale - 1.0f) < 0.05f)
        {
            try
            {
                var debugPath = Path.Combine(filesDir, "mobile-controls-debug.txt");
                if (File.Exists(debugPath))
                {
                    foreach (var line in File.ReadLines(debugPath))
                    {
                        if (!line.StartsWith("overlay_size=", StringComparison.Ordinal))
                            continue;
                        var raw = line.Substring("overlay_size=".Length).Trim().Trim('<', '>');
                        var parts = raw.Split(',');
                        if (parts.Length == 2 &&
                            float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ow) &&
                            float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var oh) &&
                            ow >= 320f && oh >= 200f)
                        {
                            return new Vector2(ow, oh);
                        }
                    }
                }
            }
            catch { }
        }

        var dm = ctx.Resources?.DisplayMetrics;
        var screenW = dm != null ? Math.Max(dm.WidthPixels, dm.HeightPixels) : 2400;
        var screenH = dm != null ? Math.Min(dm.WidthPixels, dm.HeightPixels) : 1080;
        if (screenH <= 0) screenH = 1080;
        if (screenW <= 0) screenW = 2400;
        var aspect = (float)screenW / screenH;

        int targetH = resolution switch
        {
            "720p" => Math.Min(720, screenH),
            "900p" => Math.Min(900, screenH),
            "1080p" => Math.Min(1080, screenH),
            _ => screenH
        };
        var targetW = targetH * aspect;

        // Match RobustToolbox AutoScale (ResAutoScaleLower ~1080x720, Upper 1920x1080, Min 0.5)
        var autoRatioX = Math.Clamp((targetW - 1080f) / (1920f - 1080f) * effectiveUiScale, 0.5f, effectiveUiScale);
        var autoRatioY = Math.Clamp((targetH - 720f) / (1080f - 720f) * effectiveUiScale, 0.5f, effectiveUiScale);
        var actualUiScale = MathF.Min(autoRatioX, autoRatioY);
        if (actualUiScale < 0.25f) actualUiScale = 0.25f;

        return new Vector2(targetW / actualUiScale, targetH / actualUiScale);
    }

    public static float ComputeLayoutScale(Vector2 viewport, float controlsScale)
    {
        var userMult = Math.Clamp(controlsScale, 0.6f, 3.0f) / 2.0f;
        var screenFit = Math.Clamp(MathF.Min(viewport.Y / 720f, viewport.X / 1280f), 0.75f, 2.40f);
        return userMult * screenFit;
    }

    public static float ComputeStickDiameter(Vector2 viewport, float controlsScale, float stickScale)
    {
        var uScale = ComputeLayoutScale(viewport, controlsScale);
        return 70f * uScale * stickScale * 2f + 20f;
    }

    public static List<MobileButtonConfig> CreateDefaultButtons(Vector2 viewport, float scale)
    {
        var uScale = ComputeLayoutScale(viewport, scale);
        var list = new List<MobileButtonConfig>();

        var useSize = 80f * uScale;
        var useX = viewport.X - useSize - 52f * uScale;
        var useY = viewport.Y - useSize - 18f * uScale;
        list.Add(new MobileButtonConfig { Id = "use", Label = "USE", Key = "Z", Size = useSize, X = useX, Y = useY, Accent = Color.Rgb(0, 180, 216) });

        var interSize = 68f * uScale;
        var interX = useX - interSize - 14f * uScale;
        var interY = useY - 6f * uScale;
        list.Add(new MobileButtonConfig { Id = "inter", Label = "INTER", Key = "E", Size = interSize, X = interX, Y = interY, Accent = Color.Rgb(46, 204, 113) });

        var cmbtSize = 68f * uScale;
        var cmbtX = interX - cmbtSize - 12f * uScale;
        var cmbtY = interY - 20f * uScale;
        list.Add(new MobileButtonConfig { Id = "cmbt", Label = "CMBT", Key = "Num1", Size = cmbtSize, X = cmbtX, Y = cmbtY, Accent = Color.Rgb(231, 76, 60) });

        var handSize = 64f * uScale;
        var handX = useX + 4f * uScale;
        var handY = useY - handSize - 14f * uScale;
        list.Add(new MobileButtonConfig { Id = "hand", Label = "HAND", Key = "X", Size = handSize, X = handX, Y = handY, Accent = Color.Rgb(243, 156, 18) });

        var throwSize = 64f * uScale;
        var throwX = interX - 2f * uScale;
        var throwY = interY - throwSize - 14f * uScale;
        list.Add(new MobileButtonConfig { Id = "throw", Label = "THROW", Key = "Throw", Size = throwSize, X = throwX, Y = throwY, Accent = Color.Rgb(230, 81, 0) });

        var bagSize = 60f * uScale;
        var bagX = handX + 2f * uScale;
        var bagY = handY - bagSize - 12f * uScale;
        list.Add(new MobileButtonConfig { Id = "bag", Label = "BAG", Key = "V", Size = bagSize, X = bagX, Y = bagY, Accent = Color.Rgb(26, 188, 156) });

        var dropSize = 60f * uScale;
        var dropX = throwX;
        var dropY = throwY - dropSize - 12f * uScale;
        list.Add(new MobileButtonConfig { Id = "drop", Label = "DROP", Key = "Q", Size = dropSize, X = dropX, Y = dropY, Accent = Color.Rgb(224, 86, 86) });

        var modSize = 56f * uScale;
        var secX = cmbtX - modSize - 12f * uScale;
        var secY = cmbtY + 6f * uScale;
        list.Add(new MobileButtonConfig { Id = "sec", Label = "SEC", Key = "Secondary", Size = modSize, X = secX, Y = secY, IsToggle = true, Accent = Color.Rgb(230, 126, 34) });

        var pullX = cmbtX + 4f * uScale;
        var pullY = cmbtY - modSize - 12f * uScale;
        list.Add(new MobileButtonConfig { Id = "pull", Label = "PULL", Key = "Control", Size = modSize, X = pullX, Y = pullY, IsToggle = true, Accent = Color.Rgb(155, 89, 182) });

        var altX = secX;
        var altY = secY - modSize - 12f * uScale;
        list.Add(new MobileButtonConfig { Id = "alt", Label = "ALT", Key = "Alt", Size = modSize, X = altX, Y = altY, IsToggle = true, Accent = Color.Rgb(241, 196, 15) });

        var examX = altX;
        var examY = altY - modSize - 12f * uScale;
        list.Add(new MobileButtonConfig { Id = "exam", Label = "EXAM", Key = "Shift", Size = modSize, X = examX, Y = examY, IsToggle = true, Accent = Color.Rgb(52, 152, 219) });

        foreach (var b in list)
        {
            b.X = Math.Clamp(b.X, 0f, Math.Max(0f, viewport.X - b.Size));
            b.Y = Math.Clamp(b.Y, 0f, Math.Max(0f, viewport.Y - b.Size));
        }

        return list;
    }

    public static MobileLayoutState LoadState(ISharedPreferences? prefs, Context ctx, string? filesDir)
    {
        EnsureScaleMigrated(prefs);
        var scale = Math.Clamp(prefs?.GetFloat("mobile_scale", DefaultControlsScale) ?? DefaultControlsScale, 0.8f, 2.8f);
        var opacity = Math.Clamp(prefs?.GetFloat("mobile_opacity", 0.85f) ?? 0.85f, 0.2f, 1.0f);
        var stickScale = Math.Clamp(prefs?.GetFloat("mobile_stick_scale", 1.0f) ?? 1.0f, 0.5f, 2.0f);
        var guiScale = Math.Clamp(prefs?.GetFloat("gui_scale", 1.0f) ?? 1.0f, 0.5f, 2.0f);
        var resolution = prefs?.GetString("display_resolution", "native") ?? "native";
        var viewport = EstimateGameViewport(ctx, filesDir, resolution, guiScale);

        var uScale = ComputeLayoutScale(viewport, scale);
        var stickRadius = 70f * uScale * stickScale;
        var stickDiameter = stickRadius * 2f + 20f;
        var defStickPos = new Vector2(
            Math.Clamp(64f * uScale, 0f, Math.Max(0f, viewport.X - stickDiameter)),
            Math.Clamp(viewport.Y * 0.65f - stickRadius, 0f, Math.Max(0f, viewport.Y - stickDiameter)));

        var state = new MobileLayoutState
        {
            ViewportSize = viewport,
            ControlsScale = scale,
            ControlsOpacity = opacity,
            StickScale = stickScale,
            StickDefaultPosition = defStickPos,
            StickDiameter = stickDiameter,
            Buttons = CreateDefaultButtons(viewport, scale)
        };

        var layout = prefs?.GetString("mobile_layout", "") ?? "";
        if (!string.IsNullOrWhiteSpace(layout))
        {
            ApplySerializedToState(state, layout);
        }

        return state;
    }

    private static Vector2 ResolveSavedCoord(float x, float y, Vector2 viewport)
    {
        if (x is >= 0f and <= 1f && y is >= 0f and <= 1f)
            return new Vector2(x * viewport.X, y * viewport.Y);
        return new Vector2(x, y);
    }

    private static string FormatNormalizedCoord(float x, float y, Vector2 viewport)
    {
        var nx = viewport.X > 1f ? Math.Clamp(x / viewport.X, 0f, 1f) : 0f;
        var ny = viewport.Y > 1f ? Math.Clamp(y / viewport.Y, 0f, 1f) : 0f;
        return $"{nx.ToString("F4", CultureInfo.InvariantCulture)},{ny.ToString("F4", CultureInfo.InvariantCulture)}";
    }

    public static void ApplySerializedToState(MobileLayoutState state, string layout)
    {
        var entries = layout.Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var entry in entries)
        {
            var parts = entry.Split(':');
            if (parts.Length < 2) continue;

            if (parts[0] == "stick" && parts.Length >= 2)
            {
                var coords = parts[1].Split(',');
                if (coords.Length == 2 &&
                    float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var sx) &&
                    float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var sy))
                {
                    var resolved = ResolveSavedCoord(sx, sy, state.ViewportSize);
                    state.StickCustomPosition = new Vector2(
                        Math.Clamp(resolved.X, 0f, Math.Max(0f, state.ViewportSize.X - state.StickDiameter)),
                        Math.Clamp(resolved.Y, 0f, Math.Max(0f, state.ViewportSize.Y - state.StickDiameter)));
                }
                continue;
            }

            if (parts[0] == "del" && parts.Length >= 2)
            {
                var delId = parts[1];
                if (ProtectedIds.Contains(delId, StringComparer.OrdinalIgnoreCase)) continue;
                var existing = state.Buttons.Find(b => b.Id == delId);
                if (existing != null) existing.IsDeleted = true;
                continue;
            }

            if (parts[0] == "custom" && parts.Length >= 5)
            {
                var id = parts[1];
                var label = parts[2];
                var key = parts[3];
                var coords = parts[4].Split(',');
                float cx = state.ViewportSize.X * 0.5f, cy = state.ViewportSize.Y * 0.5f, cSize = 50f * state.ControlsScale;
                if (coords.Length == 2 &&
                    float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) &&
                    float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py))
                {
                    var resolved = ResolveSavedCoord(px, py, state.ViewportSize);
                    cx = resolved.X;
                    cy = resolved.Y;
                }
                float ps = 0f;
                var hasSize = parts.Length >= 6 && float.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out ps);
                if (hasSize) cSize = ps;

                var existing = state.Buttons.Find(b => b.Id == id);
                if (existing == null)
                {
                    state.Buttons.Add(new MobileButtonConfig
                    {
                        Id = id,
                        Label = label,
                        Key = key,
                        Size = cSize,
                        X = cx,
                        Y = cy,
                        IsCustom = true,
                        HasCustomPosition = true,
                        HasCustomSize = hasSize,
                        Accent = Color.Rgb(173, 162, 75)
                    });
                }
                else
                {
                    existing.Label = label;
                    existing.Key = key;
                    existing.Size = cSize;
                    existing.X = cx;
                    existing.Y = cy;
                    existing.HasCustomPosition = true;
                    existing.HasCustomSize = hasSize;
                }
                continue;
            }

            if (parts[0] == "btn" && parts.Length >= 5)
            {
                var id = parts[1];
                var label = parts[2];
                var key = parts[3];
                var coords = parts[4].Split(',');
                var existing = state.Buttons.Find(b => b.Id == id);
                if (existing != null)
                {
                    if (!string.IsNullOrWhiteSpace(label)) existing.Label = label;
                    if (!string.IsNullOrWhiteSpace(key)) existing.Key = key;
                    if (coords.Length == 2 &&
                        float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) &&
                        float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py))
                    {
                        var resolved = ResolveSavedCoord(px, py, state.ViewportSize);
                        existing.X = resolved.X;
                        existing.Y = resolved.Y;
                        existing.HasCustomPosition = true;
                    }
                    if (parts.Length >= 6 && float.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var ps))
                    {
                        existing.Size = ps;
                        existing.HasCustomSize = true;
                    }
                }
                continue;
            }

            var btnId = parts[0];
            var bCoords = parts[1].Split(',');
            var bExisting = state.Buttons.Find(b => b.Id == btnId);
            if (bExisting != null)
            {
                if (bCoords.Length == 2 &&
                    float.TryParse(bCoords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) &&
                    float.TryParse(bCoords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py))
                {
                    var resolved = ResolveSavedCoord(px, py, state.ViewportSize);
                    bExisting.X = resolved.X;
                    bExisting.Y = resolved.Y;
                    bExisting.HasCustomPosition = true;
                }
                if (parts.Length >= 3 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ps))
                {
                    bExisting.Size = ps;
                    bExisting.HasCustomSize = true;
                }
            }
        }
    }

    public static string SerializeState(MobileLayoutState state)
    {
        var parts = new List<string>();
        if (state.StickCustomPosition.HasValue)
        {
            var sp = state.StickCustomPosition.Value;
            parts.Add($"stick:{FormatNormalizedCoord(sp.X, sp.Y, state.ViewportSize)}");
        }

        foreach (var b in state.Buttons)
        {
            if (ProtectedIds.Contains(b.Id, StringComparer.OrdinalIgnoreCase)) continue;
            if (b.IsDeleted)
            {
                parts.Add($"del:{b.Id}");
                continue;
            }

            var sizeSuffix = (b.HasCustomSize || b.IsCustom)
                ? $":{b.Size.ToString("F0", CultureInfo.InvariantCulture)}"
                : "";
            if (b.IsCustom)
            {
                parts.Add($"custom:{b.Id}:{b.Label}:{b.Key}:{FormatNormalizedCoord(b.X, b.Y, state.ViewportSize)}{sizeSuffix}");
            }
            else
            {
                parts.Add($"btn:{b.Id}:{b.Label}:{b.Key}:{FormatNormalizedCoord(b.X, b.Y, state.ViewportSize)}{sizeSuffix}");
            }
        }

        return string.Join(";", parts);
    }

    public static void SyncFromClientConfigIfNewer(ISharedPreferences? prefs, string? filesDir)
    {
        if (prefs == null || string.IsNullOrEmpty(filesDir))
            return;

        try
        {
            var cfgPath = Path.Combine(filesDir, "client_config.toml");
            if (!File.Exists(cfgPath))
                return;

            var cfgTicks = File.GetLastWriteTimeUtc(cfgPath).Ticks;
            var launcherTicks = prefs.GetLong("mobile_last_launcher_edit_ticks", 0L);
            if (cfgTicks <= launcherTicks)
                return;

            string? section = null;
            string? tomlLayout = null;
            float? tomlScale = null;
            float? tomlOpacity = null;
            float? tomlStick = null;
            bool? tomlFloatingStick = null;
            float? tomlUiScale = null;

            foreach (var rawLine in File.ReadLines(cfgPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line.Substring(0, eq).Trim();
                var v = line.Substring(eq + 1).Trim();

                if (string.Equals(section, "mobile", StringComparison.OrdinalIgnoreCase))
                {
                    if (k == "controls_layout" && v.StartsWith('"') && v.EndsWith('"') && v.Length >= 2)
                        tomlLayout = v.Substring(1, v.Length - 2);
                    else if (k == "controls_scale" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var sv))
                        tomlScale = sv;
                    else if (k == "controls_opacity" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var ov))
                        tomlOpacity = ov;
                    else if (k == "thumbstick_scale" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var stv))
                        tomlStick = stv;
                    else if (k == "floating_stick" && bool.TryParse(v, out var fsv))
                        tomlFloatingStick = fsv;
                }
                else if (string.Equals(section, "display", StringComparison.OrdinalIgnoreCase))
                {
                    if (k == "uiScale" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var uv) && uv > 0.1f)
                        tomlUiScale = uv;
                }
            }

            var ed = prefs.Edit();
            if (ed == null) return;
            if (tomlLayout != null) ed.PutString("mobile_layout", tomlLayout);
            if (tomlScale.HasValue) ed.PutFloat("mobile_scale", Math.Clamp(tomlScale.Value, 0.6f, 2.8f));
            if (tomlOpacity.HasValue) ed.PutFloat("mobile_opacity", Math.Clamp(tomlOpacity.Value, 0.2f, 1.0f));
            if (tomlStick.HasValue) ed.PutFloat("mobile_stick_scale", Math.Clamp(tomlStick.Value, 0.5f, 2.0f));
            if (tomlFloatingStick.HasValue) ed.PutBoolean("mobile_floating_stick", tomlFloatingStick.Value);
            if (tomlUiScale.HasValue) ed.PutFloat("gui_scale", Math.Clamp(tomlUiScale.Value, 0.5f, 2.0f));
            ed.PutLong("mobile_last_launcher_edit_ticks", cfgTicks);
            ed.Apply();
        }
        catch { }
    }
}

public sealed class HudPreviewCanvas : View
{
    private readonly MobileLayoutState _state;
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly Paint _textPaint = new(PaintFlags.AntiAlias);

    public string? SelectedId { get; set; } = "use";
    public bool SnapToGrid { get; set; } = true;
    public Action<string?>? OnSelectionChanged { get; set; }
    public Action? OnLayoutCommitted { get; set; }

    private bool _draggingStick;
    private MobileButtonConfig? _draggingBtn;
    private Vector2 _dragOffsetGame;

    public HudPreviewCanvas(Context ctx, MobileLayoutState state) : base(ctx)
    {
        _state = state;
        Clickable = true;
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        var w = MeasureSpec.GetSize(widthMeasureSpec);
        var hMode = MeasureSpec.GetMode(heightMeasureSpec);
        var hSize = MeasureSpec.GetSize(heightMeasureSpec);
        if (hMode == MeasureSpecMode.Exactly && hSize > 0)
        {
            SetMeasuredDimension(w, hSize);
            return;
        }
        var aspect = _state.ViewportSize.Y / Math.Max(1f, _state.ViewportSize.X);
        var desiredH = (int)MathF.Round(w * aspect);
        var maxH = (hMode == MeasureSpecMode.AtMost && hSize > 0) ? hSize : LauncherTheme.Dp(260);
        if (desiredH > maxH)
            desiredH = maxH;
        SetMeasuredDimension(w, Math.Max(desiredH, LauncherTheme.Dp(150)));
    }

    private RectF GetStageRect()
    {
        var pad = LauncherTheme.Dp(8);
        var availW = Math.Max(10f, Width - pad * 2f);
        var availH = Math.Max(10f, Height - pad * 2f);
        var vpAspect = _state.ViewportSize.X / Math.Max(1f, _state.ViewportSize.Y);
        var stageW = availW;
        var stageH = stageW / vpAspect;
        if (stageH > availH)
        {
            stageH = availH;
            stageW = stageH * vpAspect;
        }
        var left = (Width - stageW) / 2f;
        var top = (Height - stageH) / 2f;
        return new RectF(left, top, left + stageW, top + stageH);
    }

    private Vector2 ToGameCoords(float viewX, float viewY, RectF stage)
    {
        var gx = ((viewX - stage.Left) / Math.Max(1f, stage.Width())) * _state.ViewportSize.X;
        var gy = ((viewY - stage.Top) / Math.Max(1f, stage.Height())) * _state.ViewportSize.Y;
        return new Vector2(gx, gy);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        var stage = GetStageRect();
        var s = stage.Width() / Math.Max(1f, _state.ViewportSize.X);

        // Stage outer box
        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Color.ParseColor("#16161B");
        canvas.DrawRoundRect(stage, 8f, 8f, _paint);
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = 2f;
        _paint.Color = LauncherTheme.AccentBorder;
        canvas.DrawRoundRect(stage, 8f, 8f, _paint);

        // Grid
        _paint.StrokeWidth = 1f;
        _paint.Color = Color.Argb(SnapToGrid ? 36 : 18, 173, 162, 75);
        for (float gx = 40f; gx < _state.ViewportSize.X; gx += 40f)
        {
            var vx = stage.Left + gx * s;
            canvas.DrawLine(vx, stage.Top, vx, stage.Bottom, _paint);
        }
        for (float gy = 40f; gy < _state.ViewportSize.Y; gy += 40f)
        {
            var vy = stage.Top + gy * s;
            canvas.DrawLine(stage.Left, vy, stage.Right, vy, _paint);
        }

        // In-game safe zone silhouettes (top toolbar, chat, status HUD, bottom hotbar)
        var uiZone = Math.Max(1f, _state.ViewportSize.Y / 1080f);
        DrawSafeZone(canvas, stage, s, 8f * uiZone, 8f * uiZone, 420f * uiZone, 52f * uiZone, Context!.GetString(Resource.String.launcher_layout_top_menu));
        DrawSafeZone(canvas, stage, s, _state.ViewportSize.X - 420f * uiZone, 8f * uiZone, 410f * uiZone, 180f * uiZone, Context!.GetString(Resource.String.launcher_layout_chat));
        DrawSafeZone(canvas, stage, s, _state.ViewportSize.X - 75f * uiZone, 240f * uiZone, 68f * uiZone, 360f * uiZone, Context!.GetString(Resource.String.launcher_layout_hud));
        DrawSafeZone(canvas, stage, s, _state.ViewportSize.X * 0.25f, _state.ViewportSize.Y - 76f * uiZone, _state.ViewportSize.X * 0.50f, 68f * uiZone, Context!.GetString(Resource.String.launcher_layout_hotbar));

        // Top center utility preview (ESC EDIT HIDE KB MORE)
        var uScale = MobileControlsLayoutCodec.ComputeLayoutScale(_state.ViewportSize, _state.ControlsScale);
        var escW = 54f * uScale;
        var editW = 58f * uScale;
        var hideW = 58f * uScale;
        var kbW = 46f * uScale;
        var moreW = 60f * uScale;
        var utilH = 28f * uScale;
        var gap = 7f * uScale;
        var totalUtil = escW + editW + hideW + kbW + moreW + gap * 4f;
        var ux = (_state.ViewportSize.X - totalUtil) / 2f;
        var uy = 4f * uScale;
        string[] utils = ["ESC", "EDIT", "HIDE", "KB", "MORE"];
        float[] widths = [escW, editW, hideW, kbW, moreW];
        for (int i = 0; i < utils.Length; i++)
        {
            var r = new RectF(stage.Left + ux * s, stage.Top + uy * s, stage.Left + (ux + widths[i]) * s, stage.Top + (uy + utilH) * s);
            _paint.SetStyle(Paint.Style.Fill);
            _paint.Color = Color.Argb(155, 14, 18, 26);
            canvas.DrawRoundRect(r, 4f, 4f, _paint);
            _paint.SetStyle(Paint.Style.Stroke);
            _paint.Color = Color.Argb(170, 140, 165, 200);
            canvas.DrawRoundRect(r, 4f, 4f, _paint);
            _textPaint.Color = Color.Argb(220, 235, 240, 248);
            _textPaint.TextSize = Math.Clamp(Math.Min(r.Height() * 0.48f, r.Width() * 0.28f), 7f, 13f);
            _textPaint.TextAlign = Paint.Align.Center;
            canvas.DrawText(utils[i], r.CenterX(), r.CenterY() + _textPaint.TextSize * 0.35f, _textPaint);
            ux += widths[i] + gap;
        }

        // Virtual Thumbstick
        var alphaByte = (int)Math.Clamp(_state.ControlsOpacity * 255f, 50f, 255f);
        var stickPos = _state.StickCustomPosition ?? _state.StickDefaultPosition;
        var stickCenterX = stage.Left + (stickPos.X + _state.StickDiameter / 2f) * s;
        var stickCenterY = stage.Top + (stickPos.Y + _state.StickDiameter / 2f) * s;
        var stickR = Math.Max(16f, 70f * uScale * _state.StickScale * s);
        var knobR = stickR * 0.42f;

        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Color.Argb((int)(alphaByte * 0.65f), 15, 15, 18);
        canvas.DrawCircle(stickCenterX, stickCenterY, stickR, _paint);

        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = SelectedId == "stick" ? 4f : 2f;
        _paint.Color = SelectedId == "stick" ? LauncherTheme.NanoGold : Color.Argb(alphaByte, 230, 230, 235);
        canvas.DrawCircle(stickCenterX, stickCenterY, stickR, _paint);

        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Color.Argb(alphaByte, 210, 210, 215);
        canvas.DrawCircle(stickCenterX, stickCenterY, knobR, _paint);

        // Action buttons
        foreach (var b in _state.Buttons)
        {
            if (b.IsDeleted) continue;
            var cx = stage.Left + (b.X + b.Size / 2f) * s;
            var cy = stage.Top + (b.Y + b.Size / 2f) * s;
            var br = Math.Max(10f, (b.Size / 2f) * s);
            var isSel = SelectedId == b.Id;

            _paint.SetStyle(Paint.Style.Fill);
            _paint.Color = Color.Argb((int)(alphaByte * 0.78f), 18, 22, 32);
            canvas.DrawCircle(cx, cy, br, _paint);

            _paint.SetStyle(Paint.Style.Stroke);
            _paint.StrokeWidth = isSel ? 4.5f : 2f;
            _paint.Color = isSel
                ? LauncherTheme.NanoGold
                : Color.Argb(alphaByte, b.Accent.R, b.Accent.G, b.Accent.B);
            canvas.DrawCircle(cx, cy, br, _paint);

            if (b.IsToggle)
            {
                _paint.SetStyle(Paint.Style.Fill);
                _paint.Color = Color.Argb(alphaByte, 46, 204, 113);
                canvas.DrawCircle(cx + br * 0.58f, cy - br * 0.58f, Math.Max(3f, br * 0.16f), _paint);
            }

            _textPaint.Color = Color.Argb(alphaByte, 245, 245, 250);
            _textPaint.TextSize = Math.Clamp(Math.Min(br * 0.50f, br * 1.38f / Math.Max(2, b.Label.Length)), 7.5f, 15f);
            _textPaint.TextAlign = Paint.Align.Center;
            _textPaint.FakeBoldText = true;
            canvas.DrawText(b.Label, cx, cy + _textPaint.TextSize * 0.35f, _textPaint);
        }
    }

    private void DrawSafeZone(Canvas canvas, RectF stage, float scale, float gx, float gy, float gw, float gh, string label)
    {
        var r = new RectF(
            stage.Left + gx * scale,
            stage.Top + gy * scale,
            stage.Left + Math.Min(_state.ViewportSize.X, gx + gw) * scale,
            stage.Top + Math.Min(_state.ViewportSize.Y, gy + gh) * scale);
        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Color.Argb(45, 70, 73, 102);
        canvas.DrawRoundRect(r, 4f, 4f, _paint);
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = 1f;
        _paint.Color = Color.Argb(85, 110, 115, 150);
        canvas.DrawRoundRect(r, 4f, 4f, _paint);

        _textPaint.Color = Color.Argb(120, 170, 175, 195);
        _textPaint.TextSize = Math.Max(12f, 11f * scale);
        _textPaint.TextAlign = Paint.Align.Center;
        canvas.DrawText(label, r.CenterX(), r.CenterY() + _textPaint.TextSize * 0.35f, _textPaint);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return base.OnTouchEvent(e);
        var stage = GetStageRect();
        var gamePos = ToGameCoords(e.GetX(), e.GetY(), stage);

        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _draggingBtn = null;
                _draggingStick = false;

                for (int i = _state.Buttons.Count - 1; i >= 0; i--)
                {
                    var b = _state.Buttons[i];
                    if (b.IsDeleted) continue;
                    var cx = b.X + b.Size / 2f;
                    var cy = b.Y + b.Size / 2f;
                    var hitR = Math.Max(26f, b.Size * 0.65f);
                    var dx = gamePos.X - cx;
                    var dy = gamePos.Y - cy;
                    if (dx * dx + dy * dy <= hitR * hitR)
                    {
                        _draggingBtn = b;
                        _dragOffsetGame = new Vector2(gamePos.X - b.X, gamePos.Y - b.Y);
                        SelectedId = b.Id;
                        OnSelectionChanged?.Invoke(b.Id);
                        Invalidate();
                        return true;
                    }
                }

                var stickPos = _state.StickCustomPosition ?? _state.StickDefaultPosition;
                var scx = stickPos.X + _state.StickDiameter / 2f;
                var scy = stickPos.Y + _state.StickDiameter / 2f;
                var sHitR = _state.StickDiameter * 0.55f;
                if ((gamePos.X - scx) * (gamePos.X - scx) + (gamePos.Y - scy) * (gamePos.Y - scy) <= sHitR * sHitR)
                {
                    _draggingStick = true;
                    _dragOffsetGame = new Vector2(gamePos.X - stickPos.X, gamePos.Y - stickPos.Y);
                    SelectedId = "stick";
                    OnSelectionChanged?.Invoke("stick");
                    Invalidate();
                    return true;
                }
                return true;

            case MotionEventActions.Move:
                if (_draggingBtn != null)
                {
                    var nx = gamePos.X - _dragOffsetGame.X;
                    var ny = gamePos.Y - _dragOffsetGame.Y;
                    if (SnapToGrid)
                    {
                        nx = MathF.Round(nx / 10f) * 10f;
                        ny = MathF.Round(ny / 10f) * 10f;
                    }
                    _draggingBtn.X = Math.Clamp(nx, 0f, Math.Max(0f, _state.ViewportSize.X - _draggingBtn.Size));
                    _draggingBtn.Y = Math.Clamp(ny, 0f, Math.Max(0f, _state.ViewportSize.Y - _draggingBtn.Size));
                    _draggingBtn.HasCustomPosition = true;
                    OnSelectionChanged?.Invoke(_draggingBtn.Id);
                    Invalidate();
                }
                else if (_draggingStick)
                {
                    var nx = gamePos.X - _dragOffsetGame.X;
                    var ny = gamePos.Y - _dragOffsetGame.Y;
                    if (SnapToGrid)
                    {
                        nx = MathF.Round(nx / 10f) * 10f;
                        ny = MathF.Round(ny / 10f) * 10f;
                    }
                    _state.StickCustomPosition = new Vector2(
                        Math.Clamp(nx, 0f, Math.Max(0f, _state.ViewportSize.X - _state.StickDiameter)),
                        Math.Clamp(ny, 0f, Math.Max(0f, _state.ViewportSize.Y - _state.StickDiameter)));
                    OnSelectionChanged?.Invoke("stick");
                    Invalidate();
                }
                return true;

            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                Parent?.RequestDisallowInterceptTouchEvent(false);
                if (_draggingBtn != null || _draggingStick)
                {
                    _draggingBtn = null;
                    _draggingStick = false;
                    OnLayoutCommitted?.Invoke();
                }
                return true;
        }
        return base.OnTouchEvent(e);
    }
}
