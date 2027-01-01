using System.Text.Json;
using System.Text.Json.Serialization;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Media;

namespace ShotSense.Core.Settings;

public sealed class AppSettings
{
    public string SaveFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "ShotSense");

    // Behavior & Output
    public bool AutoCopyToClipboard { get; set; } = true;
    public bool CopyAutoSaves { get; set; } = true;
    public bool ShowFloatingToolbar { get; set; } = true;
    public bool ShowFloatingQuickBubble { get; set; } = true;
    public double? QuickBubbleX { get; set; }
    public double? QuickBubbleY { get; set; }
    public string FileNamePrefix { get; set; } = "Shot";
    public string ColorPickerCopyFormat { get; set; } = "HEX"; // HEX | RGB | HSL | HSV
    public string LastCaptureMode { get; set; } = "Region"; // Region | Window | Fullscreen | ScrollRegion
    public string LibraryViewMode { get; set; } = "Grid";   // Grid | List
    public List<string> OpenedExternalFiles { get; set; } = [];
    public string DefaultImageFormat { get; set; } = "Png"; // Png | Tiff | Bmp (lossless) | Jpeg (lossy)
    public string GlobalQualityProfileId { get; set; } = QualityProfiles.DefaultGlobalId; // MaxFidelity | Balanced | Compact | Custom
    public string ImageQualityPreset { get; set; } = QualityProfiles.DefaultImageId;
    public int JpegQuality { get; set; } = 100;
    public bool PreserveDpiMetadata { get; set; } = false;
    public string CaptureSourcePreset { get; set; } = QualityProfiles.DefaultCaptureId;
    public string CaptureResolutionPreset { get; set; } = QualityProfiles.DefaultResolutionId;
    public string ScrollQualityPreset { get; set; } = QualityProfiles.DefaultScrollId;
    public string OcrQualityPreset { get; set; } = QualityProfiles.DefaultOcrId;
    public string ThumbnailQualityPreset { get; set; } = QualityProfiles.DefaultThumbnailId;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
    public bool ExcludeOwnUiFromCapture { get; set; } = true;
    public int CaptureDelaySeconds { get; set; } = 0;

    // In-app updates (GitHub Releases — installer only)
    public string UpdateRepo { get; set; } = "Mansoor9635/ShotSense";
    public bool CheckUpdatesOnStartup { get; set; } = true;

    // Appearance, Motion & Custom Colour Palette
    public string ThemeMode { get; set; } = "System"; // System | Light | Dark
    public string ColorPalettePreset { get; set; } = ColorPalettePresets.DefaultPresetId; // Built-in id or "Custom"
    public CustomColorPalette CustomPalette { get; set; } = ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId).Dark.Clone();
    public string GlassMode { get; set; } = "Auto";   // Auto | Glass | Solid
    public int GlassTransparencyPercent { get; set; } = 16; // 0 = completely opaque, 100 = completely transparent
    public string MotionMode { get; set; } = "Auto";  // Auto | Reduced

    // Recording (default MAX possible quality; MP4 H.264 & 8-bit GIF89a are honestly labelled lossy)
    public bool IncludeCursorInRecordings { get; set; } = true;
    public bool EnableGifDithering { get; set; } = false;
    public int RecordingCountdownSeconds { get; set; } = 3;
    public string Mp4QualityPreset { get; set; } = QualityProfiles.DefaultMp4Id;
    public string GifQualityPreset { get; set; } = QualityProfiles.DefaultGifId;
    public int Mp4Fps { get; set; } = 60;
    public int Mp4BitrateKbps { get; set; } = 50000;
    public int GifFps { get; set; } = 20;
    public int GifMaxWidth { get; set; } = 0; // 0 = native full resolution

    // Redaction, Annotation & OCR defaults
    public string DefaultBlurMode { get; set; } = "Blackout"; // Blackout (recommended) | Gaussian | Pixelate
    public int DefaultBlurRadius { get; set; } = 16;
    public string DefaultAnnotationColor { get; set; } = "#10B981";
    public string PreferredOcrLanguage { get; set; } = "";

    public List<string> RecentColors { get; set; } = ["#0F766E", "#14B8A6", "#F43F5E", "#22C55E", "#F59E0B", "#0F172A"];

    public Dictionary<string, string> Hotkeys { get; set; } = CreateDefaultHotkeys();

    /// <summary>
    /// Unique zero-clash Ctrl+Alt+Shift chords that avoid Windows Snipping Tool (Win+Shift+S),
    /// VS Code, Chrome/Edge/Firefox, Office, Discord, NVIDIA GeForce, and AMD Adrenalin shortcuts.
    /// </summary>
    public static Dictionary<string, string> CreateDefaultHotkeys() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Region"] = "Ctrl+Alt+Shift+S",
        ["Window"] = "Ctrl+Alt+Shift+W",
        ["Fullscreen"] = "Ctrl+Alt+Shift+F",
        ["Scroll"] = "Ctrl+Alt+Shift+L",
        ["Ocr"] = "Ctrl+Alt+Shift+O",
        ["RecordMp4"] = "Ctrl+Alt+Shift+R",
        ["RecordGif"] = "Ctrl+Alt+Shift+G",
        ["ColorPicker"] = "Ctrl+Alt+Shift+C",
        ["Ruler"] = "Ctrl+Alt+Shift+M",
        ["TogglePinClickThrough"] = "Ctrl+Alt+Shift+P",
        ["QuickMenu"] = "Ctrl+Alt+Shift+Q"
    };

    private static readonly Dictionary<string, string> LegacyDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Region"] = "Ctrl+Shift+S",
        ["Window"] = "Ctrl+Shift+W",
        ["Fullscreen"] = "Ctrl+Shift+F",
        ["Scroll"] = "Ctrl+Shift+L",
        ["Ocr"] = "Ctrl+Shift+O",
        ["RecordMp4"] = "Ctrl+Shift+R",
        ["RecordGif"] = "Ctrl+Shift+G",
        ["ColorPicker"] = "Ctrl+Shift+C",
        ["Ruler"] = "Ctrl+Shift+M",
        ["TogglePinClickThrough"] = "Ctrl+Alt+P"
    };

    private static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ShotSense",
        "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load(string? customPath = null)
    {
        string path = customPath ?? DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Hotkeys ??= CreateDefaultHotkeys();
                    var defaults = CreateDefaultHotkeys();
                    // Upgrade legacy colliding defaults cleanly while keeping user-customized chords untouched
                    foreach (var (k, v) in defaults)
                    {
                        if (!loaded.Hotkeys.TryGetValue(k, out var existing) ||
                            (LegacyDefaults.TryGetValue(k, out var legacy) && string.Equals(existing, legacy, StringComparison.OrdinalIgnoreCase)))
                        {
                            loaded.Hotkeys[k] = v;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(loaded.UpdateRepo))
                        loaded.UpdateRepo = "Mansoor9635/ShotSense";
                    loaded.NormalizeQualitySettings();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Settings", $"Failed loading settings from {path}; falling back to defaults ({ex.Message}).");
        }
        return new AppSettings();
    }

    /// <summary>
    /// Ensures legacy or manually edited settings stay consistent with the central QualityProfiles catalog.
    /// </summary>
    public void NormalizeQualitySettings()
    {
        if (string.IsNullOrWhiteSpace(ImageQualityPreset))
        {
            ImageQualityPreset = DefaultImageFormat.ToUpperInvariant() switch
            {
                "TIFF" => "TiffUncompressed",
                "BMP" => "BmpUncompressed",
                "JPEG" => JpegQuality >= 98 ? "Jpeg100" : JpegQuality >= 90 ? "Jpeg95" : JpegQuality >= 80 ? "Jpeg85" : "Jpeg75",
                _ => QualityProfiles.DefaultImageId
            };
        }
        var img = QualityProfiles.GetImage(ImageQualityPreset);
        ImageQualityPreset = img.Id;
        DefaultImageFormat = img.Format;
        JpegQuality = img.JpegQuality;

        CaptureSourcePreset = QualityProfiles.GetCapture(CaptureSourcePreset).Id;
        CaptureResolutionPreset = QualityProfiles.GetResolution(CaptureResolutionPreset).Id;

        var mp4 = QualityProfiles.GetMp4(Mp4QualityPreset);
        Mp4QualityPreset = mp4.Id;
        if (Mp4Fps is < 10 or > 60) Mp4Fps = mp4.Fps;
        if (Mp4BitrateKbps < 500) Mp4BitrateKbps = mp4.BitrateKbps;

        var gif = QualityProfiles.GetGif(GifQualityPreset);
        GifQualityPreset = gif.Id;
        if (GifFps is < 4 or > 30) GifFps = gif.Fps;
        if (GifMaxWidth < 0) GifMaxWidth = gif.MaxWidth;

        ScrollQualityPreset = QualityProfiles.GetScroll(ScrollQualityPreset).Id;
        OcrQualityPreset = QualityProfiles.GetOcr(OcrQualityPreset).Id;
        ThumbnailQualityPreset = QualityProfiles.GetThumbnail(ThumbnailQualityPreset).Id;
        DefaultBlurMode = QualityProfiles.GetRedaction(DefaultBlurMode).Mode;
        if (!string.Equals(GlobalQualityProfileId, QualityProfiles.CustomGlobalId, StringComparison.OrdinalIgnoreCase))
            GlobalQualityProfileId = QualityProfiles.GetGlobal(GlobalQualityProfileId).Id;
        GlassTransparencyPercent = Math.Clamp(GlassTransparencyPercent, 0, 100);

        CustomPalette ??= ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId).Dark.Clone();
        CustomPalette.NormalizeAll(ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId).Dark);
        if (!string.Equals(ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase))
            ColorPalettePreset = ColorPalettePresets.GetPreset(ColorPalettePreset).Id;
        DefaultAnnotationColor = ColorPalettePresets.NormalizeHex(DefaultAnnotationColor, "#10B981");
        ColorPickerCopyFormat = ColorPickerCopyFormat?.ToUpperInvariant() switch
        {
            "RGB" => "RGB",
            "HSL" => "HSL",
            "HSV" => "HSV",
            _ => "HEX"
        };
        LastCaptureMode = LastCaptureMode switch
        {
            "Window" or "Fullscreen" or "ScrollRegion" => LastCaptureMode,
            _ => "Region"
        };
        LibraryViewMode = string.Equals(LibraryViewMode, "List", StringComparison.OrdinalIgnoreCase) ? "List" : "Grid";
        FileNamePrefix = SanitizeFileNamePrefix(FileNamePrefix);
        OpenedExternalFiles ??= [];
        RecentColors ??= ["#0F766E", "#14B8A6", "#F43F5E", "#22C55E", "#F59E0B", "#0F172A"];
    }

    public static string SanitizeFileNamePrefix(string? raw)
    {
        string cleaned = (raw ?? string.Empty).Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            cleaned = cleaned.Replace(c.ToString(), string.Empty);
        cleaned = cleaned.Trim(' ', '.');
        return string.IsNullOrEmpty(cleaned) ? "Shot" : (cleaned.Length > 32 ? cleaned[..32] : cleaned);
    }

    public CustomColorPalette GetActiveColorPalette(bool isDark) =>
        ColorPalettePresets.GetEffectivePalette(ColorPalettePreset, isDark, CustomPalette);

    public void ApplyGlobalQualityProfile(string profileId)
    {
        var g = QualityProfiles.GetGlobal(profileId);
        GlobalQualityProfileId = g.Id;

        var img = QualityProfiles.GetImage(g.ImageId);
        ImageQualityPreset = img.Id;
        DefaultImageFormat = img.Format;
        JpegQuality = img.JpegQuality;

        CaptureResolutionPreset = g.ResolutionId;
        CaptureSourcePreset = g.CaptureId;

        var mp4 = QualityProfiles.GetMp4(g.Mp4Id);
        Mp4QualityPreset = mp4.Id;
        Mp4Fps = mp4.Fps;
        Mp4BitrateKbps = mp4.BitrateKbps;

        var gif = QualityProfiles.GetGif(g.GifId);
        GifQualityPreset = gif.Id;
        GifFps = gif.Fps;
        GifMaxWidth = gif.MaxWidth;

        ScrollQualityPreset = g.ScrollId;
        OcrQualityPreset = g.OcrId;
        DefaultBlurMode = QualityProfiles.GetRedaction(g.RedactionId).Mode;
        ThumbnailQualityPreset = g.ThumbnailId;
    }

    public void SetAllQualityToMax() => ApplyGlobalQualityProfile(QualityProfiles.DefaultGlobalId);

    [JsonIgnore] public ImageQualityProfile ActiveImageProfile => QualityProfiles.GetImage(ImageQualityPreset);
    [JsonIgnore] public CaptureQualityProfile ActiveCaptureProfile => QualityProfiles.GetCapture(CaptureSourcePreset);
    [JsonIgnore] public CaptureResolutionProfile ActiveResolutionProfile => QualityProfiles.GetResolution(CaptureResolutionPreset);
    [JsonIgnore] public Mp4QualityProfile ActiveMp4Profile => QualityProfiles.GetMp4(Mp4QualityPreset);
    [JsonIgnore] public GifQualityProfile ActiveGifProfile => QualityProfiles.GetGif(GifQualityPreset);
    [JsonIgnore] public ScrollQualityProfile ActiveScrollProfile => QualityProfiles.GetScroll(ScrollQualityPreset);
    [JsonIgnore] public OcrQualityProfile ActiveOcrProfile => QualityProfiles.GetOcr(OcrQualityPreset);
    [JsonIgnore] public RedactionQualityProfile ActiveRedactionProfile => QualityProfiles.GetRedaction(DefaultBlurMode);
    [JsonIgnore] public ThumbnailQualityProfile ActiveThumbnailProfile => QualityProfiles.GetThumbnail(ThumbnailQualityPreset);

    [JsonIgnore] public string? CustomSavePath { get; set; }

    public void Save(string? customPath = null)
    {
        string path = customPath ?? CustomSavePath ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmpPath = path + ".tmp";
        try
        {
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    public string GetHotkey(string action) =>
        Hotkeys.TryGetValue(action, out var v) ? v : string.Empty;

    [JsonIgnore] public string DefaultImageExtension => ActiveImageProfile.Extension;

    public string NextOutputPath(string prefix, string extension)
    {
        Directory.CreateDirectory(SaveFolder);
        string effectivePrefix = string.Equals(prefix, "Shot", StringComparison.OrdinalIgnoreCase)
            ? SanitizeFileNamePrefix(FileNamePrefix)
            : SanitizeFileNamePrefix(prefix);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        string candidate = Path.Combine(SaveFolder, $"{effectivePrefix}_{stamp}.{extension.TrimStart('.')}");
        int suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(SaveFolder, $"{effectivePrefix}_{stamp}_{suffix++}.{extension.TrimStart('.')}");
        }
        return candidate;
    }

    public string FormatSampleFileName(string? extension = null) =>
        $"{SanitizeFileNamePrefix(FileNamePrefix)}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.{(extension ?? DefaultImageExtension).TrimStart('.')}";

    public void RememberColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        hex = hex.ToUpperInvariant();
        RecentColors.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
        RecentColors.Insert(0, hex);
        if (RecentColors.Count > 12)
            RecentColors.RemoveRange(12, RecentColors.Count - 12);
    }

    public bool RemoveRecentColor(string hex) =>
        RecentColors.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase)) > 0;

    public void ClearRecentColors() => RecentColors.Clear();

    public void RememberExternalFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string full = Path.GetFullPath(filePath);
        OpenedExternalFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        OpenedExternalFiles.Insert(0, full);
        if (OpenedExternalFiles.Count > 40)
            OpenedExternalFiles.RemoveRange(40, OpenedExternalFiles.Count - 40);
    }
}
