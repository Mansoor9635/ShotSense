using System.Runtime.InteropServices.WindowsRuntime;
using ShotSense.Core.Capture;
using ShotSense.Core.Media;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ShotSense.Core.Ocr;

public sealed record OcrWordBox(string Text, double X, double Y, double Width, double Height);

public sealed record OcrLineResult(string Text, IReadOnlyList<OcrWordBox> Words);

public sealed record OcrExtractionResult(
    string FullText,
    string LanguageTag,
    IReadOnlyList<OcrLineResult> Lines,
    double ScaleFactor);

/// <summary>
/// Offline on-device OCR powered by Windows.Media.Ocr.
/// Accepts ShotSense BGRA32 CaptureFrames directly via SoftwareBitmap and supports configurable
/// Catmull-Rom bicubic upscaling (Max 3.5x / High 2x / Native 1x) while mapping boxes back to original coords.
/// </summary>
public static class OcrService
{
    public static IReadOnlyList<(string Tag, string DisplayName)> GetAvailableLanguages()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(l => (l.LanguageTag, l.DisplayName))
            .ToList();
    }

    public static async Task<OcrExtractionResult> RecognizeAsync(
        CaptureFrame frame,
        string? languageTag = null,
        OcrQualityMode qualityMode = OcrQualityMode.Max)
    {
        ArgumentNullException.ThrowIfNull(frame);

        OcrEngine? engine = null;
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            try
            {
                var lang = new Language(languageTag);
                if (OcrEngine.IsLanguageSupported(lang))
                    engine = OcrEngine.TryCreateFromLanguage(lang);
            }
            catch
            {
                // Invalid or malformed language tag — gracefully fall back to system profile language
            }
        }

        engine ??= OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
        {
            var fallback = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
            if (fallback is not null)
                engine = OcrEngine.TryCreateFromLanguage(fallback);
        }

        if (engine is null)
            throw new InvalidOperationException("No Windows OCR language pack is installed on this PC.");

        double scale = 1.0;
        CaptureFrame working = frame;
        int minDim = Math.Min(frame.Width, frame.Height);
        int maxDim = (int)OcrEngine.MaxImageDimension;

        if (frame.Width > maxDim || frame.Height > maxDim)
        {
            scale = Math.Min((double)maxDim / frame.Width, (double)maxDim / frame.Height);
        }
        else if (qualityMode == OcrQualityMode.Max && minDim < 420)
        {
            scale = Math.Min(3.5, Math.Max(2.0, 420.0 / Math.Max(1, minDim)));
            if (frame.Width * scale > maxDim || frame.Height * scale > maxDim)
                scale = Math.Min((double)maxDim / frame.Width, (double)maxDim / frame.Height);
        }
        else if (qualityMode == OcrQualityMode.High && minDim < 200)
        {
            scale = Math.Min(2.0, Math.Max(1.5, 240.0 / Math.Max(1, minDim)));
            if (frame.Width * scale > maxDim || frame.Height * scale > maxDim)
                scale = Math.Min((double)maxDim / frame.Width, (double)maxDim / frame.Height);
        }

        if (Math.Abs(scale - 1.0) > 0.05)
        {
            working = frame.Resize(
                Math.Max(1, (int)Math.Round(frame.Width * scale)),
                Math.Max(1, (int)Math.Round(frame.Height * scale)));
        }

        // If the source contains transparent pixels (e.g. imported PNG logo/UI text),
        // composite an ephemeral working copy over pure white so Windows OCR never drops dark glyphs on transparent alpha.
        CaptureFrame ocrInput = FlattenAlphaOntoWhiteIfNeeded(working);

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            ocrInput.Pixels.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            ocrInput.Width,
            ocrInput.Height,
            BitmapAlphaMode.Premultiplied);

        var result = await engine.RecognizeAsync(bitmap);
        double invScale = 1.0 / scale;

        var lines = new List<OcrLineResult>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            var words = new List<OcrWordBox>(line.Words.Count);
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                words.Add(new OcrWordBox(word.Text, r.X * invScale, r.Y * invScale, r.Width * invScale, r.Height * invScale));
            }
            lines.Add(new OcrLineResult(line.Text, words));
        }

        string fullText = string.Join(Environment.NewLine, lines.Select(l => l.Text));
        return new OcrExtractionResult(fullText, engine.RecognizerLanguage.LanguageTag, lines, scale);
    }

    private static CaptureFrame FlattenAlphaOntoWhiteIfNeeded(CaptureFrame source)
    {
        byte[] src = source.Pixels;
        bool hasTransparency = false;
        for (int i = 3; i < src.Length; i += 4)
        {
            if (src[i] < 250) { hasTransparency = true; break; }
        }
        if (!hasTransparency) return source;

        var copy = new CaptureFrame(source.Width, source.Height, timestampTicks: source.TimestampTicks);
        byte[] dst = copy.Pixels;
        for (int i = 0; i < src.Length; i += 4)
        {
            int a = src[i + 3];
            if (a >= 255)
            {
                dst[i] = src[i];
                dst[i + 1] = src[i + 1];
                dst[i + 2] = src[i + 2];
                dst[i + 3] = 255;
            }
            else
            {
                int inv = 255 - a;
                dst[i] = (byte)((src[i] * a + 255 * inv + 127) / 255);
                dst[i + 1] = (byte)((src[i + 1] * a + 255 * inv + 127) / 255);
                dst[i + 2] = (byte)((src[i + 2] * a + 255 * inv + 127) / 255);
                dst[i + 3] = 255;
            }
        }
        return copy;
    }
}
