using System.Runtime.InteropServices.WindowsRuntime;
using ShotSense.Core.Capture;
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
/// Accepts ShotSense BGRA32 CaptureFrames directly via SoftwareBitmap and automatically upscales
/// small captures for crisp small-font recognition while mapping bounding boxes back to original coordinates.
/// </summary>
public static class OcrService
{
    public static IReadOnlyList<(string Tag, string DisplayName)> GetAvailableLanguages()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(l => (l.LanguageTag, l.DisplayName))
            .ToList();
    }

    public static async Task<OcrExtractionResult> RecognizeAsync(CaptureFrame frame, string? languageTag = null)
    {
        ArgumentNullException.ThrowIfNull(frame);

        OcrEngine? engine = null;
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            var lang = new Language(languageTag);
            if (OcrEngine.IsLanguageSupported(lang))
                engine = OcrEngine.TryCreateFromLanguage(lang);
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

        // Upscale smaller screenshots (e.g., short text snips or small UI fonts) for significantly better OCR accuracy
        double scale = 1.0;
        CaptureFrame working = frame;
        int minDim = Math.Min(frame.Width, frame.Height);
        if (minDim < 180)
        {
            scale = Math.Min(3.0, Math.Max(2.0, 240.0 / Math.Max(1, minDim)));
            int maxDim = (int)OcrEngine.MaxImageDimension;
            if (frame.Width * scale > maxDim || frame.Height * scale > maxDim)
                scale = Math.Min((double)maxDim / frame.Width, (double)maxDim / frame.Height);
        }
        else if (frame.Width > OcrEngine.MaxImageDimension || frame.Height > OcrEngine.MaxImageDimension)
        {
            int maxDim = (int)OcrEngine.MaxImageDimension;
            scale = Math.Min((double)maxDim / frame.Width, (double)maxDim / frame.Height);
        }

        if (Math.Abs(scale - 1.0) > 0.05)
        {
            working = frame.Resize(
                Math.Max(1, (int)Math.Round(frame.Width * scale)),
                Math.Max(1, (int)Math.Round(frame.Height * scale)));
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            working.Pixels.AsBuffer(),
            BitmapPixelFormat.Bgra8,
            working.Width,
            working.Height,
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
}
