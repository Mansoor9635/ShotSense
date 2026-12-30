namespace ShotSense.Core.Media;

public sealed record ImageQualityProfile(
    string Id,
    string Format,
    string Extension,
    int JpegQuality,
    bool IsLossless,
    string DisplayName,
    string ShortLabel);

public sealed record CaptureQualityProfile(
    string Id,
    bool ForceGdi,
    bool StrictDxgi,
    string DisplayName,
    string ShortLabel);

public sealed record CaptureResolutionProfile(
    string Id,
    int TargetLongEdge, // 0 = Native 1:1 monitor pixels (never resample)
    string DisplayName,
    string ShortLabel);

public sealed record Mp4QualityProfile(
    string Id,
    int Fps,
    int BitrateKbps,
    int CodecQuality,
    bool UseHighProfile,
    bool UseQualityRateControl,
    int KeyframeIntervalFrames,
    string DisplayName,
    string ShortLabel);

public sealed record GifQualityProfile(
    string Id,
    int MaxColors,
    int OctreeDepth,
    int PixelTolerance,
    bool FullSample,
    int MaxWidth, // 0 = native full resolution (no downscale)
    int Fps,
    int MaxFrames,
    string DisplayName,
    string ShortLabel);

public sealed record ScrollQualityProfile(
    string Id,
    int MaxHeight,
    double MaxMatchScore,
    double MaxVerifyDiff,
    int SampleIntervalMs,
    int DenseCols,
    string DisplayName,
    string ShortLabel);

public enum OcrQualityMode
{
    Max,
    High,
    Native
}

public sealed record OcrQualityProfile(
    string Id,
    OcrQualityMode Mode,
    string DisplayName,
    string ShortLabel);

public sealed record ThumbnailQualityProfile(
    string Id,
    int DecodePixelWidth,
    bool HighQualityScaling,
    string DisplayName,
    string ShortLabel);

public sealed record RedactionQualityProfile(
    string Id,
    string Mode,
    int DefaultRadius,
    string DisplayName,
    string ShortLabel);

public sealed record GlobalQualityProfile(
    string Id,
    string DisplayName,
    string Description,
    string ImageId,
    string ResolutionId,
    string CaptureId,
    string Mp4Id,
    string GifId,
    string ScrollId,
    string OcrId,
    string RedactionId,
    string ThumbnailId);

/// <summary>
/// Central immutable catalog of quality & fidelity presets for every ShotSense feature.
/// Defaults to Maximum Fidelity: native 1:1 physical pixels, lossless PNG, no unnecessary resampling,
/// and highest practical encoding quality. Inherently lossy formats (JPEG, H.264 MP4, 8-bit GIF89a)
/// are explicitly labelled honestly.
/// </summary>
public static class QualityProfiles
{
    public const string DefaultGlobalId = "MaxFidelity";
    public const string CustomGlobalId = "Custom";
    public const string DefaultImageId = "PngLossless";
    public const string DefaultCaptureId = "AutoMax";
    public const string DefaultResolutionId = "Native";
    public const string DefaultMp4Id = "Max";
    public const string DefaultGifId = "Max";
    public const string DefaultScrollId = "LosslessMax";
    public const string DefaultOcrId = "Max";
    public const string DefaultRedactionId = "Blackout";
    public const string DefaultThumbnailId = "Max";

    public static readonly IReadOnlyList<GlobalQualityProfile> Global =
    [
        new("MaxFidelity", "Maximum Fidelity (Recommended)",
            "Native 1:1 physical pixels, lossless PNG, zero unnecessary resampling, highest practical video/GIF/OCR fidelity.",
            "PngLossless", "Native", "AutoMax", "Max", "Max", "LosslessMax", "Max", "Blackout", "Max"),
        new("Balanced", "Balanced",
            "Native 1:1 dimensions, lossless PNG screenshots, smaller high-quality recordings and faster OCR/previews.",
            "PngLossless", "Native", "AutoMax", "High", "High", "High", "High", "Blackout", "Balanced"),
        new("Compact", "Compact",
            "Native 1:1 dimensions preserved, lossy JPEG q=85 (may soften UI text edges) and compact recordings.",
            "Jpeg85", "Native", "AutoMax", "Compact", "Compact", "Balanced", "Native", "Blackout", "Balanced")
    ];

