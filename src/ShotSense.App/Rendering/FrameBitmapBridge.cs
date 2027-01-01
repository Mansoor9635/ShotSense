using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.Core.Capture;

namespace ShotSense.App.Rendering;

public static class FrameBitmapBridge
{
    public static BitmapSource ToBitmapSource(CaptureFrame frame, double dpiX = 96.0, double dpiY = 96.0)
    {
        var wb = new WriteableBitmap(
            frame.Width,
            frame.Height,
            dpiX > 0 ? dpiX : 96.0,
            dpiY > 0 ? dpiY : 96.0,
            PixelFormats.Bgra32,
            null);
        wb.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Stride, 0);
        wb.Freeze();
        return wb;
    }

    public static CaptureFrame FromBitmapSource(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int w = bgra.PixelWidth;
        int h = bgra.PixelHeight;
        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        return new CaptureFrame(w, h, pixels);
    }

    public static void SavePng(BitmapSource bitmap, string filePath)
    {
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        SaveAtomic(encoder, filePath);
    }

    public static void SaveJpeg(BitmapSource bitmap, string filePath, int quality = 100)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 50, 100) };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        SaveAtomic(encoder, filePath);
    }

    public static void SaveBmpLossless(BitmapSource bitmap, string filePath)
    {
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        SaveAtomic(encoder, filePath);
    }

    public static void SaveTiffLossless(BitmapSource bitmap, string filePath)
    {
        var encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.None };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        SaveAtomic(encoder, filePath);
    }

    private static void SaveAtomic(BitmapEncoder encoder, string filePath)
    {
        string full = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string tmp = full + ".shotsense-tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                encoder.Save(fs);
            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    public static void SaveBitmap(BitmapSource bitmap, string filePath, int jpegQuality = 100)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".jpg" || ext == ".jpeg")
            SaveJpeg(bitmap, filePath, quality: jpegQuality);
        else if (ext == ".tif" || ext == ".tiff")
            SaveTiffLossless(bitmap, filePath);
        else if (ext == ".bmp")
            SaveBmpLossless(bitmap, filePath);
        else
            SavePng(bitmap, filePath);
    }

    public static BitmapSource RetagDpi(BitmapSource source, double dpiX, double dpiY)
    {
        if (dpiX <= 0 || dpiY <= 0 || (Math.Abs(source.DpiX - dpiX) < 0.5 && Math.Abs(source.DpiY - dpiY) < 0.5))
            return source;
        int w = source.PixelWidth;
        int h = source.PixelHeight;
        int stride = w * 4;
        var bgra = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);
        var wb = new WriteableBitmap(w, h, dpiX, dpiY, bgra.Format, null);
        wb.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
        wb.Freeze();
        return wb;
    }

    /// <summary>
    /// Places both lossless BitmapSource (DIB) and a raw uncompressed-loss PNG stream on the clipboard
    /// so every target app (browsers, Discord, Slack, Figma, Word, Paint) receives maximum native-resolution quality.
    /// </summary>
    public static bool TryCopyToClipboard(BitmapSource bitmap, out string? error, int retries = 3)
    {
        error = null;
        for (int attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                CopyToClipboard(bitmap);
                return true;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
            {
                error = ex.Message;
                if (attempt + 1 < retries)
                    System.Threading.Thread.Sleep(20 * (attempt + 1));
            }
        }
        ShotSense.Core.Diagnostics.AppLogger.Warn("Clipboard", $"Image copy failed after {retries} attempts: {error}");
        return false;
    }

    public static bool TryCopyText(string text, int retries = 3)
    {
        if (text is null) return false;
        for (int attempt = 0; attempt < retries; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
            {
                if (attempt + 1 < retries)
                    System.Threading.Thread.Sleep(20 * (attempt + 1));
            }
        }
        ShotSense.Core.Diagnostics.AppLogger.Warn("Clipboard", "Text copy failed: clipboard locked by another application.");
        return false;
    }

    public static void CopyToClipboard(BitmapSource bitmap)
    {
        var data = new System.Windows.DataObject();
        data.SetImage(bitmap);

        var pngEncoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        pngEncoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var pngStream = new MemoryStream();
        pngEncoder.Save(pngStream);
        data.SetData("PNG", new MemoryStream(pngStream.ToArray()), autoConvert: false);

        System.Windows.Clipboard.SetDataObject(data, copy: true);
    }

    /// <summary>
    /// Renders a WPF Visual at exact target native pixel dimensions (1:1 DIP-to-pixel during render)
    /// and stamps target DPI metadata without resampling a single pixel.
    /// </summary>
    public static BitmapSource RenderVisual(Visual visual, int pixelWidth, int pixelHeight, double targetDpiX = 96.0, double targetDpiY = 96.0)
    {
        int w = Math.Max(1, pixelWidth);
        int h = Math.Max(1, pixelHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        if (Math.Abs(targetDpiX - 96.0) < 0.5 && Math.Abs(targetDpiY - 96.0) < 0.5)
        {
            rtb.Freeze();
            return rtb;
        }

        // Preserve 100% identical physical pixels while tagging true monitor DPI metadata
        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        rtb.CopyPixels(pixels, stride, 0);
        var tagged = new WriteableBitmap(w, h, targetDpiX, targetDpiY, PixelFormats.Pbgra32, null);
        tagged.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
        tagged.Freeze();
        return tagged;
    }

    /// <summary>
    /// Loads an external image file off-lock while preserving original pixel dimensions, alpha, and applying
    /// EXIF orientation metadata (values 2–8) for display only without modifying the file on disk.
    /// </summary>
    public static BitmapSource? LoadImagePreservingFidelity(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;

            BitmapFrame frame = decoder.Frames[0];
            BitmapSource result = frame;

            // Read EXIF orientation tag (0x0112) when present (JPEG / TIFF)
            if (frame.Metadata is BitmapMetadata meta)
            {
                object? orientObj = null;
                try { orientObj = meta.GetQuery("System.Photo.Orientation"); } catch { }
                ushort orientation = orientObj is ushort u ? u : (orientObj is short s ? (ushort)s : (ushort)1);
                Transform? transform = orientation switch
                {
                    2 => new ScaleTransform(-1, 1),
                    3 => new RotateTransform(180),
                    4 => new ScaleTransform(1, -1),
                    5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
                    6 => new RotateTransform(90),
                    7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
                    8 => new RotateTransform(270),
                    _ => null
                };
                if (transform is not null)
                {
                    var oriented = new TransformedBitmap(frame, transform);
                    oriented.Freeze();
                    result = oriented;
                }
            }

            if (result.CanFreeze && !result.IsFrozen)
                result.Freeze();
            return result;
        }
        catch
        {
            return null;
        }
    }

    public static System.Windows.Media.Color ParseHexColor(string hex, System.Windows.Media.Color fallback)
    {
        try
        {
            return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return fallback;
        }
    }

    public static System.Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/ShotSense.ico"));
            if (streamInfo?.Stream is not null)
                return new System.Drawing.Icon(streamInfo.Stream);
        }
        catch
        {
            // Fallback below
        }
        return System.Drawing.SystemIcons.Application;
    }
}
