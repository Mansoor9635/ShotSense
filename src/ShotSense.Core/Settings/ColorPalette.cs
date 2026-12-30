using System.Globalization;

namespace ShotSense.Core.Settings;

/// <summary>
/// Complete user-customizable colour token palette controlling every surface, border,
/// text level, accent, and semantic status colour across all ShotSense windows.
/// </summary>
public sealed class CustomColorPalette
{
    public string Accent { get; set; } = "#10B981";
    public string Window { get; set; } = "#101215";
    public string Canvas { get; set; } = "#0B0D10";
    public string Surface { get; set; } = "#171A1F";
    public string InputBg { get; set; } = "#12151A";
    public string Border { get; set; } = "#262B34";
    public string TextPrimary { get; set; } = "#F4F6F8";
    public string TextSecondary { get; set; } = "#B2BCC9";
    public string TextMuted { get; set; } = "#808C9C";
    public string Success { get; set; } = "#22C55E";
    public string Warning { get; set; } = "#F59E0B";
    public string Danger { get; set; } = "#EF4444";

    public CustomColorPalette Clone() => new()
    {
        Accent = Accent,
        Window = Window,
        Canvas = Canvas,
        Surface = Surface,
        InputBg = InputBg,
        Border = Border,
        TextPrimary = TextPrimary,
        TextSecondary = TextSecondary,
        TextMuted = TextMuted,
        Success = Success,
        Warning = Warning,
        Danger = Danger
    };

    public string GetValue(string role) => role switch
    {
        "Accent" => Accent,
        "Window" => Window,
        "Canvas" => Canvas,
        "Surface" => Surface,
        "InputBg" => InputBg,
        "Border" => Border,
        "TextPrimary" => TextPrimary,
        "TextSecondary" => TextSecondary,
        "TextMuted" => TextMuted,
        "Success" => Success,
        "Warning" => Warning,
        "Danger" => Danger,
        _ => Accent
    };

    public void SetValue(string role, string hex)
    {
        string normalized = ColorPalettePresets.NormalizeHex(hex, GetValue(role));
        switch (role)
        {
            case "Accent": Accent = normalized; break;
            case "Window": Window = normalized; break;
            case "Canvas": Canvas = normalized; break;
            case "Surface": Surface = normalized; break;
            case "InputBg": InputBg = normalized; break;
            case "Border": Border = normalized; break;
            case "TextPrimary": TextPrimary = normalized; break;
            case "TextSecondary": TextSecondary = normalized; break;
            case "TextMuted": TextMuted = normalized; break;
            case "Success": Success = normalized; break;
            case "Warning": Warning = normalized; break;
            case "Danger": Danger = normalized; break;
        }
    }

    public void NormalizeAll(CustomColorPalette fallback)
    {
        Accent = ColorPalettePresets.NormalizeHex(Accent, fallback.Accent);
        Window = ColorPalettePresets.NormalizeHex(Window, fallback.Window);
        Canvas = ColorPalettePresets.NormalizeHex(Canvas, fallback.Canvas);
        Surface = ColorPalettePresets.NormalizeHex(Surface, fallback.Surface);
        InputBg = ColorPalettePresets.NormalizeHex(InputBg, fallback.InputBg);
        Border = ColorPalettePresets.NormalizeHex(Border, fallback.Border);
        TextPrimary = ColorPalettePresets.NormalizeHex(TextPrimary, fallback.TextPrimary);
        TextSecondary = ColorPalettePresets.NormalizeHex(TextSecondary, fallback.TextSecondary);
        TextMuted = ColorPalettePresets.NormalizeHex(TextMuted, fallback.TextMuted);
        Success = ColorPalettePresets.NormalizeHex(Success, fallback.Success);
        Warning = ColorPalettePresets.NormalizeHex(Warning, fallback.Warning);
        Danger = ColorPalettePresets.NormalizeHex(Danger, fallback.Danger);
    }
}

public sealed record ColorPalettePreset(
    string Id,
    string DisplayName,
    CustomColorPalette Dark,
    CustomColorPalette Light);

public static class ColorPalettePresets
{
    public const string DefaultPresetId = "MidnightTeal";
    public const string CustomPresetId = "Custom";

    public static readonly (string Role, string Label)[] EditableRoles =
    [
        ("Accent", "Accent"),
        ("Window", "Window background"),
        ("Canvas", "Canvas backdrop"),
        ("Surface", "Cards & surfaces"),
        ("InputBg", "Inputs & controls"),
        ("Border", "Borders & dividers"),
        ("TextPrimary", "Primary text"),
        ("TextSecondary", "Secondary text"),
        ("TextMuted", "Muted text"),
        ("Success", "Success status"),
        ("Warning", "Warning status"),
        ("Danger", "Danger / Record")
    ];

