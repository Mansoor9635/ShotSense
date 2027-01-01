using System.Runtime.InteropServices;
using System.Text;
using ShotSense.Core.Capture;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Effects;
using ShotSense.Core.Library;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;
using ShotSense.Core.Updates;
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
            Assert.Equal("Ctrl+Alt+Shift+S", reloaded.GetHotkey("Region"));
            Assert.Equal("Ctrl+Alt+Shift+P", reloaded.GetHotkey("TogglePinClickThrough"));
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void AppSettings_MigratesLegacyCollidingHotkeysAutomatically()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_migrate_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempJson, """
                {
                  "Hotkeys": {
                    "Region": "Ctrl+Shift+S",
                    "Window": "Ctrl+Alt+Shift+K"
                  }
                }
                """);
            var loaded = AppSettings.Load(tempJson);
            // Exact legacy colliding default migrates cleanly
            Assert.Equal("Ctrl+Alt+Shift+S", loaded.GetHotkey("Region"));
            // User-customized binding stays untouched!
            Assert.Equal("Ctrl+Alt+Shift+K", loaded.GetHotkey("Window"));
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void DisplayTopology_ParsesHotkeysAndClampsNegativeCoordinates()
    {
        Assert.True(DisplayTopology.TryParseHotkey("Ctrl+Alt+Shift+S", out uint mods, out uint vk));
        Assert.True((mods & Win32Native.MOD_CONTROL) != 0);
        Assert.True((mods & Win32Native.MOD_ALT) != 0);
        Assert.True((mods & Win32Native.MOD_SHIFT) != 0);
        Assert.Equal((uint)'S', vk);

        // Verify all 11 default hotkeys (incl. QuickMenu) are unique & valid Win32 chords
        var defaults = AppSettings.CreateDefaultHotkeys();
        Assert.Equal(11, defaults.Count);
        Assert.Equal(11, defaults.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("Ctrl+Alt+Shift+Q", defaults["QuickMenu"]);
        foreach (var (_, chord) in defaults)
            Assert.True(DisplayTopology.TryParseHotkey(chord, out _, out _), $"Invalid chord: {chord}");

        // Secondary monitor located left of primary (negative coordinates!)
        var leftMonitorWork = new Win32Native.RECT { Left = -1920, Top = 0, Right = 0, Bottom = 1040 };
        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(-2050, 990, 420, 80, leftMonitorWork, margin: 8);
        Assert.Equal(-1912, cx);
        Assert.Equal(952, cy);
    }

    [Fact]
    public void CaptureFrame_HdrFp16LutAndBicubicResizeWorkCleanly()
    {
        // FP16: 0.0 -> 0, 1.0 -> 255, 2.5 (HDR peak) -> 255 clamped, NaN -> 0
        Assert.Equal(0, CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)0.0f)));
        Assert.Equal(255, CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)1.0f)));
        Assert.Equal(255, CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)2.5f)));
        Assert.Equal(0, CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits(Half.NaN)));

        // Uniform solid color survives Catmull-Rom bicubic resize identically
        var solid = new CaptureFrame(40, 30);
        for (int y = 0; y < 30; y++)
            for (int x = 0; x < 40; x++)
                solid.SetPixel(x, y, 192, 103, 0, 255);
        var upscaled = solid.Resize(120, 90);
        Assert.Equal(120, upscaled.Width);
        Assert.Equal(90, upscaled.Height);
        Assert.Equal((byte)192, upscaled.GetPixel(60, 45).B);
        Assert.Equal((byte)103, upscaled.GetPixel(60, 45).G);
        Assert.Equal((byte)0, upscaled.GetPixel(60, 45).R);

        // SIMD EnsureOpaqueAlpha sets alpha=255 on every pixel incl. odd tail
        var alphaTest = new CaptureFrame(7, 3);
        alphaTest.SetPixel(6, 2, 12, 34, 56, 0);
        alphaTest.EnsureOpaqueAlpha();
        Assert.Equal((byte)255, alphaTest.GetPixel(6, 2).A);
        Assert.Equal((byte)12, alphaTest.GetPixel(6, 2).B);
    }

    [Fact]
    public void UpdateService_SemVerAndReleaseAssetParsing()
    {
        Assert.True(UpdateService.IsNewerVersion("v1.0.1", "1.0.0"));
        Assert.True(UpdateService.IsNewerVersion("2.0.0", "1.9.9"));
        Assert.False(UpdateService.IsNewerVersion("1.0.0", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("0.9.5", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("1.0.1-beta", "1.0.1"));

        string sampleJson = """
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/Mansoor9635/ShotSense/releases/tag/v1.1.0",
              "body": "Faster capture.\nSHA256: abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
              "assets": [
                { "name": "notes.txt", "browser_download_url": "https://example.com/notes.txt", "size": 100 },
                { "name": "ShotSense-Setup-1.1.0.exe", "browser_download_url": "https://example.com/ShotSense-Setup-1.1.0.exe", "size": 73000000 }
              ]
            }
            """;

        var rel = UpdateService.ParseLatestReleaseJson(sampleJson, "1.0.0", out bool isNewer);
        Assert.True(isNewer);
        Assert.NotNull(rel);
        Assert.Equal("1.1.0", rel!.NormalizedVersion);
        Assert.Equal("ShotSense-Setup-1.1.0.exe", rel.InstallerAssetName);
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", rel.ExpectedSha256);
    }

    [Fact]
    public void ScrollStitcher_TenFrameStressTestUsesExactBounds()
    {
        var doc = new CaptureFrame(240, 1400);
        var rng = new Random(99);
        for (int y = 0; y < 1400; y++)
            for (int x = 0; x < 240; x++)
            {
                byte band = (byte)(((y / 20) * 53 + 20) % 200);
                bool bar = (x % 38 < 22) && (y % 20 is >= 5 and <= 13);
                doc.SetPixel(x, y, bar ? band : (byte)(240 - rng.Next(8)), bar ? (byte)(band ^ 0x5A) : (byte)242, bar ? (byte)(255 - band) : (byte)244);
            }

        var stitcher = new ScrollStitcher(doc.Crop(0, 0, 240, 260));
        for (int step = 1; step <= 9; step++)
        {
            var r = stitcher.TryAppend(doc.Crop(0, step * 100, 240, 260));
            Assert.True(r.Appended, $"Step {step} failed to append");
        }
        var merged = stitcher.BuildResult();
        Assert.Equal(240, merged.Width);
        Assert.InRange(merged.Height, 1140, 1180);
        Assert.Equal(10, stitcher.FrameCount);
    }

    [Fact]
    public void WindowEnumerator_EnumeratesWithoutCrashing()
    {
        var list = WindowEnumerator.EnumerateVisibleWindows();
        Assert.NotNull(list);
    }

    [Fact]
    public void PixelEffects_EdgeSnappingLocatesSharpVerticalBoundary()
    {
        var f = new CaptureFrame(100, 40);
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 100; x++)
            {
                byte c = x < 50 ? (byte)0 : (byte)255;
                f.SetPixel(x, y, c, c, c);
            }
        int snapped = PixelEffects.FindNearestEdgeX(f, 44, 20, maxSearchRadius: 20, threshold: 20);
        Assert.InRange(snapped, 49, 51);
    }

    [Fact]
    public void CaptureRecoveryStore_SavesAndReloadsLastFrame()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shotsense_recovery_{Guid.NewGuid():N}");
        try
        {
            var fr = new CaptureFrame(32, 24);
            fr.SetPixel(5, 7, 11, 22, 33, 255);
            CaptureRecoveryStore.SaveSync(fr, "UnitTest", tempDir);
            Assert.True(CaptureRecoveryStore.HasRecoverableCaptureIn(tempDir));
            var loaded = CaptureRecoveryStore.TryLoadLast(tempDir);
            Assert.NotNull(loaded);
            Assert.Equal(32, loaded!.Value.Frame.Width);
            Assert.Equal(24, loaded.Value.Frame.Height);
            Assert.Equal((byte)11, loaded.Value.Frame.GetPixel(5, 7).B);
            Assert.Equal("UnitTest", loaded.Value.Meta.Label);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void QualityProfiles_DefaultsAreMaxAndLabelsAreHonest()
    {
        var s = new AppSettings();
        Assert.Equal("PngLossless", s.ImageQualityPreset);
        Assert.True(s.ActiveImageProfile.IsLossless);
        Assert.Equal("AutoMax", s.CaptureSourcePreset);
        Assert.Equal("Max", s.Mp4QualityPreset);
        Assert.Equal(60, s.Mp4Fps);
        Assert.Equal(50000, s.Mp4BitrateKbps);
        Assert.Equal("Max", s.GifQualityPreset);
        Assert.Equal(20, s.GifFps);
        Assert.Equal(0, s.GifMaxWidth); // native full width
        Assert.Equal("LosslessMax", s.ScrollQualityPreset);
        Assert.Equal(32767, s.ActiveScrollProfile.MaxHeight);
        Assert.Equal("Max", s.OcrQualityPreset);
        Assert.Equal("Blackout", s.DefaultBlurMode);
        Assert.Equal("Max", s.ThumbnailQualityPreset);

        // Ensure lossy formats are never falsely labeled lossless
        Assert.Contains("lossy", QualityProfiles.GetMp4("Max").DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("8-bit", QualityProfiles.GetGif("Max").DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.False(QualityProfiles.GetImage("Jpeg100").IsLossless);
        Assert.True(QualityProfiles.GetImage("PngLossless").IsLossless);
        Assert.True(QualityProfiles.GetImage("TiffUncompressed").IsLossless);
        Assert.True(QualityProfiles.GetImage("BmpUncompressed").IsLossless);
    }

    [Fact]
    public void GifEncoder_ExactLosslessModePreservesSubtleColorsAndOneLevelDelta()
    {
        // Frame 1 has 8 distinct subtle shades differing by only 1-2 RGB levels (previously merged by depth-6 & tol-3!)
        var f1 = new CaptureFrame(40, 20);
        var f2 = new CaptureFrame(40, 20);
        for (int y = 0; y < 20; y++)
            for (int x = 0; x < 40; x++)
            {
                byte v = (byte)(100 + (x / 5)); // 100..107
                f1.SetPixel(x, y, v, v, v, 255);
                f2.SetPixel(x, y, v, v, v, 255);
            }
        // Single 1-level change on frame 2 at pixel (10, 10): SetPixel takes (B, G, R, A)
        f2.SetPixel(10, 10, 103, 102, 102, 255);

        using var ms = new MemoryStream();
        GifEncoder.Encode(ms, [new(f1, 10), new(f2, 10)], loopForever: true, enableDithering: false, maxColors: 255, octreeDepth: 8, pixelTolerance: 0, fullSample: true);
        byte[] data = ms.ToArray();
        Assert.Equal("GIF89a", Encoding.ASCII.GetString(data, 0, 6));

        // Walk GIF89a blocks properly (skip Header + LSD + Extensions)
        static (int Left, int Top, int Width, int Height, HashSet<(byte R, byte G, byte B)> Colors, int NextOffset) ParseNextImage(byte[] buf, int pos)
        {
            while (pos < buf.Length)
            {
                byte tag = buf[pos++];
                if (tag == 0x21) // Extension
                {
                    pos++; // label
                    while (buf[pos] != 0) pos += buf[pos] + 1;
                    pos++; // block terminator
                }
                else if (tag == 0x2C) // Image Descriptor
                {
                    int left = BitConverter.ToUInt16(buf, pos);
                    int top = BitConverter.ToUInt16(buf, pos + 2);
                    int width = BitConverter.ToUInt16(buf, pos + 4);
                    int height = BitConverter.ToUInt16(buf, pos + 6);
                    byte packed = buf[pos + 8];
                    pos += 9;
                    var colors = new HashSet<(byte, byte, byte)>();
                    if ((packed & 0x80) != 0)
                    {
                        int tableSize = 1 << ((packed & 0x07) + 1);
                        for (int i = 0; i < tableSize; i++)
                            colors.Add((buf[pos + i * 3], buf[pos + i * 3 + 1], buf[pos + i * 3 + 2]));
                        pos += tableSize * 3;
                    }
                    pos++; // LZW min code size
                    while (buf[pos] != 0) pos += buf[pos] + 1;
                    pos++; // block terminator
                    return (left, top, width, height, colors, pos);
                }
                else break;
            }
            throw new InvalidOperationException("No GIF image descriptor found.");
        }

        // Start right after 6-byte header + 7-byte Logical Screen Descriptor
        var frame1Img = ParseNextImage(data, 13);
        Assert.Equal(40, frame1Img.Width);
        Assert.Equal(20, frame1Img.Height);
        for (byte v = 100; v <= 107; v++)
            Assert.Contains((v, v, v), frame1Img.Colors);

        // Verify frame 2 pinpointed the exact 1-level RGB delta at (10, 10) with exact color (R=102, G=102, B=103)!
        var frame2Img = ParseNextImage(data, frame1Img.NextOffset);
        Assert.Equal(10, frame2Img.Left);
        Assert.Equal(10, frame2Img.Top);
        Assert.Equal(1, frame2Img.Width);
        Assert.Equal(1, frame2Img.Height);
        Assert.Contains(((byte)102, (byte)102, (byte)103), frame2Img.Colors);
    }

    [Fact]
    public void Mp4Recorder_MaxProfileHighProfileAndCodecApiSucceed()
    {
        string tempMp4 = Path.Combine(Path.GetTempPath(), $"shotsense_max_{Guid.NewGuid():N}.mp4");
        try
        {
            var max = QualityProfiles.GetMp4("Max");
            using (var recorder = new Mp4Recorder(
                tempMp4, 320, 240,
                fps: max.Fps,
                bitrateKbps: max.BitrateKbps,
                codecQuality: max.CodecQuality,
                useHighProfile: max.UseHighProfile,
                useQualityRateControl: max.UseQualityRateControl,
                keyframeIntervalFrames: max.KeyframeIntervalFrames))
            {
                for (int i = 0; i < 10; i++)
                {
                    var fr = new CaptureFrame(320, 240);
                    for (int y = 0; y < 240; y++)
                        for (int x = 0; x < 320; x++)
                        {
                            bool inside = x >= i * 20 && x < i * 20 + 60 && y >= 70 && y < 170;
                            fr.SetPixel(x, y, inside ? (byte)255 : (byte)18, inside ? (byte)140 : (byte)20, inside ? (byte)40 : (byte)26);
                        }
                    recorder.WriteFrame(fr);
                }
                recorder.FinalizeRecording();
            }

            Assert.True(File.Exists(tempMp4));
            var info = new FileInfo(tempMp4);
            Assert.True(info.Length > 1024, $"Expected valid Max-profile MP4 > 1KB, got {info.Length}");
        }
        finally
        {
            if (File.Exists(tempMp4)) File.Delete(tempMp4);
        }
    }

    [Fact]
    public async Task OcrService_RespectsQualityModes()
    {
        var frame = RenderTextWithGdi("ShotSense 2026", 480, 120);
        var maxRes = await OcrService.RecognizeAsync(frame, null, OcrQualityMode.Max);
        var nativeRes = await OcrService.RecognizeAsync(frame, null, OcrQualityMode.Native);

        Assert.True(maxRes.ScaleFactor > 1.5, $"Expected Max OCR mode to upscale small text image, got {maxRes.ScaleFactor}");
        Assert.Equal(1.0, nativeRes.ScaleFactor, 2);
        Assert.Contains("ShotSense", maxRes.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ShotSense", nativeRes.FullText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppSettings_QualityPresetsRoundTripAndResetToMax()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_q_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                ImageQualityPreset = "TiffUncompressed",
                CaptureSourcePreset = "GdiBitBlt",
                Mp4QualityPreset = "Compact",
                Mp4Fps = 24,
                Mp4BitrateKbps = 4000,
                GifQualityPreset = "Balanced",
                GifFps = 12,
                GifMaxWidth = 1080,
                ScrollQualityPreset = "High",
                OcrQualityPreset = "Native",
                ThumbnailQualityPreset = "Balanced",
                PreserveDpiMetadata = true,
                DefaultBlurMode = "Pixelate"
            };
            s.NormalizeQualitySettings();
            s.Save(tempJson);

            var r = AppSettings.Load(tempJson);
            Assert.Equal("TiffUncompressed", r.ImageQualityPreset);
            Assert.Equal("tif", r.DefaultImageExtension);
            Assert.Equal("GdiBitBlt", r.CaptureSourcePreset);
            Assert.Equal("Compact", r.Mp4QualityPreset);
            Assert.Equal("Balanced", r.GifQualityPreset);
            Assert.Equal("High", r.ScrollQualityPreset);
            Assert.Equal("Native", r.OcrQualityPreset);
            Assert.Equal("Balanced", r.ThumbnailQualityPreset);
            Assert.True(r.PreserveDpiMetadata);
            Assert.Equal("Pixelate", r.DefaultBlurMode);

            r.SetAllQualityToMax();
            Assert.Equal("PngLossless", r.ImageQualityPreset);
            Assert.Equal("AutoMax", r.CaptureSourcePreset);
            Assert.Equal("Max", r.Mp4QualityPreset);
            Assert.Equal(50000, r.Mp4BitrateKbps);
            Assert.Equal("Max", r.GifQualityPreset);
            Assert.Equal(0, r.GifMaxWidth);
            Assert.Equal("LosslessMax", r.ScrollQualityPreset);
            Assert.Equal("Max", r.OcrQualityPreset);
            Assert.Equal("Max", r.ThumbnailQualityPreset);
            Assert.Equal("Blackout", r.DefaultBlurMode);
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void ColorPalettePresets_AllBuiltInAreValidAndHighContrast()
    {
        Assert.Equal("MidnightTeal", ColorPalettePresets.DefaultPresetId);
        Assert.Equal("#10B981", ColorPalettePresets.GetPreset("MidnightTeal").Dark.Accent);
        Assert.Equal("#05805D", ColorPalettePresets.GetPreset("MidnightTeal").Light.Accent);

        foreach (var preset in ColorPalettePresets.BuiltIn)
        {
            foreach (var palette in new[] { preset.Dark, preset.Light })
            {
                foreach (var (role, _) in ColorPalettePresets.EditableRoles)
                {
                    string hex = palette.GetValue(role);
                    Assert.True(ColorPalettePresets.TryParseRgb(hex, out _, out _, out _), $"{preset.Id}.{role} invalid hex: {hex}");
                }
                double textRatio = ColorPalettePresets.ContrastRatio(palette.TextPrimary, palette.Window);
                Assert.True(textRatio >= 7.0, $"{preset.Id} text/window contrast too low: {textRatio:F2}");

                string onAccent = ColorPalettePresets.PickReadableTextOn(palette.Accent);
                double accRatio = ColorPalettePresets.ContrastRatio(onAccent, palette.Accent);
                Assert.True(accRatio >= 4.5, $"{preset.Id} textOnAccent contrast too low: {accRatio:F2}");
            }
        }
    }

    [Fact]
    public void CustomColorPalette_RoundTripsViaAppSettingsAndNormalizesInvalidHex()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_palette_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                ColorPalettePreset = ColorPalettePresets.CustomPresetId,
                DefaultAnnotationColor = "#abcdef"
            };
            s.CustomPalette.Accent = "#ff6b00";
            s.CustomPalette.Window = "#101218";
            s.CustomPalette.Surface = "not-a-color"; // must normalize cleanly
            s.NormalizeQualitySettings();
            s.Save(tempJson);

            var r = AppSettings.Load(tempJson);
            Assert.Equal("Custom", r.ColorPalettePreset);
            Assert.Equal("#FF6B00", r.CustomPalette.Accent);
            Assert.Equal("#101218", r.CustomPalette.Window);
            Assert.True(ColorPalettePresets.TryParseRgb(r.CustomPalette.Surface, out _, out _, out _));
            Assert.Equal("#ABCDEF", r.DefaultAnnotationColor);

            // Computed properties must NOT bloat settings.json
            string json = File.ReadAllText(tempJson);
            Assert.DoesNotContain("ActiveImageProfile", json);
            Assert.DoesNotContain("DefaultImageExtension", json);

            // All 12 roles round-trip faithfully
            foreach (var (role, _) in ColorPalettePresets.EditableRoles)
                Assert.Equal(ColorPalettePresets.NormalizeHex(s.CustomPalette.GetValue(role)), r.CustomPalette.GetValue(role));
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void CaptureRecoveryStore_ClearRemovesBackup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shotsense_clear_{Guid.NewGuid():N}");
        try
        {
            var fr = new CaptureFrame(16, 16);
            CaptureRecoveryStore.SaveSync(fr, "ToClear", tempDir);
            Assert.True(CaptureRecoveryStore.HasRecoverableCaptureIn(tempDir));
            CaptureRecoveryStore.Clear(tempDir);
            Assert.False(CaptureRecoveryStore.HasRecoverableCaptureIn(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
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

    [Fact]
    public void QualityProfiles_ResolveScreenshotSize_DefaultsToNative1To1()
    {
        var defaults = new AppSettings();
        Assert.Equal("MaxFidelity", defaults.GlobalQualityProfileId);
        Assert.Equal("Native", defaults.CaptureResolutionPreset);
        Assert.Equal(0, defaults.ActiveResolutionProfile.TargetLongEdge);
        Assert.Equal("PngLossless", defaults.ImageQualityPreset);

        var native = QualityProfiles.GetResolution("Native");
        var uhd = QualityProfiles.GetResolution("Uhd4K");
        var qhd = QualityProfiles.GetResolution("Qhd1440p");
        var fhd = QualityProfiles.GetResolution("Fhd1080p");

        // Native 1:1 preserves exact physical monitor dimensions with zero resampling
        Assert.Equal((1920, 1080), QualityProfiles.ResolveScreenshotSize(1920, 1080, 1920, 1080, native, isFullScreen: true));
        Assert.Equal((2560, 1440), QualityProfiles.ResolveScreenshotSize(2560, 1440, 2560, 1440, native, isFullScreen: true));
        Assert.Equal((960, 540), QualityProfiles.ResolveScreenshotSize(960, 540, 1920, 1080, native, isFullScreen: false));

        // Optional explicit resampling targets work accurately and never downscale larger displays
        Assert.Equal((3840, 2160), QualityProfiles.ResolveScreenshotSize(1920, 1080, 1920, 1080, uhd, isFullScreen: true));
        Assert.Equal((3840, 2160), QualityProfiles.ResolveScreenshotSize(3840, 2160, 3840, 2160, uhd, isFullScreen: true));
        Assert.Equal((5120, 1440), QualityProfiles.ResolveScreenshotSize(5120, 1440, 5120, 1440, uhd, isFullScreen: true));
        Assert.Equal((1920, 1080), QualityProfiles.ResolveScreenshotSize(960, 540, 1920, 1080, uhd, isFullScreen: false));
        Assert.Equal((2560, 1440), QualityProfiles.ResolveScreenshotSize(1920, 1080, 1920, 1080, qhd, isFullScreen: true));
        Assert.Equal((1920, 1080), QualityProfiles.ResolveScreenshotSize(1920, 1080, 1920, 1080, fhd, isFullScreen: true));

        // Unknown ID safely falls back to Native 1:1 default
        Assert.Equal("Native", QualityProfiles.GetResolution("NonExistent").Id);

        // Global profiles preserve Native 1:1 dimensions across MaxFidelity / Balanced / Compact
        defaults.ApplyGlobalQualityProfile("Balanced");
        Assert.Equal("Native", defaults.CaptureResolutionPreset);
        Assert.Equal("PngLossless", defaults.ImageQualityPreset);
        defaults.ApplyGlobalQualityProfile("Compact");
        Assert.Equal("Native", defaults.CaptureResolutionPreset);
        Assert.Equal("Jpeg85", defaults.ImageQualityPreset);
    }

    [Fact]
    public void QualityProfiles_ComputeRecommendedMp4Bitrate_ScalesWithResolutionAndFps()
    {
        var maxProfile = QualityProfiles.GetMp4("Max");
        int small30 = QualityProfiles.ComputeRecommendedMp4BitrateKbps(320, 240, 30, maxProfile);
        int fhd60 = QualityProfiles.ComputeRecommendedMp4BitrateKbps(1920, 1080, 60, maxProfile);
        int uhd60 = QualityProfiles.ComputeRecommendedMp4BitrateKbps(3840, 2160, 60, maxProfile);

        Assert.True(small30 < fhd60, $"Expected small ({small30}) < 1080p ({fhd60})");
        Assert.True(fhd60 < uhd60, $"Expected 1080p ({fhd60}) < 4K ({uhd60})");
    }

    [Fact]
    public void CaptureFrame_HdrLutPreservesSdrWhiteAndMidtonesHonestly()
    {
        byte s0 = CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)0.0f));
        byte sMid = CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)0.5f));
        byte sWhite = CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)1.0f));
        byte sOver = CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits((Half)2.5f));
        byte sNan = CaptureFrame.HalfLinearToSrgbByte(BitConverter.HalfToUInt16Bits(Half.NaN));

        Assert.Equal(0, s0);
        Assert.True(sMid > 180 && sMid < 195, $"Mid linear 0.5 expected ~188 sRGB, got {sMid}");
        Assert.Equal(255, sWhite); // Pure SDR white must NEVER be dimmed/greyed
        Assert.Equal(255, sOver);  // Out-of-gamut >1.0 clamps safely to SDR peak 255
        Assert.Equal(0, sNan);
    }

    [Fact]
    public void PixelEffects_BlurPreservesNeutralMeanAndSolidRedactIsBitExact()
    {
        // Uniform neutral gray 128 must stay 128 after 3-pass Gaussian blur (zero truncation darkening!)
        var gray = new CaptureFrame(48, 48);
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < 48; x++)
                gray.SetPixel(x, y, 128, 128, 128, 255);
        var blurred = PixelEffects.ApplyGaussianBlur(gray, 16);
        Assert.Equal((byte)128, blurred.GetPixel(24, 24).R);
        Assert.Equal((byte)128, blurred.GetPixel(24, 24).G);
        Assert.Equal((byte)128, blurred.GetPixel(24, 24).B);

        // ApplySolidRedactInPlace overwrites exact target pixels with opaque (0,0,0,255) & leaves neighbors untouched
        var src = new CaptureFrame(40, 40);
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 40; x++)
                src.SetPixel(x, y, 200, 150, 100, 128);
        PixelEffects.ApplySolidRedactInPlace(src, 10, 12, 8, 6, 0, 0, 0, 255);
        Assert.Equal((0, 0, 0, 255), (src.GetPixel(10, 12).B, src.GetPixel(10, 12).G, src.GetPixel(10, 12).R, src.GetPixel(10, 12).A));
        Assert.Equal((0, 0, 0, 255), (src.GetPixel(17, 17).B, src.GetPixel(17, 17).G, src.GetPixel(17, 17).R, src.GetPixel(17, 17).A));
        Assert.Equal((200, 150, 100, 128), (src.GetPixel(9, 12).B, src.GetPixel(9, 12).G, src.GetPixel(9, 12).R, src.GetPixel(9, 12).A));
        Assert.Equal((200, 150, 100, 128), (src.GetPixel(18, 17).B, src.GetPixel(18, 17).G, src.GetPixel(18, 17).R, src.GetPixel(18, 17).A));
    }

    [Fact]
    public async Task OcrService_TransparentBackgroundAndInvalidLanguageTag_HandledSafely()
    {
        var opaque = RenderTextWithGdi("ShotSense 2026", 460, 110);
        var transparent = new CaptureFrame(opaque.Width, opaque.Height);
        for (int i = 0; i < opaque.Pixels.Length; i += 4)
        {
            byte r = opaque.Pixels[i + 2];
            bool isInk = r < 128;
            transparent.Pixels[i] = isInk ? (byte)0 : (byte)255;
            transparent.Pixels[i + 1] = isInk ? (byte)0 : (byte)255;
            transparent.Pixels[i + 2] = isInk ? (byte)0 : (byte)255;
            transparent.Pixels[i + 3] = isInk ? (byte)255 : (byte)0; // transparent background!
        }

        // Invalid tag must gracefully fall back instead of throwing
        var res = await OcrService.RecognizeAsync(transparent, "not-a-real-lang!!", OcrQualityMode.Max);
        Assert.Contains("ShotSense", res.FullText, StringComparison.OrdinalIgnoreCase);
        // Source alpha must remain untouched (non-destructive)
        Assert.Equal((byte)0, transparent.GetPixel(0, 0).A);
    }

    [Fact]
    public void ScrollStitcher_RejectsAmbiguousUniformOrRepeatingPattern()
    {
        var f1 = new CaptureFrame(200, 180);
        var f2 = new CaptureFrame(200, 180);
        for (int y = 0; y < 180; y++)
        {
            byte v = (y % 24 < 12) ? (byte)240 : (byte)40;
            byte v2 = ((y + 12) % 24 < 12) ? (byte)240 : (byte)40;
            for (int x = 0; x < 200; x++)
            {
                f1.SetPixel(x, y, v, v, v, 255);
                f2.SetPixel(x, y, v2, v2, v2, 255);
            }
        }
        var stitcher = new ScrollStitcher(f1);
        var res = stitcher.TryAppend(f2);
        // Repeating uniform stripes are ambiguous — reject instead of corrupting seam!
        Assert.False(res.Appended);
    }

    [Fact]
    public void ColorInfo_Wcag21ExactValues()
    {
        var black = new ColorInfo(0, 0, 0);
        var white = new ColorInfo(255, 255, 255);
        Assert.Equal(21.0, Math.Round(black.ContrastRatio(white), 2));
        Assert.Equal(1.0, Math.Round(black.ContrastRatio(black), 2));
        Assert.Equal(0.04045 / 12.92, Math.Round(new ColorInfo(10, 10, 10).RelativeLuminance(), 6), 3);
    }

    [Fact]
    public void Stress_100Cycles_CropRedactBlurAndSample_Deterministic()
    {
        var baseFrame = new CaptureFrame(256, 160);
        for (int y = 0; y < 160; y++)
            for (int x = 0; x < 256; x++)
                baseFrame.SetPixel(x, y, (byte)(x & 255), (byte)(y & 255), 140, 255);

        for (int iter = 0; iter < 100; iter++)
        {
            var crop = baseFrame.Crop(16, 16, 128, 96);
            PixelEffects.ApplySolidRedactInPlace(crop, 10, 10, 20, 12, 0, 0, 0, 255);
            var blur = PixelEffects.ApplyGaussianBlur(crop, 8);
            Assert.Equal(128, blur.Width);
            Assert.Equal(96, blur.Height);
            Assert.Equal((byte)0, crop.GetPixel(15, 15).R);
            Assert.Equal((byte)140, crop.GetPixel(0, 0).R);
        }
    }

    [Fact]
    public void DisplayTopology_FindHotkeyConflicts_DetectsDuplicatesAndIgnoresEmpty()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Region"] = "Ctrl+Alt+Shift+S",
            ["Window"] = "ctrl+alt+shift+s",
            ["Ocr"] = "",
            ["Ruler"] = "   ",
            ["Fullscreen"] = "Ctrl+Alt+Shift+F"
        };
        var conflicts = DisplayTopology.FindHotkeyConflicts(map);
        Assert.Single(conflicts);
        Assert.Equal("Ctrl+Alt+Shift+S", conflicts[0].Chord, ignoreCase: true);
        Assert.Equal(2, conflicts[0].Actions.Count);
    }

    [Fact]
    public void DisplayTopology_ClampBubblePosition_RecoversOffscreenOrb()
    {
        // Primary monitor 1920x1032 work area
        var (l1, t1) = DisplayTopology.ClampBubblePosition(2800, 1600, 66, 66, 0, 0, 1920, 1032, 6);
        Assert.Equal(1848, l1);
        Assert.Equal(960, t1);

        // Secondary left monitor with negative coords
        var (l2, t2) = DisplayTopology.ClampBubblePosition(-2200, -100, 66, 66, -1920, 0, 0, 1032, 6);
        Assert.Equal(-1914, l2);
        Assert.Equal(6, t2);
    }

    [Fact]
    public void DisplayTopology_ValidateSaveFolder_ChecksValidityAndFreeSpace()
    {
        Assert.False(DisplayTopology.ValidateSaveFolder("", out var errEmpty, out _));
        Assert.NotNull(errEmpty);

        string tempDir = Path.GetTempPath();
        Assert.True(DisplayTopology.ValidateSaveFolder(tempDir, out var errOk, out var freeBytes));
        Assert.Null(errOk);
        Assert.NotNull(freeBytes);
        Assert.True(freeBytes > 0);
    }

    [Fact]
    public void MediaLibraryHelper_FilterSortAndFormatSizeWorkCorrectly()
    {
        var now = DateTime.UtcNow;
        var items = new List<LibraryItemInfo>
        {
            new(@"C:\cap\zeta.png", "zeta.png", "PNG", now.AddMinutes(-5), 2048, true, false),
            new(@"C:\cap\alpha.mp4", "alpha.mp4", "MP4", now.AddMinutes(-1), 5 * 1024 * 1024, true, false),
            new(@"C:\cap\beta.gif", "beta.gif", "GIF", now.AddMinutes(-2), 1024 * 1024, true, false),
            new(@"C:\ext\gone.jpg", "gone.jpg", "JPG", now.AddMinutes(-10), 0, false, true)
        };

        var imgs = MediaLibraryHelper.FilterAndSort(items, null, "Images", "Name");
        Assert.Equal(2, imgs.Count);
        Assert.Equal("gone.jpg", imgs[0].FileName);

        var vids = MediaLibraryHelper.FilterAndSort(items, "", "Videos", "Newest");
        Assert.Single(vids);
        Assert.Equal("alpha.mp4", vids[0].FileName);

        var bySize = MediaLibraryHelper.FilterAndSort(items, "", "All", "Size");
        Assert.Equal("alpha.mp4", bySize[0].FileName);

        var searched = MediaLibraryHelper.FilterAndSort(items, "beta", "All", "Newest");
        Assert.Single(searched);

        Assert.Equal("512 B", MediaLibraryHelper.FormatFileSize(512));
        Assert.Equal("2.0 KB", MediaLibraryHelper.FormatFileSize(2048));
        Assert.Equal("5.0 MB", MediaLibraryHelper.FormatFileSize(5 * 1024 * 1024));
    }

    [Fact]
    public void AppSettings_NewRedesignFieldsRoundTripAndSanitize()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_v2_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                QuickBubbleX = 1420.5,
                QuickBubbleY = 380.25,
                FileNamePrefix = "Demo<>:/Shot*",
                ColorPickerCopyFormat = "hsv"
            };
            s.RememberExternalFile(@"C:\temp\a.png");
            s.RememberExternalFile(@"C:\temp\b.png");
            s.RemoveRecentColor("#F43F5E");
            s.NormalizeQualitySettings();
            s.Save(tempJson);

            var r = AppSettings.Load(tempJson);
            Assert.Equal(1420.5, r.QuickBubbleX);
            Assert.Equal(380.25, r.QuickBubbleY);
            Assert.Equal("DemoShot", r.FileNamePrefix);
            Assert.Equal("HSV", r.ColorPickerCopyFormat);
            Assert.Equal(2, r.OpenedExternalFiles.Count);
            Assert.DoesNotContain("#F43F5E", r.RecentColors, StringComparer.OrdinalIgnoreCase);

            r.ClearRecentColors();
            Assert.Empty(r.RecentColors);
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void AppLogger_WritesAndRotatesDeterministically()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"shotsense_log_{Guid.NewGuid():N}");
        string logPath = Path.Combine(dir, "test.log");
        try
        {
            AppLogger.Write("INFO", "Test", new string('A', 200), null, logPath, maxBytes: 120);
            AppLogger.Write("WARN", "Test", "Rotated entry", new InvalidOperationException("Boom"), logPath, maxBytes: 120);

            Assert.True(File.Exists(logPath));
            Assert.True(File.Exists(logPath + ".1"));
            string latest = File.ReadAllText(logPath);
            Assert.Contains("Rotated entry", latest);
            Assert.Contains("InvalidOperationException: Boom", latest);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ColorInfo_UnroundedThresholdDoesNotFalselyPassAa()
    {
        // #767676 on #FFFFFF has ratio ~4.54 (passes >=4.5); #777777 on #FFFFFF is ~4.48 (must FAIL >=4.5!)
        double passRatio = new ColorInfo(0x76, 0x76, 0x76).ContrastRatio(new ColorInfo(0xFF, 0xFF, 0xFF));
        double failRatio = new ColorInfo(0x77, 0x77, 0x77).ContrastRatio(new ColorInfo(0xFF, 0xFF, 0xFF));
        Assert.True(passRatio >= 4.5, $"Expected #767676/#FFFFFF >= 4.5, got {passRatio:F4}");
        Assert.True(failRatio < 4.5, $"Expected #777777/#FFFFFF < 4.5, got {failRatio:F4}");
    }

    [Fact]
    public void ColorPalettePresets_SuggestAccessibleForeground_FixesLowContrast()
    {
        string? fixedDark = ColorPalettePresets.SuggestAccessibleForeground("#525866", "#101215", 4.5);
        Assert.NotNull(fixedDark);
        Assert.True(ColorPalettePresets.ContrastRatio(fixedDark!, "#101215") >= 4.5);

        string? fixedLight = ColorPalettePresets.SuggestAccessibleForeground("#A0A8B4", "#FFFFFF", 4.5);
        Assert.NotNull(fixedLight);
        Assert.True(ColorPalettePresets.ContrastRatio(fixedLight!, "#FFFFFF") >= 4.5);
    }

    [Fact]
    public void MediaLibraryHelper_ReadDimensionsAndSafeRenameWorkCleanly()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"shotsense_lib_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Minimal valid GIF header (640 x 360)
            string gifPath = Path.Combine(dir, "sample.gif");
            byte[] gifHdr = [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x80, 0x02, 0x68, 0x01, 0, 0, 0];
            File.WriteAllBytes(gifPath, gifHdr);
            var dims = MediaLibraryHelper.ReadImageDimensions(gifPath);
            Assert.Equal((640, 360), dims);

            // Safe rename preserves extension & rejects empty/collision
            Assert.True(MediaLibraryHelper.TryRenameFile(gifPath, "renamed_clip", out string newPath, out var err));
            Assert.Null(err);
            Assert.Equal("renamed_clip.gif", Path.GetFileName(newPath));
            Assert.True(File.Exists(newPath));
            Assert.False(MediaLibraryHelper.TryRenameFile(newPath, "   ", out _, out _));

            // Collision check
            string other = Path.Combine(dir, "existing.gif");
            File.WriteAllBytes(other, gifHdr);
            Assert.False(MediaLibraryHelper.TryRenameFile(newPath, "existing", out _, out _));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AppSettings_LastCaptureModeAndLibraryViewModePersist()
    {
        string tempJson = Path.Combine(Path.GetTempPath(), $"shotsense_modes_{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings { LastCaptureMode = "Window", LibraryViewMode = "List" };
            s.Save(tempJson);
            var r = AppSettings.Load(tempJson);
            Assert.Equal("Window", r.LastCaptureMode);
            Assert.Equal("List", r.LibraryViewMode);
        }
        finally
        {
            if (File.Exists(tempJson)) File.Delete(tempJson);
        }
    }

    [Fact]
    public void ScrollStitcher_ZeroSeamDuplication_ExactRowIdentity()
    {
        // Encode unique non-repeating color signature into every single row so any duplicated or skipped row fails immediately!
        const int w = 240;
        const int totalH = 520;
        const int viewH = 240;
        var full = new CaptureFrame(w, totalH);
        for (int y = 0; y < totalH; y++)
        {
            byte r = (byte)((y * 37 + 13) % 256);
            byte g = (byte)((y * 71 + 97) % 256);
            byte b = (byte)((y * 19 + 211) % 256);
            for (int x = 0; x < w; x++)
            {
                // Add horizontal edge energy so correlation peaks cleanly
                byte stripe = (byte)(((x / 8) & 1) == 0 ? 0 : 40);
                full.SetPixel(x, y, (byte)((b + stripe) % 256), (byte)((g + stripe) % 256), (byte)((r + stripe) % 256), 255);
            }
        }

        var stitcher = new ScrollStitcher(full.Crop(0, 0, w, viewH));
        var r1 = stitcher.TryAppend(full.Crop(0, 73, w, viewH));  // odd scroll step
        var r2 = stitcher.TryAppend(full.Crop(0, 173, w, viewH)); // even +100 scroll step
        var r3 = stitcher.TryAppend(full.Crop(0, 280, w, viewH)); // exact end
        Assert.True(r1.Appended, $"r1 failed: {r1}");
        Assert.True(r2.Appended, $"r2 failed: {r2}");
        Assert.True(r3.Appended, $"r3 failed: {r3}");
        Assert.Equal(73, r1.DetectedOffsetY);
        Assert.Equal(100, r2.DetectedOffsetY);
        Assert.Equal(107, r3.DetectedOffsetY);

        var stitched = stitcher.BuildResult();
        Assert.Equal(totalH, stitched.Height);
        Assert.Equal(w, stitched.Width);

        long totalAbsDiff = 0;
        for (int y = 0; y < totalH; y++)
            for (int x = 0; x < w; x++)
            {
                var a = full.GetPixel(x, y);
                var b = stitched.GetPixel(x, y);
                totalAbsDiff += Math.Abs(a.B - b.B) + Math.Abs(a.G - b.G) + Math.Abs(a.R - b.R);
            }
        Assert.Equal(0, totalAbsDiff);
    }

    [Fact]
    public void PixelEffects_OutOfBoundsBlurAndPixelate_DoNotModifyEdgePixels()
    {
        var frame = new CaptureFrame(40, 40);
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 40; x++)
                frame.SetPixel(x, y, (byte)(x * 6), (byte)(y * 6), 120, 255);
        var before = frame.Clone();

        PixelEffects.ApplyRegionBlurInPlace(frame, 100, 10, 20, 20, 12);
        PixelEffects.ApplyRegionPixelateInPlace(frame, -30, 10, 10, 20, 8);
        PixelEffects.ApplySolidRedactInPlace(frame, 10, 60, 20, 20);
        Assert.Equal(before.Pixels, frame.Pixels);
    }

    [Fact]
    public async Task CaptureRecoveryStore_ConcurrentSaves_NeverCorruptOrLoseCapture()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shotsense_race_{Guid.NewGuid():N}");
        try
        {
            var tasks = Enumerable.Range(1, 16).Select(i => Task.Run(() =>
            {
                var f = new CaptureFrame(32, 32);
                for (int y = 0; y < 32; y++)
                    for (int x = 0; x < 32; x++)
                        f.SetPixel(x, y, (byte)i, (byte)(i * 2), (byte)(i * 3), 255);
                CaptureRecoveryStore.SaveSync(f, $"Frame-{i}", tempDir);
                var loaded = CaptureRecoveryStore.TryLoadLast(tempDir);
                Assert.NotNull(loaded);
                Assert.Equal(32, loaded!.Value.Frame.Width);
                Assert.Equal(32 * 32 * 4, loaded.Value.Frame.Pixels.Length);
            })).ToArray();
            await Task.WhenAll(tasks);

            var finalLoaded = CaptureRecoveryStore.TryLoadLast(tempDir);
            Assert.NotNull(finalLoaded);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OcrService_BlackoutRedaction_CannotRecoverHiddenText()
    {
        if (OcrService.GetAvailableLanguages().Count == 0)
            return;

        var frame = RenderTextWithGdi("SECRET4291", 420, 120);
        // Baseline: OCR reads text before redaction
        var before = await OcrService.RecognizeAsync(frame, "en-US", OcrQualityMode.Max);
        Assert.Contains("SECRET", before.FullText, StringComparison.OrdinalIgnoreCase);

        // Permanently scrub text region with opaque blackout
        PixelEffects.ApplySolidRedactInPlace(frame, 0, 0, 420, 120, 0, 0, 0, 255);
        var after = await OcrService.RecognizeAsync(frame, "en-US", OcrQualityMode.Max);
        Assert.DoesNotContain("SECRET", after.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("4291", after.FullText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateService_DownloadAndVerifyInstaller_RejectsNonHttpsAndUntrustedHost()
    {
        var httpRel = new UpdateReleaseInfo("v9.9.9", "9.9.9", "", "", "ShotSense-Setup-9.9.9.exe", "http://github.com/Mansoor9635/ShotSense/releases/download/v9.9.9/ShotSense-Setup-9.9.9.exe", 1024, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateService.DownloadAndVerifyInstallerAsync(httpRel));

        var untrustedRel = new UpdateReleaseInfo("v9.9.9", "9.9.9", "", "", "ShotSense-Setup-9.9.9.exe", "https://evil.example.com/ShotSense-Setup-9.9.9.exe", 1024, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateService.DownloadAndVerifyInstallerAsync(untrustedRel));
    }

    [Fact]
    public void MediaLibraryHelper_ReadDimensions_ParsesTiffAndWebpHeaders()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"shotsense_hdr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Minimal little-endian TIFF with IFD entries for Width=1024 (tag 256) & Height=768 (tag 257)
            string tifPath = Path.Combine(dir, "sample.tif");
            byte[] tif = new byte[8 + 2 + 24 + 4];
            tif[0] = (byte)'I'; tif[1] = (byte)'I'; tif[2] = 42; tif[3] = 0;
            BitConverter.GetBytes((uint)8).CopyTo(tif, 4);
            BitConverter.GetBytes((ushort)2).CopyTo(tif, 8);
            // Tag 256, SHORT(3), count=1, val=1024
            BitConverter.GetBytes((ushort)256).CopyTo(tif, 10);
            BitConverter.GetBytes((ushort)3).CopyTo(tif, 12);
            BitConverter.GetBytes((uint)1).CopyTo(tif, 14);
            BitConverter.GetBytes((ushort)1024).CopyTo(tif, 18);
            // Tag 257, SHORT(3), count=1, val=768
            BitConverter.GetBytes((ushort)257).CopyTo(tif, 22);
            BitConverter.GetBytes((ushort)3).CopyTo(tif, 24);
            BitConverter.GetBytes((uint)1).CopyTo(tif, 26);
            BitConverter.GetBytes((ushort)768).CopyTo(tif, 30);
            File.WriteAllBytes(tifPath, tif);
            Assert.Equal((1024, 768), MediaLibraryHelper.ReadImageDimensions(tifPath));

            // Minimal WebP VP8X header: 1920x1080 => stored minus 1 (1919, 1079)
            string webpPath = Path.Combine(dir, "sample.webp");
            byte[] webp = new byte[30];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(webp, 0);
            System.Text.Encoding.ASCII.GetBytes("WEBPVP8X").CopyTo(webp, 8);
            webp[24] = 1919 & 0xFF; webp[25] = (1919 >> 8) & 0xFF; webp[26] = 0;
            webp[27] = 1079 & 0xFF; webp[28] = (1079 >> 8) & 0xFF; webp[29] = 0;
            File.WriteAllBytes(webpPath, webp);
            Assert.Equal((1920, 1080), MediaLibraryHelper.ReadImageDimensions(webpPath));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void GifEncoder_ExceedsMaxDimensions_ThrowsCleanly()
    {
        var oversized = new CaptureFrame(65536, 1);
        using var ms = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => GifEncoder.Encode(ms, [new(oversized, 10)]));
    }

    [Fact]
    public void CaptureFrame_FidelityBenchmark_ExactCropCheckerboardAndHdrLut()
    {
        // 1px checkerboard preserved bit-exact through Clone + Crop
        var src = new CaptureFrame(64, 64);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                byte v = ((x + y) & 1) == 0 ? (byte)0 : (byte)255;
                src.SetPixel(x, y, v, v, v, 255);
            }
        var cropped = src.Clone().Crop(17, 23, 19, 13);
        Assert.Equal(19, cropped.Width);
        Assert.Equal(13, cropped.Height);
        for (int y = 0; y < 13; y++)
            for (int x = 0; x < 19; x++)
                Assert.Equal(src.GetPixel(17 + x, 23 + y), cropped.GetPixel(x, y));

        // Exact FP16 scRGB -> sRGB LUT checkpoints
        ushort halfZero = BitConverter.HalfToUInt16Bits((Half)0.0f);
        ushort halfMid = BitConverter.HalfToUInt16Bits((Half)0.5f);
        ushort halfOne = BitConverter.HalfToUInt16Bits((Half)1.0f);
        ushort halfHdr = BitConverter.HalfToUInt16Bits((Half)3.0f);
        Assert.Equal(0, CaptureFrame.HalfLinearToSrgbByte(halfZero));
        Assert.InRange(CaptureFrame.HalfLinearToSrgbByte(halfMid), 187, 189); // true sRGB 0.5 linear = 188
        Assert.Equal(255, CaptureFrame.HalfLinearToSrgbByte(halfOne));
        Assert.Equal(255, CaptureFrame.HalfLinearToSrgbByte(halfHdr));
    }

    [Fact]
    public void CaptureFrame_IsAllBlack_DetectsTrueOnlyWhenEveryPixelIsBlack()
    {
        var black = new CaptureFrame(100, 100);
        black.EnsureOpaqueAlpha();
        Assert.True(black.IsAllBlack());

        // Single non-black pixel between strided sample points must still return false
        black.SetPixel(3, 1, 0, 0, 1, 255);
        Assert.False(black.IsAllBlack());
    }

    [Fact]
    public void CaptureFrame_Uhd4kResize_PreservesNonBlackPixelsAndDimensions()
    {
        var hd = new CaptureFrame(1920, 1080);
        for (int y = 0; y < 1080; y += 2)
            for (int x = 0; x < 1920; x += 2)
                hd.SetPixel(x, y, 120, 160, 200, 255);
        hd.EnsureOpaqueAlpha();

        var uhd = hd.Resize(3840, 2160);
        Assert.Equal(3840, uhd.Width);
        Assert.Equal(2160, uhd.Height);
        Assert.False(uhd.IsAllBlack());
    }
}
