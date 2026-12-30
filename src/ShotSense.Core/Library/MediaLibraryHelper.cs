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
}
