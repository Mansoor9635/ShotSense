using System.Runtime.InteropServices;
using System.Text;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;
using Xunit;

namespace ShotSense.Core.Tests;

public class SpringSolverTests
{
    [Fact]
    public void FloatingToolbarSpring_ExhibitsSubtleOvershootAndSettles()
    {
        var spring = new SpringSolver(0, SpringConfig.FloatingToolbar);
        spring.SetTarget(100);

        double peak = 0;
        for (int i = 0; i < 180; i++)
        {
            double v = spring.Step(1.0 / 60.0);
            if (v > peak) peak = v;
        }

        Assert.True(peak > 100.5, $"Expected underdamped overshoot > 100.5, got {peak:F2}");
        Assert.Equal(100.0, spring.Value, 2);
        Assert.True(spring.IsSettled);
    }

    [Fact]
    public void GentleSpring_CriticallyDampedMinimalOvershoot()
    {
        var spring = new SpringSolver(0, SpringConfig.Gentle);
        spring.SetTarget(1.0);

        double peak = 0;
        for (int i = 0; i < 180; i++)
            peak = Math.Max(peak, spring.Step(1.0 / 60.0));

        Assert.True(peak <= 1.015, $"Expected critically damped peak <= 1.015, got {peak:F4}");
        Assert.True(spring.IsSettled);
    }

    [Fact]
    public void MidFlightRetarget_PreservesVelocity()
    {
        var spring = new SpringSolver(0, SpringConfig.FloatingToolbar);
        spring.SetTarget(100);
        for (int i = 0; i < 6; i++)
            spring.Step(1.0 / 60.0);

        double velocityBefore = spring.Velocity;
        Assert.True(velocityBefore > 50);

        spring.SetTarget(200);
        Assert.Equal(velocityBefore, spring.Velocity, 6);
    }
}

public class PixelEffectsTests
{
    [Fact]
    public void GaussianBlur_ReducesHighFrequencyCheckerboardVariance()
    {
        var src = new CaptureFrame(64, 64);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                byte c = ((x + y) & 1) == 0 ? (byte)255 : (byte)0;
                src.SetPixel(x, y, c, c, c);
            }

        var blurred = PixelEffects.ApplyGaussianBlur(src, 12);
        Assert.Equal(64, blurred.Width);
        Assert.Equal(64, blurred.Height);

        // Center pixel should be blended strongly toward mid-gray (~127)
        var center = blurred.GetPixel(32, 32);
        Assert.InRange(center.R, 110, 145);
    }

    [Fact]
    public void Pixelate_ProducesUniformBlocks()
    {
        var src = new CaptureFrame(32, 32);
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                src.SetPixel(x, y, (byte)(x * 7), (byte)(y * 7), 100);

        var mosaic = PixelEffects.ApplyPixelate(src, 8);
        var p0 = mosaic.GetPixel(0, 0);
        var p1 = mosaic.GetPixel(7, 7);
        var nextBlock = mosaic.GetPixel(8, 0);

        Assert.Equal(p0, p1);
        Assert.NotEqual(p0.B, nextBlock.B);
    }

    [Fact]
    public void ColorInfo_ConversionsAndContrastRatioAreAccurate()
    {
        var white = new ColorInfo(255, 255, 255);
        var black = new ColorInfo(0, 0, 0);
        Assert.Equal("#FFFFFF", white.Hex);
        Assert.Equal(21.0, white.ContrastRatio(black), 1);

        var cyan = new ColorInfo(56, 189, 248);
        Assert.Equal("#38BDF8", cyan.Hex);
        Assert.Equal("rgb(56, 189, 248)", cyan.Rgb);
        var (h, s, l) = cyan.ToHsl();
        Assert.InRange(h, 195, 202);
        Assert.InRange(s, 88, 98);
        Assert.InRange(l, 55, 65);
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(1919, 1079, 1, 1)]
    [InlineData(13, 27, 17, 13)]
    [InlineData(400, 300, 320, 240)]
    [InlineData(0, 0, 1920, 1080)]
    public void CaptureFrame_CropIsBitExactAcrossAnyRegionSize(int x, int y, int w, int h)
    {
        var full = new CaptureFrame(1920, 1080);
        for (int py = 0; py < 1080; py++)
        {
            int row = py * full.Stride;
            for (int px = 0; px < 1920; px++)
            {
                int i = row + px * 4;
                full.Pixels[i] = (byte)(px & 0xFF);
                full.Pixels[i + 1] = (byte)(py & 0xFF);
                full.Pixels[i + 2] = (byte)((px * 3 + py * 7) & 0xFF);
                full.Pixels[i + 3] = 255;
            }
        }

        var crop = full.Crop(x, y, w, h);
        Assert.Equal(w, crop.Width);
        Assert.Equal(h, crop.Height);

        for (int cy = 0; cy < h; cy++)
        {
            for (int cx = 0; cx < w; cx++)
            {
                Assert.Equal(full.GetPixel(x + cx, y + cy), crop.GetPixel(cx, cy));
            }
        }
    }
}