    public static readonly IReadOnlyList<ColorPalettePreset> BuiltIn =
    [
        new("MidnightTeal", "ShotSense Green (Default)",
            Dark: new()
            {
                Accent = "#10B981", Window = "#101215", Canvas = "#0B0D10", Surface = "#171A1F",
                InputBg = "#12151A", Border = "#262B34", TextPrimary = "#F4F6F8", TextSecondary = "#B2BCC9",
                TextMuted = "#808C9C", Success = "#22C55E", Warning = "#F59E0B", Danger = "#EF4444"
            },
            Light: new()
            {
                Accent = "#05805D", Window = "#F7F8FA", Canvas = "#ECEFF3", Surface = "#FFFFFF",
                InputBg = "#F2F4F7", Border = "#D9DFE7", TextPrimary = "#111827", TextSecondary = "#445063",
                TextMuted = "#5E6B7E", Success = "#15803D", Warning = "#B45309", Danger = "#C81E1E"
            }),

        new("ObsidianViolet", "Obsidian Violet",
            Dark: new()
            {
                Accent = "#A78BFA", Window = "#111018", Canvas = "#0B0A10", Surface = "#191724",
                InputBg = "#13111C", Border = "#2C283E", TextPrimary = "#F5F3FF", TextSecondary = "#A6A0C0",
                TextMuted = "#716B8A", Success = "#34D399", Warning = "#FBBF24", Danger = "#FB7185"
            },
            Light: new()
            {
                Accent = "#6D28D9", Window = "#FAF9FD", Canvas = "#F0ECF9", Surface = "#FFFFFF",
                InputBg = "#F5F3FF", Border = "#DCD6EE", TextPrimary = "#1E1B2E", TextSecondary = "#5B5472",
                TextMuted = "#797290", Success = "#047857", Warning = "#B45309", Danger = "#BE123C"
            }),

        new("AmberStudio", "Warm Amber",
            Dark: new()
            {
                Accent = "#F59E0B", Window = "#161311", Canvas = "#0F0D0B", Surface = "#201C18",
                InputBg = "#181411", Border = "#352E28", TextPrimary = "#FAF6F0", TextSecondary = "#B8ABA0",
                TextMuted = "#84766B", Success = "#4ADE80", Warning = "#FBBF24", Danger = "#F87171"
            },
            Light: new()
            {
                Accent = "#B45309", Window = "#FDFBF7", Canvas = "#F4EFE6", Surface = "#FFFFFF",
                InputBg = "#F7F3EC", Border = "#E2D9CB", TextPrimary = "#1F1914", TextSecondary = "#635547",
                TextMuted = "#827364", Success = "#15803D", Warning = "#B45309", Danger = "#B91C1C"
            }),

        new("ForestEmerald", "Forest Emerald",
            Dark: new()
            {
                Accent = "#10B981", Window = "#0E1513", Canvas = "#090F0D", Surface = "#15201C",
                InputBg = "#101916", Border = "#24352F", TextPrimary = "#ECFDF5", TextSecondary = "#94B3A7",
                TextMuted = "#648276", Success = "#34D399", Warning = "#F59E0B", Danger = "#F43F5E"
            },
            Light: new()
            {
                Accent = "#047857", Window = "#F7FCF9", Canvas = "#EAF4EE", Surface = "#FFFFFF",
                InputBg = "#F0F8F3", Border = "#CDE0D5", TextPrimary = "#0D241C", TextSecondary = "#456358",
                TextMuted = "#678278", Success = "#15803D", Warning = "#B45309", Danger = "#BE123C"
            }),

        new("RoseQuartz", "Rose Graphite",
            Dark: new()
            {
                Accent = "#F43F5E", Window = "#151114", Canvas = "#0E0B0D", Surface = "#1E181C",
                InputBg = "#171215", Border = "#342930", TextPrimary = "#FFF1F2", TextSecondary = "#B89EA8",
                TextMuted = "#856E77", Success = "#22C55E", Warning = "#F59E0B", Danger = "#FB7185"
            },
            Light: new()
            {
                Accent = "#BE123C", Window = "#FFF9FA", Canvas = "#F8ECEF", Surface = "#FFFFFF",
                InputBg = "#FDF2F4", Border = "#E7CFD5", TextPrimary = "#261016", TextSecondary = "#6B4550",
                TextMuted = "#8A6670", Success = "#15803D", Warning = "#B45309", Danger = "#BE123C"
            }),

        new("NordicCobalt", "Nordic Cobalt",
            Dark: new()
            {
                Accent = "#4CA3FF", Window = "#181B22", Canvas = "#111318", Surface = "#1E222B",
                InputBg = "#15181F", Border = "#2E3440", TextPrimary = "#F3F4F6", TextSecondary = "#A1A9B8",
                TextMuted = "#767F90", Success = "#30A46C", Warning = "#E59D1C", Danger = "#E5484D"
            },
            Light: new()
            {
                Accent = "#0067C0", Window = "#FFFFFF", Canvas = "#F3F5F8", Surface = "#FFFFFF",
                InputBg = "#F5F7FA", Border = "#D8DEE8", TextPrimary = "#111827", TextSecondary = "#525B6B",
                TextMuted = "#717A8C", Success = "#1E7F49", Warning = "#B26B00", Danger = "#D13438"
            }),

        new("MonoMinimal", "Monochrome",
            Dark: new()
            {
                Accent = "#E2E8F0", Window = "#0F0F10", Canvas = "#09090A", Surface = "#18181B",
                InputBg = "#121214", Border = "#2E2E33", TextPrimary = "#FAFAFA", TextSecondary = "#A1A1AA",
                TextMuted = "#71717A", Success = "#22C55E", Warning = "#F59E0B", Danger = "#EF4444"
            },
            Light: new()
            {
                Accent = "#18181B", Window = "#FFFFFF", Canvas = "#F4F4F5", Surface = "#FFFFFF",
                InputBg = "#F4F4F5", Border = "#D4D4D8", TextPrimary = "#09090B", TextSecondary = "#52525B",
                TextMuted = "#71717A", Success = "#15803D", Warning = "#B45309", Danger = "#DC2626"
            })
    ];

