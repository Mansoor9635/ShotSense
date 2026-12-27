using System.Text.Json;

namespace ShotSense.Core.Capture;

/// <summary>
/// Tiny local recovery ring buffer storing metadata + raw lossless pixel backup of the last capture
/// so an accidental close or crash can never lose a user's capture.
/// </summary>
public static class CaptureRecoveryStore
{
    public sealed record RecoveryMetadata(int Width, int Height, DateTime CapturedAtUtc, string Label);

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShotSense",
        "Recovery");

    private static string PixelsPath => Path.Combine(Folder, "last_capture.bgra");
    private static string MetaPath => Path.Combine(Folder, "last_capture.json");

    public static bool HasRecoverableCapture => File.Exists(PixelsPath) && File.Exists(MetaPath);

    public static void SaveAsync(CaptureFrame frame, string label)
    {
        var copy = frame.Clone();
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string tmpPx = PixelsPath + ".tmp";
                File.WriteAllBytes(tmpPx, copy.Pixels);
                File.Move(tmpPx, PixelsPath, overwrite: true);

                var meta = new RecoveryMetadata(copy.Width, copy.Height, DateTime.UtcNow, label);
                string tmpMeta = MetaPath + ".tmp";
                File.WriteAllText(tmpMeta, JsonSerializer.Serialize(meta));
                File.Move(tmpMeta, MetaPath, overwrite: true);
            }
            catch
            {
                // Recovery write failure must never interrupt capture flow
            }
        });
    }

    public static (CaptureFrame Frame, RecoveryMetadata Meta)? TryLoadLast()
    {
        try
        {
            if (!HasRecoverableCapture) return null;
            var meta = JsonSerializer.Deserialize<RecoveryMetadata>(File.ReadAllText(MetaPath));
            if (meta is null || meta.Width <= 0 || meta.Height <= 0) return null;
            byte[] pixels = File.ReadAllBytes(PixelsPath);
            int expected = checked(meta.Width * meta.Height * 4);
            if (pixels.Length < expected) return null;
            return (new CaptureFrame(meta.Width, meta.Height, pixels), meta);
        }
        catch
        {
            return null;
        }
    }
}