public class ScrollStitcherTests
{
    [Fact]
    public void ScrollStitcher_RecoversExactOffsetsAndRejectsDuplicates()
    {
        // Generate a tall synthetic webpage canvas (width 280, height 720) with rich horizontal bands
        var fullPage = BuildSyntheticDocument(280, 720);

        var frame1 = fullPage.Crop(0, 0, 280, 300);
        var frame2 = fullPage.Crop(0, 120, 280, 300); // scrolled down 120 px
        var frame3 = fullPage.Crop(0, 240, 280, 300); // scrolled down another 120 px

        var stitcher = new ScrollStitcher(frame1);

        // Duplicate frame must NOT append
        var dup = stitcher.TryAppend(frame1.Clone());
        Assert.False(dup.Appended);
        Assert.Equal(300, stitcher.Height);

        var r2 = stitcher.TryAppend(frame2);
        Assert.True(r2.Appended);
        Assert.InRange(r2.DetectedOffsetY, 118, 122);

        var r3 = stitcher.TryAppend(frame3);
        Assert.True(r3.Appended);
        Assert.InRange(r3.DetectedOffsetY, 118, 122);

        var merged = stitcher.BuildResult();
        Assert.Equal(280, merged.Width);
        Assert.InRange(merged.Height, 536, 544); // ~540 px total
        Assert.Equal(3, stitcher.FrameCount);
    }

    [Fact]
    public void ScrollStitcher_IgnoresStickyTopHeader()
    {
        var body = BuildSyntheticDocument(280, 640);
        CaptureFrame CompositeWithStickyHeader(int scrollY)
        {
            var view = body.Crop(0, scrollY, 280, 280);
            // Fixed 36px dark navbar across top of every frame
            for (int y = 0; y < 36; y++)
                for (int x = 0; x < 280; x++)
                    view.SetPixel(x, y, 42, 24, 15);
            return view;
        }

        var stitcher = new ScrollStitcher(CompositeWithStickyHeader(0));
        var res = stitcher.TryAppend(CompositeWithStickyHeader(100));

        Assert.True(res.Appended);
        Assert.InRange(res.DetectedOffsetY, 97, 103);
    }

    private static CaptureFrame BuildSyntheticDocument(int width, int height)
    {
        var rng = new Random(42);
        var frame = new CaptureFrame(width, height);
        for (int y = 0; y < height; y++)
        {
            int band = y / 18;
            byte baseR = (byte)((band * 37 + 30) % 210 + 25);
            byte baseG = (byte)((band * 61 + 50) % 200 + 30);
            byte baseB = (byte)((band * 97 + 70) % 200 + 30);

            for (int x = 0; x < width; x++)
            {
                bool isBlock = (x % 44 < 28) && (y % 18 >= 4 && y % 18 <= 12);
                byte noise = (byte)(rng.Next(0, 12));
                if (isBlock && ((x / 44 + band) % 2 == 0))
                    frame.SetPixel(x, y, (byte)Math.Min(255, baseB + noise), (byte)Math.Min(255, baseG + noise), (byte)Math.Min(255, baseR + noise));
                else
                    frame.SetPixel(x, y, (byte)(240 - noise), (byte)(242 - noise), (byte)(245 - noise));
            }
        }
        return frame;
    }
}