    public static ColorPalettePreset GetPreset(string? id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? BuiltIn[0];

    public static CustomColorPalette GetEffectivePalette(string? presetId, bool isDark, CustomColorPalette? custom)
    {
        var fallback = GetPreset(DefaultPresetId);
        var baseFallback = isDark ? fallback.Dark : fallback.Light;
        if (string.Equals(presetId, CustomPresetId, StringComparison.OrdinalIgnoreCase) && custom is not null)
        {
            var copy = custom.Clone();
            copy.NormalizeAll(baseFallback);
            return copy;
        }
        var preset = GetPreset(presetId);
        return (isDark ? preset.Dark : preset.Light).Clone();
    }

    public static bool TryParseRgb(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s[2..]; // strip alpha if passed
        if (s.Length == 3)
            s = string.Concat(s[0], s[0], s[1], s[1], s[2], s[2]);
        if (s.Length != 6) return false;
        return byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static string NormalizeHex(string? hex, string fallback = "#14B8A6") =>
        TryParseRgb(hex, out byte r, out byte g, out byte b)
            ? $"#{r:X2}{g:X2}{b:X2}"
            : fallback;

    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Lin(byte c)
        {
            double s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    public static double ContrastRatio(string hexA, string hexB)
    {
        if (!TryParseRgb(hexA, out byte r1, out byte g1, out byte b1)) return 1.0;
        if (!TryParseRgb(hexB, out byte r2, out byte g2, out byte b2)) return 1.0;
        double l1 = RelativeLuminance(r1, g1, b1);
        double l2 = RelativeLuminance(r2, g2, b2);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    public static string PickReadableTextOn(string backgroundHex)
    {
        double whiteRatio = ContrastRatio("#FFFFFF", backgroundHex);
        double darkRatio = ContrastRatio("#0F172A", backgroundHex);
        return whiteRatio >= darkRatio ? "#FFFFFF" : "#0F172A";
    }

    public static string BlendHex(string hex, string targetHex, double amount)
    {
        amount = Math.Clamp(amount, 0.0, 1.0);
        if (!TryParseRgb(hex, out byte r1, out byte g1, out byte b1)) return hex;
        if (!TryParseRgb(targetHex, out byte r2, out byte g2, out byte b2)) return hex;
        byte r = (byte)Math.Clamp(Math.Round(r1 + (r2 - r1) * amount), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(g1 + (g2 - g1) * amount), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(b1 + (b2 - b1) * amount), 0, 255);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    public static bool IsDarkColor(string hex)
    {
        if (!TryParseRgb(hex, out byte r, out byte g, out byte b)) return true;
        return RelativeLuminance(r, g, b) < 0.35;
    }

    /// <summary>
    /// Suggests the closest foreground hex color (blended toward white or near-black)
    /// that achieves at least <paramref name="targetRatio"/> WCAG 2.1 contrast against <paramref name="backgroundHex"/>.
    /// </summary>
    public static string? SuggestAccessibleForeground(string foregroundHex, string backgroundHex, double targetRatio = 4.5)
    {
        if (!TryParseRgb(foregroundHex, out _, out _, out _) || !TryParseRgb(backgroundHex, out _, out _, out _))
            return null;
        if (ContrastRatio(foregroundHex, backgroundHex) >= targetRatio)
            return NormalizeHex(foregroundHex);

        bool bgIsDark = IsDarkColor(backgroundHex);
        string target = bgIsDark ? "#FFFFFF" : "#000000";
        for (int step = 1; step <= 40; step++)
        {
            string candidate = BlendHex(foregroundHex, target, step / 40.0);
            if (ContrastRatio(candidate, backgroundHex) >= targetRatio)
                return candidate;
        }
        return target;
    }
}