    public static readonly IReadOnlyList<ImageQualityProfile> Image =
    [
        new("PngLossless", "Png", "png", 100, true, "PNG · Lossless (bit-exact)", "PNG lossless"),
        new("TiffUncompressed", "Tiff", "tif", 100, true, "TIFF · Uncompressed lossless", "TIFF lossless"),
        new("BmpUncompressed", "Bmp", "bmp", 100, true, "BMP · Uncompressed lossless", "BMP lossless"),
        new("Jpeg100", "Jpeg", "jpg", 100, false, "JPEG · Max q=100 (lossy)", "JPEG q=100 (lossy)"),
        new("Jpeg95", "Jpeg", "jpg", 95, false, "JPEG · High q=95 (lossy)", "JPEG q=95 (lossy)"),
        new("Jpeg85", "Jpeg", "jpg", 85, false, "JPEG · Balanced q=85 (lossy)", "JPEG q=85 (lossy)"),
        new("Jpeg75", "Jpeg", "jpg", 75, false, "JPEG · Compact q=75 (lossy)", "JPEG q=75 (lossy)")
    ];

    public static readonly IReadOnlyList<CaptureQualityProfile> Capture =
    [
        new("AutoMax", false, false, "Auto Max · DXGI D3D11 + HDR→sRGB (GDI fallback)", "DXGI Max"),
        new("DxgiStrict", false, true, "DXGI Strict · D3D11 GPU Direct", "DXGI Direct"),
        new("GdiBitBlt", true, false, "GDI BitBlt · Win32 compatibility (32-bit)", "GDI BitBlt")
    ];

    public static readonly IReadOnlyList<CaptureResolutionProfile> Resolution =
    [
        new("Native", 0, "Native 1:1 · exact monitor pixels (recommended — zero resampling)", "Native 1:1"),
        new("Uhd4K", 3840, "4K UHD target · 3840 px (Catmull-Rom upscale on lower displays — no new detail)", "4K upscale"),
        new("Qhd1440p", 2560, "2K / QHD target · 2560 px (Catmull-Rom upscale on lower displays)", "2K upscale"),
        new("Fhd1080p", 1920, "Full HD target · 1920 px (Catmull-Rom upscale on lower displays)", "1080p upscale")
    ];

    // Windows Media Foundation inbox H.264 MFT is inherently lossy; Max pushes High Profile + Quality RC=100 + 50 Mbps @ 60 fps.
    public static readonly IReadOnlyList<Mp4QualityProfile> Mp4 =
    [
        new("Max", 60, 50000, 100, true, true, 60, "Max · 60 fps · 50 Mbps · H.264 High (lossy)", "Max 60fps"),
        new("Ultra", 60, 25000, 95, true, true, 60, "Ultra · 60 fps · 25 Mbps (lossy)", "Ultra 60fps"),
        new("High", 30, 15000, 90, true, true, 30, "High · 30 fps · 15 Mbps (lossy)", "High 30fps"),
        new("Balanced", 30, 8000, 80, true, false, 60, "Balanced · 30 fps · 8 Mbps (lossy)", "Balanced 30fps"),
        new("Compact", 24, 4000, 65, false, false, 48, "Compact · 24 fps · 4 Mbps (lossy)", "Compact 24fps")
    ];

    // GIF89a is an 8-bit 256-color palette format; Max uses depth 8 + tolerance 0 + full pixel sampling + native width (lossless when ≤255 unique colors).
    public static readonly IReadOnlyList<GifQualityProfile> Gif =
    [
        new("Max", 255, 8, 0, true, 0, 20, 1200, "Max · 255c · depth 8 · exact diff · native · 20 fps (8-bit)", "Max 255c"),
        new("High", 255, 7, 1, true, 1440, 15, 900, "High · 255c · depth 7 · 1440 px · 15 fps (8-bit)", "High 255c"),
        new("Balanced", 192, 6, 3, false, 1080, 12, 600, "Balanced · 192c · depth 6 · 1080 px · 12 fps (8-bit)", "Balanced"),
        new("Compact", 128, 5, 4, false, 720, 10, 450, "Compact · 128c · depth 5 · 720 px · 10 fps (8-bit)", "Compact")
    ];

    public static readonly IReadOnlyList<ScrollQualityProfile> Scroll =
    [
        new("LosslessMax", 32767, 10.0, 12.0, 150, 144, "Lossless Max · native BGRA · tight match · 32767 px", "Lossless Max"),
        new("High", 24000, 14.0, 18.0, 180, 96, "High · native BGRA · 24000 px", "High"),
        new("Balanced", 16000, 16.0, 22.0, 220, 64, "Balanced · fast stitch · 16000 px", "Balanced")
    ];

