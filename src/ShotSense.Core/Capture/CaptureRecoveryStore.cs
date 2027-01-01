using System.Text.Json;
using ShotSense.Core.Diagnostics;

namespace ShotSense.Core.Capture;

/// <summary>
/// Tiny local recovery ring buffer storing metadata + raw lossless pixel backup of the last capture
/// so an accidental close or crash can never lose a user's capture.
/// Thread-safe: serializes concurrent saves/loads/clears to prevent tmp-file collisions.
/// </summary>
public static class CaptureRecoveryStore
{
    public sealed record RecoveryMetadata(int Width, int Height, DateTime CapturedAtUtc, string Label);

    private static readonly object SyncGate = new();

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
        string? tmpPx = null;
        string? tmpMeta = null;
        try
        {
            lock (SyncGate)
            {
                var (pxPath, metaPath) = GetPaths(customFolder);
                Directory.CreateDirectory(Path.GetDirectoryName(pxPath)!);
                tmpPx = pxPath + ".tmp";
                File.WriteAllBytes(tmpPx, frame.Pixels);
                File.Move(tmpPx, pxPath, overwrite: true);
                tmpPx = null;

                var meta = new RecoveryMetadata(frame.Width, frame.Height, DateTime.UtcNow, label);
                tmpMeta = metaPath + ".tmp";
                File.WriteAllText(tmpMeta, JsonSerializer.Serialize(meta));
                File.Move(tmpMeta, metaPath, overwrite: true);
                tmpMeta = null;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recovery", $"Failed saving recovery snapshot: {ex.Message}");
            TryDeleteQuietly(tmpPx);
            TryDeleteQuietly(tmpMeta);
        }
    }

    public static (CaptureFrame Frame, RecoveryMetadata Meta)? TryLoadLast(string? customFolder = null)
    {
        try
        {
            lock (SyncGate)
            {
                var (pxPath, metaPath) = GetPaths(customFolder);
                if (!File.Exists(pxPath) || !File.Exists(metaPath)) return null;
                var meta = JsonSerializer.Deserialize<RecoveryMetadata>(File.ReadAllText(metaPath));
                if (meta is null || meta.Width <= 0 || meta.Height <= 0) return null;
                byte[] pixels = File.ReadAllBytes(pxPath);
                long expected = (long)meta.Width * meta.Height * 4L;
                if (expected <= 0 || expected > Array.MaxLength || pixels.Length < expected) return null;
                return (new CaptureFrame(meta.Width, meta.Height, pixels), meta);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recovery", $"Failed loading recovery snapshot: {ex.Message}");
            return null;
        }
    }

    public static void Clear(string? customFolder = null)
    {
        try
        {
            lock (SyncGate)
            {
                var (pxPath, metaPath) = GetPaths(customFolder);
                if (File.Exists(pxPath)) File.Delete(pxPath);
                if (File.Exists(metaPath)) File.Delete(metaPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Recovery", $"Failed clearing recovery snapshot: {ex.Message}");
        }
    }

    private static void TryDeleteQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort temp cleanup */ }
    }
}
