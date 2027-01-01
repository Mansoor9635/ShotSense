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

            // TIFF: little-endian ('II' 42) or big-endian ('MM' 42) IFD tags 256 (Width) & 257 (Height)
            if (read >= 8 && ((hdr[0] == 'I' && hdr[1] == 'I' && hdr[2] == 42 && hdr[3] == 0) ||
                              (hdr[0] == 'M' && hdr[1] == 'M' && hdr[2] == 0 && hdr[3] == 42)))
            {
                bool le = hdr[0] == 'I';
                uint ReadU32(ReadOnlySpan<byte> s) => le
                    ? (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24))
                    : (uint)((s[0] << 24) | (s[1] << 16) | (s[2] << 8) | s[3]);
                ushort ReadU16(ReadOnlySpan<byte> s) => le
                    ? (ushort)(s[0] | (s[1] << 8))
                    : (ushort)((s[0] << 8) | s[1]);

                uint ifdOffset = ReadU32(hdr[4..8]);
                if (ifdOffset < fs.Length - 2)
                {
                    fs.Position = ifdOffset;
                    Span<byte> cntBuf = stackalloc byte[2];
                    if (fs.Read(cntBuf) == 2)
                    {
                        int count = ReadU16(cntBuf);
                        int tw = 0, th = 0;
                        Span<byte> entry = stackalloc byte[12];
                        for (int i = 0; i < Math.Min(count, 64) && fs.Position <= fs.Length - 12; i++)
                        {
                            if (fs.Read(entry) != 12) break;
                            ushort tag = ReadU16(entry[..2]);
                            ushort fieldType = ReadU16(entry[2..4]);
                            uint val = fieldType == 3 ? ReadU16(entry[8..10]) : ReadU32(entry[8..12]);
                            if (tag == 256) tw = (int)val;
                            else if (tag == 257) th = (int)val;
                            if (tw > 0 && th > 0) return (tw, th);
                        }
                    }
                }
            }

            // WebP: RIFF....WEBP + VP8X / VP8L / VP8 chunk
            if (read >= 30 && hdr[0] == 'R' && hdr[1] == 'I' && hdr[2] == 'F' && hdr[3] == 'F' &&
                hdr[8] == 'W' && hdr[9] == 'E' && hdr[10] == 'B' && hdr[11] == 'P')
            {
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == 'X')
                {
                    int w = 1 + (hdr[24] | (hdr[25] << 8) | (hdr[26] << 16));
                    int h = 1 + (hdr[27] | (hdr[28] << 8) | (hdr[29] << 16));
                    return (w > 0 && h > 0) ? (w, h) : null;
                }
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == 'L')
                {
                    uint bits = (uint)(hdr[21] | (hdr[22] << 8) | (hdr[23] << 16) | (hdr[24] << 24));
                    int w = (int)(bits & 0x3FFF) + 1;
                    int h = (int)((bits >> 14) & 0x3FFF) + 1;
                    return (w > 0 && h > 0) ? (w, h) : null;
                }
                if (hdr[12] == 'V' && hdr[13] == 'P' && hdr[14] == '8' && hdr[15] == ' ')
                {
                    int w = (hdr[26] | (hdr[27] << 8)) & 0x3FFF;
                    int h = (hdr[28] | (hdr[29] << 8)) & 0x3FFF;
                    return (w > 0 && h > 0) ? (w, h) : null;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Ignore unreadable or malformed image headers during library indexing
        }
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
