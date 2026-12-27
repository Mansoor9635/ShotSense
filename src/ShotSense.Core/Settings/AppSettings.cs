using System.Text.Json;

namespace ShotSense.Core.Settings;

public sealed class AppSettings
{
    public string SaveFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "ShotSense");

    public bool AutoCopyToClipboard { get; set; } = true;
    public bool ShowFloatingToolbar { get; set; } = true;
    public bool IncludeCursorInRecordings { get; set; } = true;
    public bool EnableGifDithering { get; set; } = false;
    public int Mp4Fps { get; set; } = 30;
    public int GifFps { get; set; } = 12;
    public int GifMaxWidth { get; set; } = 1080;
    public int CaptureDelaySeconds { get; set; } = 0;
    public string DefaultBlurMode { get; set; } = "Gaussian"; // Gaussian | Pixelate | Solid
    public int DefaultBlurRadius { get; set; } = 14;
    public string DefaultAnnotationColor { get; set; } = "#38BDF8";
    public string PreferredOcrLanguage { get; set; } = "";
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public List<string> RecentColors { get; set; } = ["#38BDF8", "#F43F5E", "#10B981", "#F59E0B", "#A855F7", "#FFFFFF"];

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
                    return loaded;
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
