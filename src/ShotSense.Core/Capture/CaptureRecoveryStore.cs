using System.Text.Json;

namespace ShotSense.Core.Capture;

/// <summary>
/// Tiny local recovery ring buffer storing metadata + raw lossless pixel backup of the last capture
/// so an accidental close or crash can never lose a user's capture.
/// </summary>
public static class CaptureRecoveryStore
{
    public sealed record RecoveryMetadata(int Width, int Height, DateTime CapturedAtUtc, string Label);

    private static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShotSense",
        "Recovery");

    private static (string PixelsPath, string MetaPath) GetPaths(string? customFolder)
    {
        string folder = customFolder ?? DefaultFolder;
        return (Path.Combine(folder, "last_capture.bgra"), Path.Combine(folder, "last_capture.json"));
    }

    public static bool HasRecoverableCapture => HasRecoverableCaptureIn(null);

    public static bool HasRecoverableCaptureIn(string? customFolder)
    {
        var (px, meta) = GetPaths(customFolder);
        return File.Exists(px) && File.Exists(meta);
    }

    public static void SaveAsync(CaptureFrame frame, string label, string? customFolder = null)
    {
        var copy = frame.Clone();
        _ = Task.Run(() => SaveSync(copy, label, customFolder));
    }

    public static void SaveSync(CaptureFrame frame, string label, string? customFolder = null)
    {
        try
        {
            var (pxPath, metaPath) = GetPaths(customFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(pxPath)!);
            string tmpPx = pxPath + ".tmp";
            File.WriteAllBytes(tmpPx, frame.Pixels);
            File.Move(tmpPx, pxPath, overwrite: true);

            var meta = new RecoveryMetadata(frame.Width, frame.Height, DateTime.UtcNow, label);
            string tmpMeta = metaPath + ".tmp";
            File.WriteAllText(tmpMeta, JsonSerializer.Serialize(meta));
            File.Move(tmpMeta, metaPath, overwrite: true);
        }
        catch
        {
            // Recovery write failure must never interrupt capture flow
        }
    }

    public static (CaptureFrame Frame, RecoveryMetadata Meta)? TryLoadLast(string? customFolder = null)
    {
        try
        {
            var (pxPath, metaPath) = GetPaths(customFolder);
            if (!File.Exists(pxPath) || !File.Exists(metaPath)) return null;
            var meta = JsonSerializer.Deserialize<RecoveryMetadata>(File.ReadAllText(metaPath));
            if (meta is null || meta.Width <= 0 || meta.Height <= 0) return null;
            byte[] pixels = File.ReadAllBytes(pxPath);
            int expected = checked(meta.Width * meta.Height * 4);
            if (pixels.Length < expected) return null;
            return (new CaptureFrame(meta.Width, meta.Height, pixels), meta);
        }
        catch
        {
            return null;
        }
    }

    public static void Clear(string? customFolder = null)
    {
        try
        {
            var (pxPath, metaPath) = GetPaths(customFolder);
            if (File.Exists(pxPath)) File.Delete(pxPath);
            if (File.Exists(metaPath)) File.Delete(metaPath);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
