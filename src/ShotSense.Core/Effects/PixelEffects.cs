using ShotSense.Core.Capture;

namespace ShotSense.Core.Effects;

public readonly record struct ColorInfo(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public string Rgb => $"rgb({R}, {G}, {B})";

    public (double H, double S, double L) ToHsl()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double l = (max + min) / 2.0;
        double h = 0, s = 0;

        if (delta > 1e-6)
        {
            s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
            if (Math.Abs(max - r) < 1e-6) h = ((g - b) / delta + (g < b ? 6 : 0)) / 6.0;
            else if (Math.Abs(max - g) < 1e-6) h = ((b - r) / delta + 2) / 6.0;
            else h = ((r - g) / delta + 4) / 6.0;
        }
        return (Math.Round(h * 360.0, 1), Math.Round(s * 100.0, 1), Math.Round(l * 100.0, 1));
    }

    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double h = 0;
        double s = max <= 1e-6 ? 0 : delta / max;

        if (delta > 1e-6)
        {
            if (Math.Abs(max - r) < 1e-6) h = ((g - b) / delta + (g < b ? 6 : 0)) / 6.0;
            else if (Math.Abs(max - g) < 1e-6) h = ((b - r) / delta + 2) / 6.0;
            else h = ((r - g) / delta + 4) / 6.0;
        }
        return (Math.Round(h * 360.0, 1), Math.Round(s * 100.0, 1), Math.Round(max * 100.0, 1));
    }

    public (double C, double M, double Y, double K) ToCmyk()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double k = 1.0 - Math.Max(r, Math.Max(g, b));
        if (k >= 1.0 - 1e-6) return (0, 0, 0, 100);
        double denom = 1.0 - k;
        return (
            Math.Round((1.0 - r - k) / denom * 100.0, 1),
            Math.Round((1.0 - g - k) / denom * 100.0, 1),
            Math.Round((1.0 - b - k) / denom * 100.0, 1),
            Math.Round(k * 100.0, 1));
    }

    public string HslString
    {
        get { var (h, s, l) = ToHsl(); return $"hsl({h:0}°, {s:0}%, {l:0}%)"; }
    }

    public string HsvString
    {
        get { var (h, s, v) = ToHsv(); return $"hsv({h:0}°, {s:0}%, {v:0}%)"; }
    }

    public string CmykString
    {
        get { var (c, m, y, k) = ToCmyk(); return $"cmyk({c:0}%, {m:0}%, {y:0}%, {k:0}%)"; }
    }

    public double RelativeLuminance()
    {
        static double Linear(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);
    }

    public double ContrastRatio(ColorInfo other)
    {
        double l1 = RelativeLuminance();
        double l2 = other.RelativeLuminance();
        double hi = Math.Max(l1, l2);
        double lo = Math.Min(l1, l2);
        return (hi + 0.05) / (lo + 0.05);
    }
}

/// <summary>
/// High-speed CPU pixel effects in BGRA32 for sensitive information redaction and live region previews.
/// </summary>
public static class PixelEffects
{
    /// <summary>
    /// Applies a 3-pass separable sliding-window box blur approximating a true Gaussian kernel in O(N) time.
    /// </summary>
    public static CaptureFrame ApplyGaussianBlur(CaptureFrame source, int radius)
    {
        ArgumentNullException.ThrowIfNull(source);
        radius = Math.Clamp(radius, 1, 64);

        var current = source.Clone();
        var scratch = new byte[current.Pixels.Length];
        int w = current.Width;
        int h = current.Height;
        int stride = current.Stride;
        int r = Math.Max(1, radius / 2);

        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurHorizontal(current.Pixels, scratch, w, h, stride, r);
            BoxBlurVertical(scratch, current.Pixels, w, h, stride, r);
        }

