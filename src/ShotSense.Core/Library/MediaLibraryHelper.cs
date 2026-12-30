namespace ShotSense.Core.Library;

public sealed record LibraryItemInfo(
    string FilePath,
    string FileName,
    string Kind,
    DateTime LastWriteUtc,
    long SizeBytes,
    bool Exists,
    bool IsExternal);

/// <summary>
/// Pure search, filter, sort, and formatting helpers for ShotSense's Library view.
/// </summary>
public static class MediaLibraryHelper
{
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp", ".ico"
    };

    public static readonly HashSet<string> AllSupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp", ".ico", ".gif", ".mp4"
    };

    public static string NormalizeKind(string filePath)
    {
        string raw = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
        return raw switch
        {
            "JPEG" => "JPG",
            "TIFF" => "TIF",
            _ => string.IsNullOrEmpty(raw) ? "FILE" : raw
        };
    }

    public static bool IsImageKind(string kind) =>
        kind.ToUpperInvariant() is "PNG" or "JPG" or "BMP" or "TIF" or "WEBP" or "ICO";

    public static bool IsVideoKind(string kind) =>
        string.Equals(kind, "MP4", StringComparison.OrdinalIgnoreCase);

    public static bool IsGifKind(string kind) =>
        string.Equals(kind, "GIF", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<LibraryItemInfo> FilterAndSort(
        IEnumerable<LibraryItemInfo> items,
        string? searchQuery,
        string? categoryFilter,
        string? sortBy)
    {
        string q = (searchQuery ?? string.Empty).Trim();
        string cat = (categoryFilter ?? "All").Trim();
        string sort = (sortBy ?? "Newest").Trim();

        IEnumerable<LibraryItemInfo> query = items;

        if (q.Length > 0)
        {
            query = query.Where(i =>
                i.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Kind.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        query = cat.ToUpperInvariant() switch
        {
            "IMAGES" => query.Where(i => IsImageKind(i.Kind)),
            "VIDEOS" => query.Where(i => IsVideoKind(i.Kind)),
            "GIFS" => query.Where(i => IsGifKind(i.Kind)),
            _ => query
        };

        query = sort.ToUpperInvariant() switch
        {
            "NAME" => query.OrderBy(i => i.FileName, StringComparer.OrdinalIgnoreCase),
            "SIZE" => query.OrderByDescending(i => i.SizeBytes).ThenByDescending(i => i.LastWriteUtc),
            "TYPE" => query.OrderBy(i => i.Kind, StringComparer.OrdinalIgnoreCase).ThenByDescending(i => i.LastWriteUtc),
            _ => query.OrderByDescending(i => i.LastWriteUtc)
        };

        return query.ToList();
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    /// <summary>
    /// Reads image pixel dimensions straight from PNG/BMP/GIF/JPEG headers without decoding pixel buffers.
    /// </summary>
    public static (int Width, int Height)? ReadImageDimensions(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> hdr = stackalloc byte[32];
            int read = fs.Read(hdr);
            if (read < 10) return null;

            // PNG: 89 50 4E 47 0D 0A 1A 0A + IHDR width/height big-endian at offsets 16..24
            if (read >= 24 && hdr[0] == 0x89 && hdr[1] == 0x50 && hdr[2] == 0x4E && hdr[3] == 0x47)
            {
                int w = (hdr[16] << 24) | (hdr[17] << 16) | (hdr[18] << 8) | hdr[19];
                int h = (hdr[20] << 24) | (hdr[21] << 16) | (hdr[22] << 8) | hdr[23];
                return (w > 0 && h > 0) ? (w, h) : null;
            }

            // GIF: GIF87a / GIF89a width/height little-endian at 6..10
            if (hdr[0] == 'G' && hdr[1] == 'I' && hdr[2] == 'F')
            {
                int w = hdr[6] | (hdr[7] << 8);
                int h = hdr[8] | (hdr[9] << 8);
                return (w > 0 && h > 0) ? (w, h) : null;
            }

            // BMP: 'B' 'M', DIB width/height little-endian at 18..26
            if (read >= 26 && hdr[0] == 'B' && hdr[1] == 'M')
            {
                int w = BitConverter.ToInt32(hdr[18..22]);
                int h = Math.Abs(BitConverter.ToInt32(hdr[22..26]));
                return (w > 0 && h > 0) ? (w, h) : null;
            }

            // JPEG: scan SOF0/SOF1/SOF2 markers
            if (hdr[0] == 0xFF && hdr[1] == 0xD8)
            {
                fs.Position = 2;
                Span<byte> seg = stackalloc byte[9];
                while (fs.Position < fs.Length - 8)
                {
                    int b = fs.ReadByte();
                    if (b != 0xFF) continue;
                    int marker = fs.ReadByte();
                    while (marker == 0xFF) marker = fs.ReadByte();
                    if (marker is 0xD8 or 0xD9 or 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
                    if (marker is 0xC0 or 0xC1 or 0xC2)
                    {
                        if (fs.Read(seg[..7]) == 7)
                        {
                            int h = (seg[3] << 8) | seg[4];
                            int w = (seg[5] << 8) | seg[6];
                            return (w > 0 && h > 0) ? (w, h) : null;
                        }
                        break;
                    }
                    int b1 = fs.ReadByte(), b2 = fs.ReadByte();
                    if (b1 < 0 || b2 < 0) break;
                    int len = (b1 << 8) | b2;
                    if (len < 2) break;
                    fs.Position += len - 2;
                }
            }
        }
        catch { }
        return null;
    }

    public static bool TryRenameFile(string oldPath, string newBaseName, out string newPath, out string? error)
    {
        newPath = oldPath;
        error = null;
        if (!File.Exists(oldPath))
        {
            error = "File does not exist.";
            return false;
        }
        string cleaned = (newBaseName ?? string.Empty).Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            cleaned = cleaned.Replace(c.ToString(), string.Empty);
        cleaned = cleaned.Trim(' ', '.');
        if (cleaned.Length == 0)
        {
            error = "Enter a valid file name.";
            return false;
        }
        string dir = Path.GetDirectoryName(oldPath) ?? string.Empty;
        string ext = Path.GetExtension(oldPath);
        string candidate = Path.Combine(dir, cleaned + ext);
        if (string.Equals(oldPath, candidate, StringComparison.OrdinalIgnoreCase))
        {
            newPath = oldPath;
            return true;
        }
        if (File.Exists(candidate))
        {
            error = $"A file named \"{cleaned}{ext}\" already exists.";
            return false;
        }
        try
        {
            File.Move(oldPath, candidate);
            newPath = candidate;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