public class MediaEncodersTests
{
    [Fact]
    public void GifEncoder_ProducesValidAnimatedGif89aWithNetscapeLoop()
    {
        var f1 = new CaptureFrame(120, 80);
        var f2 = new CaptureFrame(120, 80);
        var f3 = new CaptureFrame(120, 80);

        for (int y = 0; y < 80; y++)
            for (int x = 0; x < 120; x++)
            {
                f1.SetPixel(x, y, 30, 20, 15);
                f2.SetPixel(x, y, (byte)(x < 50 ? 248 : 30), (byte)(x < 50 ? 189 : 20), (byte)(x < 50 ? 56 : 15));
                f3.SetPixel(x, y, (byte)(x < 100 ? 129 : 30), (byte)(x < 100 ? 185 : 20), (byte)(x < 100 ? 16 : 15));
            }

        using var ms = new MemoryStream();
        GifEncoder.Encode(ms, [new(f1, 10), new(f2, 10), new(f3, 10)], loopForever: true, enableDithering: true);
        byte[] data = ms.ToArray();

        Assert.True(data.Length > 100);
        Assert.Equal("GIF89a", Encoding.ASCII.GetString(data, 0, 6));
        Assert.Equal(0x3B, data[^1]); // GIF trailer
        Assert.Contains("NETSCAPE2.0", Encoding.ASCII.GetString(data));
    }

    [Fact]
    public void Mp4Recorder_EncodesValidH264Mp4ViaMediaFoundation()
    {
        string tempMp4 = Path.Combine(Path.GetTempPath(), $"shotsense_test_{Guid.NewGuid():N}.mp4");
        try
        {
            using (var recorder = new Mp4Recorder(tempMp4, 320, 240, fps: 15, bitrateKbps: 1500))
            {
                for (int i = 0; i < 12; i++)
                {
                    var fr = new CaptureFrame(320, 240);
                    for (int y = 0; y < 240; y++)
                        for (int x = 0; x < 320; x++)
                        {
                            bool insideBox = x >= i * 18 && x < i * 18 + 70 && y >= 80 && y < 160;
                            fr.SetPixel(x, y, insideBox ? (byte)248 : (byte)24, insideBox ? (byte)189 : (byte)18, insideBox ? (byte)56 : (byte)14);
                        }
                    recorder.WriteFrame(fr);
                }
                recorder.FinalizeRecording();
            }

            Assert.True(File.Exists(tempMp4));
            byte[] header = new byte[16];
            using (var fs = File.OpenRead(tempMp4))
            {
                int read = fs.Read(header, 0, header.Length);
                Assert.True(read >= 12);
                Assert.True(fs.Length > 1024, $"Expected encoded MP4 > 1KB, got {fs.Length}");
            }
            Assert.Equal("ftyp", Encoding.ASCII.GetString(header, 4, 4));
        }
        finally
        {
            if (File.Exists(tempMp4)) File.Delete(tempMp4);
        }
    }
}