        return current;
    }

    public static CaptureFrame ApplyPixelate(CaptureFrame source, int blockSize)
    {
        ArgumentNullException.ThrowIfNull(source);
        blockSize = Math.Clamp(blockSize, 2, 128);

        var dst = source.Clone();
        int w = dst.Width;
        int h = dst.Height;
        int stride = dst.Stride;

        for (int by = 0; by < h; by += blockSize)
        {
            int yEnd = Math.Min(h, by + blockSize);
            for (int bx = 0; bx < w; bx += blockSize)
            {
                int xEnd = Math.Min(w, bx + blockSize);
                long sb = 0, sg = 0, sr = 0, sa = 0;
                int count = 0;

                for (int y = by; y < yEnd; y++)
                {
                    int row = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int i = row + x * 4;
                        sb += source.Pixels[i];
                        sg += source.Pixels[i + 1];
                        sr += source.Pixels[i + 2];
                        sa += source.Pixels[i + 3];
                        count++;
                    }
                }

                byte ab = (byte)(sb / count);
                byte ag = (byte)(sg / count);
                byte ar = (byte)(sr / count);
                byte aa = (byte)(sa / count);

                for (int y = by; y < yEnd; y++)
                {
                    int row = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int i = row + x * 4;
                        dst.Pixels[i] = ab;
                        dst.Pixels[i + 1] = ag;
                        dst.Pixels[i + 2] = ar;
                        dst.Pixels[i + 3] = aa;
                    }
                }
            }
        }
        return dst;
    }

    public static CaptureFrame ApplySolidRedact(CaptureFrame source, byte r = 15, byte g = 18, byte b = 24, byte a = 255)
    {
        ArgumentNullException.ThrowIfNull(source);
        var dst = new CaptureFrame(source.Width, source.Height, timestampTicks: source.TimestampTicks);
        for (int i = 0; i < dst.Pixels.Length; i += 4)
        {
            dst.Pixels[i] = b;
            dst.Pixels[i + 1] = g;
            dst.Pixels[i + 2] = r;
            dst.Pixels[i + 3] = a;
        }
        return dst;
    }

    public static void ApplySolidRedactInPlace(CaptureFrame target, int x, int y, int width, int height, byte r = 0, byte g = 0, byte b = 0, byte a = 255)
    {
        int x0 = Math.Clamp(x, 0, target.Width);
        int y0 = Math.Clamp(y, 0, target.Height);
        int x1 = Math.Clamp(x + width, 0, target.Width);
        int y1 = Math.Clamp(y + height, 0, target.Height);
        if (x1 <= x0 || y1 <= y0) return;

        for (int row = y0; row < y1; row++)
        {
            int rowStart = row * target.Stride;
            for (int col = x0; col < x1; col++)
            {
                int i = rowStart + col * 4;
                target.Pixels[i] = b;
                target.Pixels[i + 1] = g;
                target.Pixels[i + 2] = r;
                target.Pixels[i + 3] = a;
            }
        }
    }

    public static void ApplyRegionBlurInPlace(CaptureFrame target, int x, int y, int width, int height, int radius)
    {
        int x0 = Math.Clamp(x, 0, target.Width);
        int y0 = Math.Clamp(y, 0, target.Height);
        int x1 = Math.Clamp(x + width, 0, target.Width);
        int y1 = Math.Clamp(y + height, 0, target.Height);
        if (x1 <= x0 || y1 <= y0) return;

        var crop = target.Crop(x0, y0, x1 - x0, y1 - y0);
        var blurred = ApplyGaussianBlur(crop, radius);
        Blit(target, blurred, x0, y0);
    }

    public static void ApplyRegionPixelateInPlace(CaptureFrame target, int x, int y, int width, int height, int blockSize)
    {
        int x0 = Math.Clamp(x, 0, target.Width);
        int y0 = Math.Clamp(y, 0, target.Height);
        int x1 = Math.Clamp(x + width, 0, target.Width);
        int y1 = Math.Clamp(y + height, 0, target.Height);
        if (x1 <= x0 || y1 <= y0) return;

        var crop = target.Crop(x0, y0, x1 - x0, y1 - y0);
        var mosaic = ApplyPixelate(crop, blockSize);
        Blit(target, mosaic, x0, y0);
    }

    private static void Blit(CaptureFrame dst, CaptureFrame src, int dstX, int dstY)
    {
        int rowBytes = src.Width * 4;
        for (int y = 0; y < src.Height; y++)
        {
            Buffer.BlockCopy(src.Pixels, y * src.Stride, dst.Pixels, (dstY + y) * dst.Stride + dstX * 4, rowBytes);
        }
    }

    private static unsafe void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int stride, int r)
    {
        double inv = 1.0 / (r + r + 1);
        int maxW = w - 1;
        fixed (byte* sBase = src)
        fixed (byte* dBase = dst)
        {
            for (int y = 0; y < h; y++)
            {
                byte* sr = sBase + (long)y * stride;
                byte* dr = dBase + (long)y * stride;
                int sb = 0, sg = 0, srSum = 0, sa = 0;
                for (int k = -r; k <= r; k++)
                {
                    int cx = k < 0 ? 0 : (k > maxW ? maxW : k);
                    byte* p = sr + cx * 4;
                    sb += p[0]; sg += p[1]; srSum += p[2]; sa += p[3];
                }

                for (int x = 0; x < w; x++)
                {
                    byte* dp = dr + x * 4;
                    dp[0] = (byte)Math.Clamp((int)(sb * inv + 0.5), 0, 255);
                    dp[1] = (byte)Math.Clamp((int)(sg * inv + 0.5), 0, 255);
                    dp[2] = (byte)Math.Clamp((int)(srSum * inv + 0.5), 0, 255);
                    dp[3] = (byte)Math.Clamp((int)(sa * inv + 0.5), 0, 255);

                    int remX = x - r; if (remX < 0) remX = 0;
                    int addX = x + r + 1; if (addX > maxW) addX = maxW;
                    byte* rp = sr + remX * 4;
                    byte* ap = sr + addX * 4;

                    sb += ap[0] - rp[0];
                    sg += ap[1] - rp[1];
                    srSum += ap[2] - rp[2];
                    sa += ap[3] - rp[3];
                }
            }
        }
    }

    private static unsafe void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int stride, int r)
    {
        double inv = 1.0 / (r + r + 1);
        int maxH = h - 1;
        fixed (byte* sBase = src)
        fixed (byte* dBase = dst)
        {
            for (int x = 0; x < w; x++)
            {
                int col = x * 4;
                int sb = 0, sg = 0, srSum = 0, sa = 0;
                for (int k = -r; k <= r; k++)
                {
                    int cy = k < 0 ? 0 : (k > maxH ? maxH : k);
                    byte* p = sBase + (long)cy * stride + col;
                    sb += p[0]; sg += p[1]; srSum += p[2]; sa += p[3];
                }

                for (int y = 0; y < h; y++)
                {
                    byte* dp = dBase + (long)y * stride + col;
                    dp[0] = (byte)Math.Clamp((int)(sb * inv + 0.5), 0, 255);
                    dp[1] = (byte)Math.Clamp((int)(sg * inv + 0.5), 0, 255);
                    dp[2] = (byte)Math.Clamp((int)(srSum * inv + 0.5), 0, 255);
                    dp[3] = (byte)Math.Clamp((int)(sa * inv + 0.5), 0, 255);

                    int remY = y - r; if (remY < 0) remY = 0;
                    int addY = y + r + 1; if (addY > maxH) addY = maxH;
                    byte* rp = sBase + (long)remY * stride + col;
                    byte* ap = sBase + (long)addY * stride + col;

                    sb += ap[0] - rp[0];
                    sg += ap[1] - rp[1];
                    srSum += ap[2] - rp[2];
                    sa += ap[3] - rp[3];
                }
            }
        }
    }

    /// <summary>
    /// Detects the nearest strong luminance edge in the given direction from (x, y) for ruler snapping.
    /// </summary>
    public static int FindNearestEdgeX(CaptureFrame frame, int x, int y, int maxSearchRadius = 24, double threshold = 22.0)
    {
        int cy = Math.Clamp(y, 0, frame.Height - 1);
        for (int d = 1; d <= maxSearchRadius; d++)
        {
            if (x - d > 0 && LuminanceDelta(frame, x - d, cy, x - d - 1, cy) >= threshold)
                return x - d;
            if (x + d < frame.Width - 1 && LuminanceDelta(frame, x + d, cy, x + d + 1, cy) >= threshold)
                return x + d;
        }
        return x;
    }

    public static int FindNearestEdgeY(CaptureFrame frame, int x, int y, int maxSearchRadius = 24, double threshold = 22.0)
    {
        int cx = Math.Clamp(x, 0, frame.Width - 1);
        for (int d = 1; d <= maxSearchRadius; d++)
        {
            if (y - d > 0 && LuminanceDelta(frame, cx, y - d, cx, y - d - 1) >= threshold)
                return y - d;
            if (y + d < frame.Height - 1 && LuminanceDelta(frame, cx, y + d, cx, y + d + 1) >= threshold)
                return y + d;
        }
        return y;
    }

    private static double LuminanceDelta(CaptureFrame f, int x1, int y1, int x2, int y2)
    {
        var p1 = f.GetPixel(x1, y1);
        var p2 = f.GetPixel(x2, y2);
        double l1 = 0.299 * p1.R + 0.587 * p1.G + 0.114 * p1.B;
        double l2 = 0.299 * p2.R + 0.587 * p2.G + 0.114 * p2.B;
        return Math.Abs(l1 - l2);
    }
}
