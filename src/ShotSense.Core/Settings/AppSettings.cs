using System.Text.Json;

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
    public string DefaultImageFormat { get; set; } = "Png"; // Png (lossless) | Jpeg (lossy q=100)
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
    public bool ExcludeOwnUiFromCapture { get; set; } = true;
    public int CaptureDelaySeconds { get; set; } = 0;

    // Appearance & Motion
    public string ThemeMode { get; set; } = "System"; // System | Light | Dark
    public string GlassMode { get; set; } = "Auto";   // Auto | Glass | Solid
    public string MotionMode { get; set; } = "Auto";  // Auto | Reduced

    // Recording (lossy MP4 H.264 & lossy GIF 8-bit palette)
    public bool IncludeCursorInRecordings { get; set; } = true;
    public bool EnableGifDithering { get; set; } = false;
    public int RecordingCountdownSeconds { get; set; } = 3;
    public int Mp4Fps { get; set; } = 30;
    public int Mp4BitrateKbps { get; set; } = 6500;
    public int GifFps { get; set; } = 12;
    public int GifMaxWidth { get; set; } = 1080;

    // Redaction, Annotation & OCR defaults
    public string DefaultBlurMode { get; set; } = "Blackout"; // Blackout (recommended) | Gaussian | Pixelate
    public int DefaultBlurRadius { get; set; } = 16;
    public string DefaultAnnotationColor { get; set; } = "#4CA3FF";
    public string PreferredOcrLanguage { get; set; } = "";

    public List<string> RecentColors { get; set; } = ["#0067C0", "#4CA3FF", "#E5484D", "#2BA84A", "#C88200", "#111827"];

    public Dictionary<string, string> Hotkeys { get; set; } = CreateDefaultHotkeys();

    public static Dictionary<string, string> CreateDefaultHotkeys() => new(StringComparer.OrdinalIgnoreCase)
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
                    foreach (var (k, v) in CreateDefaultHotkeys())
                        loaded.Hotkeys.TryAdd(k, v);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to clean defaults if settings JSON is corrupt
        }
        return new AppSettings();
    }

    public void Save(string? customPath = null)
    {
        string path = customPath ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public string GetHotkey(string action) =>
        Hotkeys.TryGetValue(action, out var v) ? v : string.Empty;

    public string DefaultImageExtension =>
        string.Equals(DefaultImageFormat, "Jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";

    public string NextOutputPath(string prefix, string extension)
    {
        Directory.CreateDirectory(SaveFolder);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        string candidate = Path.Combine(SaveFolder, $"{prefix}_{stamp}.{extension.TrimStart('.')}");
        int suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(SaveFolder, $"{prefix}_{stamp}_{suffix++}.{extension.TrimStart('.')}");
        }
        return candidate;
    }

    public void RememberColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        hex = hex.ToUpperInvariant();
        RecentColors.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
        RecentColors.Insert(0, hex);
        if (RecentColors.Count > 12)
            RecentColors.RemoveRange(12, RecentColors.Count - 12);
    }
}