    public static readonly IReadOnlyList<OcrQualityProfile> Ocr =
    [
        new("Max", OcrQualityMode.Max, "Max · up to 3.5× Catmull-Rom upscale", "Max 3.5×"),
        new("High", OcrQualityMode.High, "High · up to 2× Catmull-Rom upscale", "High 2×"),
        new("Native", OcrQualityMode.Native, "Native · 1× original pixels", "Native 1×")
    ];

    public static readonly IReadOnlyList<RedactionQualityProfile> Redaction =
    [
        new("Blackout", "Blackout", 16, "Blackout · irreversible lossless", "Blackout"),
        new("Gaussian", "Gaussian", 20, "Gaussian Blur · visual softening only", "Gaussian"),
        new("Pixelate", "Pixelate", 16, "Pixelate · mosaic softening only", "Pixelate")
    ];

    public static readonly IReadOnlyList<ThumbnailQualityProfile> Thumbnail =
    [
        new("Max", 360, true, "Max · 360 px sharp preview", "Max 360px"),
        new("Balanced", 220, false, "Balanced · 220 px fast preview", "Balanced 220px")
    ];

    public static ImageQualityProfile GetImage(string? id) =>
        Image.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Image[0];

    public static CaptureQualityProfile GetCapture(string? id) =>
        Capture.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Capture[0];

    public static GlobalQualityProfile GetGlobal(string? id) =>
        Global.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Global[0];

    /// <summary>
    /// Computes resolution- and frame-rate-aware H.264 target bitrate (kbps) scaled cleanly from bits-per-pixel-per-frame
    /// so tiny region clips stay lean while 1440p/4K 60fps captures avoid blocking and text ringing.
    /// </summary>
    public static int ComputeRecommendedMp4BitrateKbps(int width, int height, int fps, Mp4QualityProfile profile)
    {
        double w = Math.Max(16, width);
        double h = Math.Max(16, height);
        double rate = Math.Clamp(fps, 10, 60);
        double bpp = profile.Id switch
        {
            "Max" => 0.40,
            "Ultra" => 0.22,
            "High" => 0.16,
            "Balanced" => 0.10,
            _ => 0.06
        };
        double scaledKbps = (w * h * rate * bpp) / 1000.0;
        int floorKbps = Math.Max(1000, profile.BitrateKbps / 10);
        int ceilingKbps = Math.Max(profile.BitrateKbps, width >= 3000 ? 80000 : profile.BitrateKbps);
        return (int)Math.Clamp(Math.Round(scaledKbps), floorKbps, ceilingKbps);
    }

    public static CaptureResolutionProfile GetResolution(string? id) =>
        Resolution.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Resolution[0];

    /// <summary>
    /// Computes the output pixel dimensions for a screenshot under the chosen resolution profile.
    /// Never downscales displays larger than the target, keeps native 1:1 when TargetLongEdge == 0,
    /// and scales regions/windows by the source monitor's density factor so tiny UI crops stay natural.
    /// </summary>
    public static (int Width, int Height) ResolveScreenshotSize(
        int srcWidth,
        int srcHeight,
        int monitorWidth,
        int monitorHeight,
        CaptureResolutionProfile profile,
        bool isFullScreen)
    {
        int sw = Math.Max(1, srcWidth);
        int sh = Math.Max(1, srcHeight);
        if (profile.TargetLongEdge <= 0)
            return (sw, sh);

        int refLong = isFullScreen
            ? Math.Max(sw, sh)
            : Math.Max(Math.Max(monitorWidth, monitorHeight), Math.Max(sw, sh));

        if (refLong <= 0 || refLong >= profile.TargetLongEdge)
            return (sw, sh);

        double scale = profile.TargetLongEdge / (double)refLong;
        int tw = Math.Max(sw, (int)Math.Round(sw * scale));
        int th = Math.Max(sh, (int)Math.Round(sh * scale));
        return (tw, th);
    }

    public static Mp4QualityProfile GetMp4(string? id) =>
        Mp4.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Mp4[0];

    public static GifQualityProfile GetGif(string? id) =>
        Gif.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Gif[0];

    public static ScrollQualityProfile GetScroll(string? id) =>
        Scroll.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Scroll[0];

    public static OcrQualityProfile GetOcr(string? id) =>
        Ocr.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Ocr[0];

    public static RedactionQualityProfile GetRedaction(string? id) =>
        Redaction.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Redaction[0];

    public static ThumbnailQualityProfile GetThumbnail(string? id) =>
        Thumbnail.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Thumbnail[0];
}
