using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Live theme switcher supporting System, Light, Dark, automatic High-Contrast override,
/// built-in flagship colour palettes, AND 100% custom user-defined colour palettes.
/// Rebuilds the active theme dictionary atomically so every window updates instantly without restart.
/// </summary>
public static class ThemeService
{
    private static readonly Uri HighContrastUri = new("Theme/Theme.HighContrast.xaml", UriKind.Relative);

    public static bool IsDarkActive { get; private set; } = true;
    public static CustomColorPalette ActivePalette { get; private set; } =
        ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId).Dark.Clone();
    public static event Action? ThemeChanged;

    public static bool SystemPrefersDark
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int val)
                    return val == 0;
            }
            catch { }
            return true;
        }
    }

    public static void Apply(AppSettings settings)
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;

        ResourceDictionary loaded;
        if (SystemParameters.HighContrast)
        {
            IsDarkActive = true;
            loaded = new ResourceDictionary { Source = HighContrastUri };
            ActivePalette = ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId).Dark.Clone();
        }
        else
        {
            if (string.Equals(settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase))
                IsDarkActive = false;
            else if (string.Equals(settings.ThemeMode, "Dark", StringComparison.OrdinalIgnoreCase))
                IsDarkActive = true;
            else
                IsDarkActive = SystemPrefersDark;

            var palette = settings.GetActiveColorPalette(IsDarkActive);
            bool isCustom = string.Equals(settings.ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase);
            // If user picked a custom dark or light window background, sync IsDarkActive accurately for DWM chrome!
            if (isCustom)
                IsDarkActive = ColorPalettePresets.IsDarkColor(palette.Window);

            ActivePalette = palette;
            loaded = BuildThemeDictionary(palette, IsDarkActive, isCustom, settings.GlassTransparencyPercent);
        }

        var dicts = app.Resources.MergedDictionaries;
        int existingIndex = -1;
        for (int i = 0; i < dicts.Count; i++)
        {
            var dict = dicts[i];
            string? src = dict.Source?.OriginalString;
            if ((src is not null && src.Contains("Theme.", StringComparison.OrdinalIgnoreCase)) ||
                dict.Contains("__ShotSenseDynamicTheme"))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
            dicts[existingIndex] = loaded;
        else
            dicts.Insert(Math.Min(1, dicts.Count), loaded);

        MotionPolicy.SyncFromSettings(settings);
        ThemeChanged?.Invoke();
    }

    private static ResourceDictionary BuildThemeDictionary(CustomColorPalette p, bool isDark, bool isCustom, int glassTransparencyPercent)
    {
        var d = new ResourceDictionary();
        d["__ShotSenseDynamicTheme"] = true;

        double transparency = Math.Clamp(glassTransparencyPercent, 0, 100) / 100.0;
        double opacityFactor = 1.0 - transparency;
        byte glassAlpha = (byte)Math.Round(255.0 * opacityFactor);

        var surfaceHover = ColorPalettePresets.BlendHex(p.Surface, isDark ? "#FFFFFF" : "#0F172A", isDark ? 0.08 : 0.05);
        var surfacePressed = ColorPalettePresets.BlendHex(p.Surface, isDark ? "#FFFFFF" : "#0F172A", isDark ? 0.14 : 0.10);
        var surfaceSubtle = ColorPalettePresets.BlendHex(p.Window, p.Surface, 0.55);
        var surfaceSelected = ColorPalettePresets.BlendHex(p.Surface, p.Accent, isDark ? 0.14 : 0.10);
        var elevated = ColorPalettePresets.BlendHex(p.Surface, isDark ? "#FFFFFF" : "#0F172A", isDark ? 0.04 : 0.0);
        var borderStrong = ColorPalettePresets.BlendHex(p.Border, isDark ? "#FFFFFF" : "#0F172A", isDark ? 0.18 : 0.18);
        var accentHover = ColorPalettePresets.BlendHex(p.Accent, isDark ? "#FFFFFF" : "#000000", 0.14);
        var accentPressed = ColorPalettePresets.BlendHex(p.Accent, "#000000", isDark ? 0.18 : 0.22);
        var textOnAccent = ColorPalettePresets.PickReadableTextOn(p.Accent);
        var recHex = isDark ? "#EF4444" : "#C81E1E";
        var recHoverHex = ColorPalettePresets.BlendHex(recHex, isDark ? "#FFFFFF" : "#000000", 0.12);

        var canvas = Parse(p.Canvas);
        var window = Parse(p.Window);
        // Slider directly drives liquid glass opacity: 0% = 255 (opaque), 100% = 0 (completely transparent).
        var windowMica = WithAlpha(window, glassAlpha);
        var surface = Parse(p.Surface);
        var hover = Parse(surfaceHover);
        var pressed = Parse(surfacePressed);
        var elev = Parse(elevated);
        var inputBg = Parse(p.InputBg);
        var border = Parse(p.Border);
        var bSubtle = isDark ? System.Windows.Media.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0x1A, 0x0F, 0x17, 0x2A);
        var bStrong = Parse(borderStrong);
        var glassTint = WithAlpha(Parse(ColorPalettePresets.BlendHex(p.Surface, p.Window, 0.35)), glassAlpha);
        var glassSolid = WithAlpha(elev, glassAlpha);
        var glassEdgeTop = isDark ? System.Windows.Media.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF);
        var glassEdgeBottom = isDark ? System.Windows.Media.Color.FromArgb(0x66, 0x00, 0x00, 0x00) : System.Windows.Media.Color.FromArgb(0x24, 0x0F, 0x17, 0x2A);
        var sheenTop = System.Windows.Media.Color.FromArgb((byte)Math.Round((isDark ? 0x26 : 0x4E) * opacityFactor), 0xFF, 0xFF, 0xFF);
        var sheenMid = System.Windows.Media.Color.FromArgb((byte)Math.Round((isDark ? 0x08 : 0x14) * opacityFactor), 0xFF, 0xFF, 0xFF);
        var scrim = isDark ? System.Windows.Media.Color.FromArgb(0x59, 0x00, 0x00, 0x00) : System.Windows.Media.Color.FromArgb(0x38, 0x0F, 0x17, 0x2A);
        var shadow = isDark ? Colors.Black : System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x2A);

        var textPri = Parse(p.TextPrimary);
        var textSec = Parse(p.TextSecondary);
        var textMut = Parse(p.TextMuted);
        var textOnAcc = Parse(textOnAccent);

        var accent = Parse(p.Accent);
        var accHov = Parse(accentHover);
        var accPrs = Parse(accentPressed);
        var accTint = WithAlpha(accent, isDark ? (byte)0x29 : (byte)0x1F);

        var danger = Parse(p.Danger);
        var dangerTint = WithAlpha(danger, isDark ? (byte)0x29 : (byte)0x1C);
        var success = Parse(p.Success);
        var successTint = WithAlpha(success, isDark ? (byte)0x29 : (byte)0x1C);
        var warning = Parse(p.Warning);
        var warningTint = WithAlpha(warning, isDark ? (byte)0x29 : (byte)0x1C);
        var popupBg = WithAlpha(surface, glassAlpha);

        void Set(string key, System.Windows.Media.Color c)
        {
            d[$"Color.{key}"] = c;
            var b = new SolidColorBrush(c);
            b.Freeze();
            d[$"Brush.{key}"] = b;
        }

        Set("Canvas", canvas);
        Set("Window", window);
        Set("WindowMica", windowMica);
        Set("Surface", surface);
        Set("SurfaceSubtle", Parse(surfaceSubtle));
        Set("SurfaceHover", hover);
        Set("SurfacePressed", pressed);
        Set("SurfaceSelected", Parse(surfaceSelected));
        Set("Elevated", elev);
        Set("GlassTint", glassTint);
        Set("GlassTintSolid", glassSolid);
        Set("GlassEdgeTop", glassEdgeTop);
        Set("GlassEdgeBottom", glassEdgeBottom);
        Set("Scrim", scrim);
        Set("Border", border);
        Set("BorderSubtle", bSubtle);
        Set("BorderStrong", bStrong);
        var textTertiary = Parse(ColorPalettePresets.BlendHex(p.TextMuted, p.Window, 0.20));
        var textDisabled = Parse(ColorPalettePresets.BlendHex(p.TextMuted, p.Window, 0.42));

        Set("TextPrimary", textPri);
        Set("TextSecondary", textSec);
        Set("TextMuted", textMut);
        Set("TextTertiary", textTertiary);
        Set("TextDisabled", textDisabled);
        Set("TextOnAccent", textOnAcc);
        Set("Focus", accent);
        Set("Selection", accTint);
        Set("ToolbarBg", glassTint);
        Set("Accent", accent);
        Set("AccentHover", accHov);
        Set("AccentPressed", accPrs);
        Set("AccentTint", accTint);
        var recCol = Parse(recHex);
        Set("Recording", recCol);
        Set("RecordingHover", Parse(recHoverHex));
        Set("RecordingTint", WithAlpha(recCol, isDark ? (byte)0x24 : (byte)0x18));
        Set("TextOnRecording", Colors.White);
        Set("Danger", danger);
        Set("DangerTint", dangerTint);
        Set("Success", success);
        Set("SuccessTint", successTint);
        Set("Warning", warning);
        Set("WarningTint", warningTint);

        d["Color.GlassSheenTop"] = sheenTop;
        d["Color.GlassSheenMid"] = sheenMid;
        d["Color.Shadow"] = shadow;

        var glassEdge = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(isDark ? System.Windows.Media.Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF), 0),
                new(isDark ? System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : System.Windows.Media.Color.FromArgb(0x22, 0x0F, 0x17, 0x2A), isDark ? 0.45 : 0.55),
                new(isDark ? System.Windows.Media.Color.FromArgb(0x4A, 0x00, 0x00, 0x00) : System.Windows.Media.Color.FromArgb(0x30, 0x0F, 0x17, 0x2A), 1)
            },
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1));
        glassEdge.Freeze();
        d["Brush.GlassEdge"] = glassEdge;

        var glassSheen = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(sheenTop, 0),
                new(sheenMid, 0.45),
                new(System.Windows.Media.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1)
            },
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1));
        glassSheen.Freeze();
        d["Brush.GlassSheen"] = glassSheen;
        d["Double.GlassOpacity"] = opacityFactor;

        var inputBrush = new SolidColorBrush(inputBg);
        inputBrush.Freeze();
        d["Brush.InputBg"] = inputBrush;

        var popupBrush = new SolidColorBrush(popupBg);
        popupBrush.Freeze();
        d["Brush.PopupBg"] = popupBrush;

        return d;
    }

    private static System.Windows.Media.Color Parse(string hex)
    {
        if (ColorPalettePresets.TryParseRgb(hex, out byte r, out byte g, out byte b))
            return System.Windows.Media.Color.FromRgb(r, g, b);
        return Colors.Teal;
    }

    private static System.Windows.Media.Color WithAlpha(System.Windows.Media.Color c, byte alpha) =>
        System.Windows.Media.Color.FromArgb(alpha, c.R, c.G, c.B);
}