public class OcrAndSettingsTests
{
    [Fact]
    public async Task OcrService_RecognizesRenderedEnglishText()
    {
        var langs = OcrService.GetAvailableLanguages();
        Assert.NotEmpty(langs);

        // Render crisp high-contrast black text on white background via Win32 GDI DIB
        var frame = RenderTextWithGdi("ShotSense OCR 2026", 520, 120);
        var result = await OcrService.RecognizeAsync(frame);

        Assert.Contains("ShotSense", result.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OCR", result.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(result.Lines);
    }

    [Fact]
    public void AppSettings_JsonRoundTripAndRecentColors()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_settings_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new AppSettings
            {
                Mp4Fps = 60,
                GifFps = 15,
                EnableGifDithering = true
            };
            settings.RememberColor("#12ab34");
            settings.Save(tempJson);

            var reloaded = AppSettings.Load(tempJson);
            Assert.Equal(60, reloaded.Mp4Fps);
            Assert.Equal(15, reloaded.GifFps);
            Assert.True(reloaded.EnableGifDithering);
            Assert.Equal("#12AB34", reloaded.RecentColors[0]);
            Assert.Equal("Ctrl+Shift+S", reloaded.GetHotkey("Region"));
            Assert.Equal("Ctrl+Alt+P", reloaded.GetHotkey("TogglePinClickThrough"));
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void DisplayTopology_ParsesHotkeysAndClampsNegativeCoordinates()
    {
        Assert.True(DisplayTopology.TryParseHotkey("Ctrl+Shift+S", out uint mods, out uint vk));
        Assert.True((mods & Win32Native.MOD_CONTROL) != 0);
        Assert.True((mods & Win32Native.MOD_SHIFT) != 0);
        Assert.Equal((uint)'S', vk);

        Assert.True(DisplayTopology.TryParseHotkey("Ctrl+Alt+P", out uint m2, out uint vk2));
        Assert.True((m2 & Win32Native.MOD_ALT) != 0);
        Assert.Equal((uint)'P', vk2);

        // Secondary monitor located left of primary (negative coordinates!)
        var leftMonitorWork = new Win32Native.RECT { Left = -1920, Top = 0, Right = 0, Bottom = 1040 };
        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(-2050, 990, 420, 80, leftMonitorWork, margin: 8);
        Assert.Equal(-1912, cx);
        Assert.Equal(952, cy);
    }

    private static CaptureFrame RenderTextWithGdi(string text, int width, int height)
    {
        nint screenDc = Win32Native.GetDC(0);
        nint memDc = Win32Native.CreateCompatibleDC(screenDc);
        var bmi = new Win32Native.BITMAPINFO
        {
            bmiHeader = new Win32Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32Native.BI_RGB
            }
        };
        nint dib = Win32Native.CreateDIBSection(memDc, ref bmi, Win32Native.DIB_RGB_COLORS, out nint bits, 0, 0);
        nint oldBmp = Win32Native.SelectObject(memDc, dib);
        nint whiteBrush = Win32Native.CreateSolidBrush(0x00FFFFFF);
        nint font = Win32Native.CreateFontW(-42, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        nint oldFont = Win32Native.SelectObject(memDc, font);
        try
        {
            var rect = new Win32Native.RECT { Left = 0, Top = 0, Right = width, Bottom = height };
            Win32Native.FillRect(memDc, ref rect, whiteBrush);
            Win32Native.SetTextColor(memDc, 0x00000000);
            Win32Native.SetBkMode(memDc, 1);
            var textRect = new Win32Native.RECT { Left = 20, Top = 30, Right = width - 10, Bottom = height - 10 };
            Win32Native.DrawTextW(memDc, text, text.Length, ref textRect, 0x20 | 0x04); // DT_SINGLELINE | DT_VCENTER
            Win32Native.GdiFlush();

            var frame = new CaptureFrame(width, height);
            Marshal.Copy(bits, frame.Pixels, 0, frame.Pixels.Length);
            frame.EnsureOpaqueAlpha();
            return frame;
        }
        finally
        {
            Win32Native.SelectObject(memDc, oldFont);
            Win32Native.DeleteObject(font);
            Win32Native.DeleteObject(whiteBrush);
            Win32Native.SelectObject(memDc, oldBmp);
            Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(0, screenDc);
        }
    }
}
