using System.Runtime.CompilerServices;

namespace ShotSense.Core.Capture;

/// <summary>
/// High-performance BGRA32 pixel buffer (4 bytes per pixel, top-down).
/// Optimized with unsafe pointer kernels, Catmull-Rom bicubic resampling for OCR/thumbnails,
/// bit-exact MemoryCopy cropping, and a precomputed FP16-to-sRGB HDR tone-mapping LUT.
/// </summary>
public sealed unsafe class CaptureFrame
{
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public byte[] Pixels { get; }
    public long TimestampTicks { get; }

    /// <summary>
    /// Precomputed 65,536-entry IEEE 754 binary16 (scRGB linear) -> sRGB 8-bit tone-mapped LUT.
    /// Converts HDR desktop frames (DXGI_FORMAT_R16G16B16A16_FLOAT) in O(1) per channel with zero MathF.Pow in hot loops.
    /// </summary>
    private static readonly Lazy<byte[]> HdrHalfToSrgbLut = new(BuildHdrHalfToSrgbLut);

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
        int len = Stride * Height;
        var copy = new byte[len];
        Buffer.BlockCopy(Pixels, 0, copy, 0, len);
        return new CaptureFrame(Width, Height, copy, TimestampTicks);
    }

    /// <summary>
    /// Bit-exact lossless rectangular crop via direct row MemoryCopy (zero resampling, zero rounding).
    /// </summary>
    public CaptureFrame Crop(int x, int y, int width, int height)
    {
        int sx = Math.Clamp(x, 0, Width - 1);
        int sy = Math.Clamp(y, 0, Height - 1);
        int cw = Math.Clamp(width, 1, Width - sx);
        int ch = Math.Clamp(height, 1, Height - sy);

        var dest = new CaptureFrame(cw, ch, timestampTicks: TimestampTicks);
        long rowBytes = (long)cw * 4;
        fixed (byte* srcBase = Pixels)
        fixed (byte* dstBase = dest.Pixels)
        {
            byte* s = srcBase + (long)sy * Stride + (long)sx * 4;
            byte* d = dstBase;
            for (int row = 0; row < ch; row++)
            {
                Buffer.MemoryCopy(s, d, rowBytes, rowBytes);
                s += Stride;
                d += dest.Stride;
            }
        }
        return dest;
    }

    /// <summary>
    /// Razor-sharp Catmull-Rom bicubic resampling (used only for OCR upscaling, thumbnails, and GIF downscaling;
    /// screenshots themselves are NEVER resampled).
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
        int w = Width;
        int h = Height;
        int srcStride = Stride;
        int dstStride = dst.Stride;

        // Precompute horizontal tap indices & Catmull-Rom weights once per column (huge speedup!)
        int[] xs = new int[targetWidth * 4];
        float[] wx = new float[targetWidth * 4];
        for (int tx = 0; tx < targetWidth; tx++)
        {
            float fx = (tx + 0.5f) * scaleX - 0.5f;
            int ix = (int)MathF.Floor(fx);
            float t = fx - ix;
            int b = tx * 4;
            xs[b] = Math.Clamp(ix - 1, 0, w - 1) * 4;
            xs[b + 1] = Math.Clamp(ix, 0, w - 1) * 4;
            xs[b + 2] = Math.Clamp(ix + 1, 0, w - 1) * 4;
            xs[b + 3] = Math.Clamp(ix + 2, 0, w - 1) * 4;
            ComputeCatmullRomWeights(t, out wx[b], out wx[b + 1], out wx[b + 2], out wx[b + 3]);
        }

        fixed (byte* srcPtr = Pixels)
        fixed (byte* dstPtr = dst.Pixels)
        {
            nint srcAddr = (nint)srcPtr;
            nint dstAddr = (nint)dstPtr;

            void ProcessRow(int ty)
            {
                byte* sp = (byte*)srcAddr;
                byte* dp = (byte*)dstAddr;

                float fy = (ty + 0.5f) * scaleY - 0.5f;
                int iy = (int)MathF.Floor(fy);
                float ft = fy - iy;
                ComputeCatmullRomWeights(ft, out float wy0, out float wy1, out float wy2, out float wy3);

                byte* r0 = sp + (long)Math.Clamp(iy - 1, 0, h - 1) * srcStride;
                byte* r1 = sp + (long)Math.Clamp(iy, 0, h - 1) * srcStride;
                byte* r2 = sp + (long)Math.Clamp(iy + 1, 0, h - 1) * srcStride;
                byte* r3 = sp + (long)Math.Clamp(iy + 2, 0, h - 1) * srcStride;
                byte* dRow = dp + (long)ty * dstStride;

                for (int tx = 0; tx < targetWidth; tx++)
                {
                    int b = tx * 4;
                    int x0 = xs[b], x1 = xs[b + 1], x2 = xs[b + 2], x3 = xs[b + 3];
                    float wx0 = wx[b], wx1 = wx[b + 1], wx2 = wx[b + 2], wx3 = wx[b + 3];

                    for (int ch = 0; ch < 4; ch++)
                    {
                        float v0 = r0[x0 + ch] * wx0 + r0[x1 + ch] * wx1 + r0[x2 + ch] * wx2 + r0[x3 + ch] * wx3;
                        float v1 = r1[x0 + ch] * wx0 + r1[x1 + ch] * wx1 + r1[x2 + ch] * wx2 + r1[x3 + ch] * wx3;
                        float v2 = r2[x0 + ch] * wx0 + r2[x1 + ch] * wx1 + r2[x2 + ch] * wx2 + r2[x3 + ch] * wx3;
                        float v3 = r3[x0 + ch] * wx0 + r3[x1 + ch] * wx1 + r3[x2 + ch] * wx2 + r3[x3 + ch] * wx3;
                        float v = v0 * wy0 + v1 * wy1 + v2 * wy2 + v3 * wy3;
                        dRow[b + ch] = (byte)Math.Clamp((int)(v + 0.5f), 0, 255);
                    }
                }
            }

            if ((long)targetWidth * targetHeight >= 262_144)
                Parallel.For(0, targetHeight, ProcessRow);
            else
                for (int ty = 0; ty < targetHeight; ty++) ProcessRow(ty);
        }
        return dst;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ComputeCatmullRomWeights(float t, out float w0, out float w1, out float w2, out float w3)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        w0 = 0.5f * (-t + 2f * t2 - t3);
        w1 = 0.5f * (2f - 5f * t2 + 3f * t3);
        w2 = 0.5f * (t + 4f * t2 - 3f * t3);
        w3 = 0.5f * (-t2 + t3);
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

    /// <summary>
    /// Fast unsafe alpha-channel opaque fill (sets MSB of every 32-bit BGRA pixel with zero bounds checks).
    /// </summary>
    public void EnsureOpaqueAlpha()
    {
        int pixelCount = Width * Height;
        fixed (byte* p = Pixels)
        {
            uint* u = (uint*)p;
            const uint alphaMask = 0xFF000000u;
            int i = 0;
            int unrolled = pixelCount & ~3;
            for (; i < unrolled; i += 4)
            {
                u[i] |= alphaMask;
                u[i + 1] |= alphaMask;
                u[i + 2] |= alphaMask;
                u[i + 3] |= alphaMask;
            }
            for (; i < pixelCount; i++)
                u[i] |= alphaMask;
        }
    }

    /// <summary>
    /// Fast check returning true only when every RGB pixel in the frame is exact (0, 0, 0).
    /// Samples ~400 evenly spaced pixels first (O(1) ~0.005ms) and confirms with a full scan only if all samples are zero.
    /// Used to catch unrendered/reset DXGI or CAPTUREBLT black frames without slowing down normal captures.
    /// </summary>
    public bool IsAllBlack()
    {
        int len = Stride * Height;
        if (len < 4) return true;

        int pixelCount = Width * Height;
        int stridePx = Math.Max(1, pixelCount / 400);
        fixed (byte* p = Pixels)
        {
            uint* u = (uint*)p;
            for (int i = 0; i < pixelCount; i += stridePx)
            {
                if ((u[i] & 0x00FFFFFFu) != 0)
                    return false;
            }
            for (int i = 0; i < pixelCount; i++)
            {
                if ((u[i] & 0x00FFFFFFu) != 0)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Converts a single IEEE 754 binary16 scRGB linear value to tone-mapped sRGB 8-bit using the cached LUT.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte HalfLinearToSrgbByte(ushort halfBits) => HdrHalfToSrgbLut.Value[halfBits];

    /// <summary>
    /// Tone-maps an entire row of HDR DXGI_FORMAT_R16G16B16A16_FLOAT (scRGB linear RGBA FP16) into crisp BGRA32 sRGB.
    /// </summary>
    public static void ConvertHdrFp16RowToBgra8(ushort* srcRgbaHalf, byte* dstBgra, int pixelCount)
    {
        byte[] lut = HdrHalfToSrgbLut.Value;
        fixed (byte* lutPtr = lut)
        {
            for (int x = 0; x < pixelCount; x++)
            {
                ushort rHalf = srcRgbaHalf[0];
                ushort gHalf = srcRgbaHalf[1];
                ushort bHalf = srcRgbaHalf[2];
                dstBgra[0] = lutPtr[bHalf]; // B
                dstBgra[1] = lutPtr[gHalf]; // G
                dstBgra[2] = lutPtr[rHalf]; // R
                dstBgra[3] = 255;           // A
                srcRgbaHalf += 4;
                dstBgra += 4;
            }
        }
    }

    private static byte[] BuildHdrHalfToSrgbLut()
    {
        var lut = new byte[65536];
        for (int bits = 0; bits < 65536; bits++)
        {
            float linear = (float)BitConverter.UInt16BitsToHalf((ushort)bits);
            if (!float.IsFinite(linear) || linear <= 0f)
            {
                lut[bits] = 0;
                continue;
            }
            // Preserve crisp SDR [0..1.0] 1:1 so #FFFFFF desktop white stays exact 255 (never greyed out).
            // Extended HDR values > 1.0 clamp to sRGB peak (255); output is tone-mapped SDR sRGB, not native HDR.
            float mapped = linear <= 1.0f ? linear : 1.0f;
            float srgb = mapped <= 0.0031308f
                ? mapped * 12.92f
                : 1.055f * MathF.Pow(mapped, 1.0f / 2.4f) - 0.055f;
            lut[bits] = (byte)Math.Clamp((int)(srgb * 255.0f + 0.5f), 0, 255);
        }
        return lut;
    }
}
