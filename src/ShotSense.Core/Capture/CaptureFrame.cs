using System.Runtime.CompilerServices;

namespace ShotSense.Core.Capture;

/// <summary>
/// Immutable-dimension BGRA32 pixel buffer (straight/premultiplied 4 bytes per pixel, top-down).
/// Designed for zero-dependency interoperability across DXGI, GDI, Windows.Media.Ocr, GIF, MP4, and WPF.
/// </summary>
public sealed class CaptureFrame
{
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public byte[] Pixels { get; }
    public long TimestampTicks { get; }

    public CaptureFrame(int width, int height, byte[]? pixels = null, long timestampTicks = 0)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

        Width = width;
        Height = height;
        Stride = checked(width * 4);
        int expectedLength = checked(Stride * height);

        if (pixels is not null)
        {
            if (pixels.Length < expectedLength)
                throw new ArgumentException($"Pixel buffer too small: expected {expectedLength}, got {pixels.Length}.", nameof(pixels));
            Pixels = pixels;
        }
        else
        {
            Pixels = new byte[expectedLength];
        }

        TimestampTicks = timestampTicks == 0 ? Environment.TickCount64 : timestampTicks;
    }

    public CaptureFrame Clone()
    {
        var copy = new byte[Stride * Height];
        Buffer.BlockCopy(Pixels, 0, copy, 0, copy.Length);
        return new CaptureFrame(Width, Height, copy, TimestampTicks);
    }

    public CaptureFrame Crop(int x, int y, int width, int height)
    {
        int sx = Math.Clamp(x, 0, Width - 1);
        int sy = Math.Clamp(y, 0, Height - 1);
        int cw = Math.Clamp(width, 1, Width - sx);
        int ch = Math.Clamp(height, 1, Height - sy);

        var dest = new CaptureFrame(cw, ch, timestampTicks: TimestampTicks);
        int rowBytes = cw * 4;
        for (int row = 0; row < ch; row++)
        {
            Buffer.BlockCopy(
                Pixels, (sy + row) * Stride + sx * 4,
                dest.Pixels, row * dest.Stride,
                rowBytes);
        }
        return dest;
    }

    /// <summary>
    /// Fast bilinear downscale/upscale in BGRA32 (useful for thumbnails, OCR upscaling, and GIF resizing).
    /// </summary>
    public CaptureFrame Resize(int targetWidth, int targetHeight)
    {
        targetWidth = Math.Max(1, targetWidth);
        targetHeight = Math.Max(1, targetHeight);
        if (targetWidth == Width && targetHeight == Height)
            return Clone();

        var dst = new CaptureFrame(targetWidth, targetHeight, timestampTicks: TimestampTicks);
        float scaleX = (float)Width / targetWidth;
        float scaleY = (float)Height / targetHeight;

        for (int y = 0; y < targetHeight; y++)
        {
            float fy = (y + 0.5f) * scaleY - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(fy), 0, Height - 1);
            int y1 = Math.Clamp(y0 + 1, 0, Height - 1);
            float wy = Math.Clamp(fy - y0, 0f, 1f);
            float iwy = 1f - wy;

            int row0 = y0 * Stride;
            int row1 = y1 * Stride;
            int dstRow = y * dst.Stride;

            for (int x = 0; x < targetWidth; x++)
            {
                float fx = (x + 0.5f) * scaleX - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(fx), 0, Width - 1);
                int x1 = Math.Clamp(x0 + 1, 0, Width - 1);
                float wx = Math.Clamp(fx - x0, 0f, 1f);
                float iwx = 1f - wx;

                int i00 = row0 + x0 * 4;
                int i10 = row0 + x1 * 4;
                int i01 = row1 + x0 * 4;
                int i11 = row1 + x1 * 4;

                float w00 = iwx * iwy;
                float w10 = wx * iwy;
                float w01 = iwx * wy;
                float w11 = wx * wy;

                int di = dstRow + x * 4;
                dst.Pixels[di] = (byte)Math.Clamp(Pixels[i00] * w00 + Pixels[i10] * w10 + Pixels[i01] * w01 + Pixels[i11] * w11 + 0.5f, 0, 255);
                dst.Pixels[di + 1] = (byte)Math.Clamp(Pixels[i00 + 1] * w00 + Pixels[i10 + 1] * w10 + Pixels[i01 + 1] * w01 + Pixels[i11 + 1] * w11 + 0.5f, 0, 255);
                dst.Pixels[di + 2] = (byte)Math.Clamp(Pixels[i00 + 2] * w00 + Pixels[i10 + 2] * w10 + Pixels[i01 + 2] * w01 + Pixels[i11 + 2] * w11 + 0.5f, 0, 255);
                dst.Pixels[di + 3] = (byte)Math.Clamp(Pixels[i00 + 3] * w00 + Pixels[i10 + 3] * w10 + Pixels[i01 + 3] * w01 + Pixels[i11 + 3] * w11 + 0.5f, 0, 255);
            }
        }
        return dst;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (byte B, byte G, byte R, byte A) GetPixel(int x, int y)
    {
        int cx = Math.Clamp(x, 0, Width - 1);
        int cy = Math.Clamp(y, 0, Height - 1);
        int idx = cy * Stride + cx * 4;
        return (Pixels[idx], Pixels[idx + 1], Pixels[idx + 2], Pixels[idx + 3]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetPixel(int x, int y, byte b, byte g, byte r, byte a = 255)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int idx = y * Stride + x * 4;
        Pixels[idx] = b;
        Pixels[idx + 1] = g;
        Pixels[idx + 2] = r;
        Pixels[idx + 3] = a;
    }

    public void EnsureOpaqueAlpha()
    {
        for (int i = 3; i < Pixels.Length; i += 4)
            Pixels[i] = 255;
    }
}
