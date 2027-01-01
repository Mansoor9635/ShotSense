namespace ShotSense.Core.Capture;

public readonly record struct ScrollStitchResult(bool Appended, int DetectedOffsetY, int TotalHeight, double Confidence);

/// <summary>
/// Real-time scrolling screenshot stitcher using row-level grayscale + horizontal-edge signatures
/// with normalized SAD correlation and automatic sticky header/footer masking.
/// Handles duplicate frames, smooth scroll increments, and static browser toolbars cleanly.
/// </summary>
public sealed class ScrollStitcher
{
    private byte[] _compositeBuffer;
    private int _usedBytes;
    private int _currentHeight;
    private CaptureFrame? _lastFrame;
    private readonly int _maxHeight;
    private readonly double _maxMatchScore;
    private readonly double _maxVerifyDiff;
    private readonly int _denseCols;
    private readonly int _stride;

    public int Width { get; }
    public int Height => _currentHeight;
    public int FrameCount { get; private set; }

    public ScrollStitcher(
        CaptureFrame firstFrame,
        int maxHeight = 32767,
        double maxMatchScore = 10.0,
        double maxVerifyDiff = 12.0,
        int denseCols = 144)
    {
        ArgumentNullException.ThrowIfNull(firstFrame);
        Width = firstFrame.Width;
        _stride = firstFrame.Stride;
        _maxHeight = Math.Max(firstFrame.Height, maxHeight);
        _maxMatchScore = Math.Max(4.0, maxMatchScore);
        _maxVerifyDiff = Math.Max(4.0, maxVerifyDiff);
        _denseCols = Math.Clamp(denseCols, 48, 256);
        _currentHeight = firstFrame.Height;
        _usedBytes = firstFrame.Stride * firstFrame.Height;
        // Preallocate bounded extra headroom using flat doubling byte[] + BlockCopy (~50-100x faster than List<byte>.Add)
        long initialCapacity = Math.Min(Math.Max((long)_usedBytes * 2L, (long)_usedBytes + 4L * 1024 * 1024), (long)_usedBytes + 64L * 1024 * 1024);
        initialCapacity = Math.Min(initialCapacity, Array.MaxLength);
        _compositeBuffer = new byte[(int)initialCapacity];
        Buffer.BlockCopy(firstFrame.Pixels, 0, _compositeBuffer, 0, _usedBytes);
        _lastFrame = firstFrame.Clone();
        FrameCount = 1;
    }

    private void EnsureCapacity(long requiredBytes)
    {
        if (requiredBytes <= _compositeBuffer.Length) return;
        if (requiredBytes > Array.MaxLength)
            throw new InvalidOperationException("Scrolling screenshot exceeded maximum in-memory buffer size.");
        long doubled = (long)_compositeBuffer.Length * 2L;
        long capped = Math.Min(Math.Max(requiredBytes, doubled), Array.MaxLength);
        Array.Resize(ref _compositeBuffer, (int)capped);
    }

    /// <summary>
    /// Attempts to match the incoming scrolled frame against the bottom of the previous frame and append new rows.
    /// </summary>
    public ScrollStitchResult TryAppend(CaptureFrame nextFrame)
    {
        ArgumentNullException.ThrowIfNull(nextFrame);
        if (nextFrame.Width != Width || nextFrame.Height != _lastFrame!.Height)
            return new ScrollStitchResult(false, 0, _currentHeight, 0);

        if (_currentHeight >= _maxHeight)
            return new ScrollStitchResult(false, 0, _currentHeight, 0);

        var prev = _lastFrame;
        int h = prev.Height;

        // Ignore nearly identical frames (user hasn't scrolled yet)
        double meanDiff = ComputeMeanSampleDiff(prev, nextFrame);
        if (meanDiff < 0.8)
            return new ScrollStitchResult(false, 0, _currentHeight, 1.0);

        // Detect static sticky top header & bottom footer heights so fixed navbars don't confuse offset search
        int stickyTop = DetectStickyBand(prev, nextFrame, fromTop: true, maxBand: h / 4);
        int stickyBottom = DetectStickyBand(prev, nextFrame, fromTop: false, maxBand: h / 4);

        int contentTop = Math.Min(stickyTop + 2, h / 3);
        int contentBottom = Math.Max(h - stickyBottom - 2, contentTop + 32);
        int contentHeight = contentBottom - contentTop;

        // Ignore narrow rightmost scrollbar strip (often changes independently of content)
        int sampleLeft = Math.Min(12, Width / 16);
        int sampleRight = Math.Max(sampleLeft + 16, Width - Math.Min(26, Width / 12));

        // Build per-row luminance & horizontal-gradient signatures (tuned by ScrollQualityProfile)
        int stepX = Math.Max(1, (sampleRight - sampleLeft) / _denseCols);
        int cols = (sampleRight - sampleLeft + stepX - 1) / stepX;

        var prevSig = BuildRowSignatures(prev, sampleLeft, sampleRight, stepX, cols);
        var nextSig = BuildRowSignatures(nextFrame, sampleLeft, sampleRight, stepX, cols);

        int minOffset = 6;
        int maxOffset = Math.Max(minOffset, (int)(contentHeight * 0.88));
        // Require a reasonable overlap window so tiny random matches cannot happen
        int minOverlap = Math.Max(28, contentHeight / 7);

        int bestOffset = 0;
        double bestScore = double.MaxValue;
        double secondBestScore = double.MaxValue;

        // Exhaustive 1px pass using fast row stride so odd-pixel high-frequency seams (fine text, code, 1px lines)
        // are NEVER missed by a step-2 coarse grid!
        var offsetScores = new List<(int Offset, double Score)>(Math.Max(16, maxOffset - minOffset + 1));
        for (int dy = minOffset; dy <= maxOffset; dy++)
        {
            int overlap = contentHeight - dy;
            if (overlap < minOverlap) break;

            double score = EvaluateOffset(prevSig, nextSig, cols, contentTop, dy, overlap, maxSampleRows: 24);
            offsetScores.Add((dy, score));
            if (score < bestScore)
            {
                bestScore = score;
                bestOffset = dy;
            }
        }

        // Dense 42-row fine verification around bestOffset ± 3
        int fineStart = Math.Max(minOffset, bestOffset - 3);
        int fineEnd = Math.Min(maxOffset, bestOffset + 3);
        double denseBest = double.MaxValue;
        int denseOffset = bestOffset;
        for (int dy = fineStart; dy <= fineEnd; dy++)
        {
            int overlap = contentHeight - dy;
            if (overlap < minOverlap) continue;

            double score = EvaluateOffset(prevSig, nextSig, cols, contentTop, dy, overlap, maxSampleRows: 42);
            if (score < denseBest)
            {
                denseBest = score;
                denseOffset = dy;
            }
        }
        bestScore = denseBest;
        bestOffset = denseOffset;

        // Find best competing offset separated from the true seam peak by at least 6 px
        for (int i = 0; i < offsetScores.Count; i++)
        {
            var entry = offsetScores[i];
            if (Math.Abs(entry.Offset - bestOffset) >= 6 && entry.Score < secondBestScore)
                secondBestScore = entry.Score;
        }

        // Reject poor matches (score = weighted SAD in [0..255] intensity space)
        if (bestOffset <= 0 || bestScore > _maxMatchScore)
            return new ScrollStitchResult(false, 0, _currentHeight, Math.Clamp(1.0 - bestScore / 60.0, 0, 1));

        // Reject ambiguous repeating stripes/grids even when bestScore == 0.0
        double ambiguityCeiling = Math.Max(bestScore * 1.15, bestScore + 0.5);
        if (secondBestScore < double.MaxValue * 0.5 && secondBestScore <= ambiguityCeiling)
            return new ScrollStitchResult(false, 0, _currentHeight, 0.25);

        // Verify with dense pixel check on a handful of overlapping rows to guard against uniform solid backgrounds
        double pixelVerify = VerifyPixelOverlap(prev, nextFrame, contentTop, bestOffset, contentHeight - bestOffset, sampleLeft, sampleRight);
        if (pixelVerify > _maxVerifyDiff)
            return new ScrollStitchResult(false, 0, _currentHeight, Math.Clamp(1.0 - pixelVerify / 60.0, 0, 1));

        double confidence = Math.Clamp(1.0 - bestScore / 28.0, 0.0, 1.0);

        // Append newly revealed bottom rows directly before the sticky footer (replacing the previous footer rows cleanly)
        int appendRows = Math.Min(bestOffset, _maxHeight - _currentHeight);
        if (appendRows <= 0)
            return new ScrollStitchResult(false, 0, _currentHeight, confidence);

        int replaceFooterOffset = _currentHeight - stickyBottom;
        // Exact non-sticky seam boundary: row (h - stickyBottom - 1) of prev matches row (h - stickyBottom - 1 - bestOffset) of next,
        // so the exact first unseen row in nextFrame is (h - stickyBottom) - appendRows (avoids 2px seam duplication!).
        int sourceStartRow = Math.Max(0, (h - stickyBottom) - appendRows);
        long appendBytes = (long)appendRows * _stride;

        // Replace sticky footer cleanly using direct BlockCopy (O(rows), zero per-byte overhead)
        if (stickyBottom > 0)
        {
            _usedBytes = replaceFooterOffset * _stride;
            _currentHeight = replaceFooterOffset;
        }

        long footerBytes = stickyBottom > 0 ? (long)stickyBottom * _stride : 0L;
        EnsureCapacity((long)_usedBytes + appendBytes + footerBytes);

        int srcByteStart = sourceStartRow * _stride;
        Buffer.BlockCopy(nextFrame.Pixels, srcByteStart, _compositeBuffer, _usedBytes, (int)appendBytes);
        _usedBytes += (int)appendBytes;
        _currentHeight += appendRows;

        if (stickyBottom > 0)
        {
            int footerStart = (h - stickyBottom) * _stride;
            Buffer.BlockCopy(nextFrame.Pixels, footerStart, _compositeBuffer, _usedBytes, (int)footerBytes);
            _usedBytes += (int)footerBytes;
            _currentHeight += stickyBottom;
        }

        _lastFrame = nextFrame.Clone();
        FrameCount++;
        return new ScrollStitchResult(true, bestOffset, _currentHeight, confidence);
    }

    public CaptureFrame BuildResult()
    {
        var result = new byte[_usedBytes];
        Buffer.BlockCopy(_compositeBuffer, 0, result, 0, _usedBytes);
        return new CaptureFrame(Width, _currentHeight, result);
    }

    private static double ComputeMeanSampleDiff(CaptureFrame a, CaptureFrame b)
    {
        int stepX = Math.Max(1, a.Width / 64);
        int stepY = Math.Max(1, a.Height / 64);
        long sum = 0;
        int count = 0;
        for (int y = 0; y < a.Height; y += stepY)
        {
            int row = y * a.Stride;
            for (int x = 0; x < a.Width; x += stepX)
            {
                int i = row + x * 4;
                sum += Math.Abs(a.Pixels[i] - b.Pixels[i]) +
                       Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) +
                       Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]);
                count += 3;
            }
        }
        return count == 0 ? 0 : (double)sum / count;
    }

    private static int DetectStickyBand(CaptureFrame prev, CaptureFrame next, bool fromTop, int maxBand)
    {
        int stepX = Math.Max(1, prev.Width / 64);
        int band = 0;
        for (int i = 0; i < maxBand; i++)
        {
            int y = fromTop ? i : (prev.Height - 1 - i);
            int row = y * prev.Stride;
            long diff = 0;
            int count = 0;
            for (int x = 0; x < prev.Width; x += stepX)
            {
                int idx = row + x * 4;
                diff += Math.Abs(prev.Pixels[idx] - next.Pixels[idx]) +
                        Math.Abs(prev.Pixels[idx + 1] - next.Pixels[idx + 1]) +
                        Math.Abs(prev.Pixels[idx + 2] - next.Pixels[idx + 2]);
                count += 3;
            }
            if (count == 0 || (double)diff / count > 2.2)
                break;
            band++;
        }
        // Only treat as sticky chrome if band is clearly a header/footer bar (at least 10px, and doesn't cover almost the whole image)
        return band >= 10 && band < prev.Height / 4 ? band : 0;
    }

    private static float[] BuildRowSignatures(CaptureFrame frame, int xStart, int xEnd, int stepX, int cols)
    {
        var sig = new float[frame.Height * cols * 2]; // [luma, |horizGrad|] interleaved
        for (int y = 0; y < frame.Height; y++)
        {
            int row = y * frame.Stride;
            int outRow = y * cols * 2;
            float prevLuma = 0;
            int c = 0;
            for (int x = xStart; x < xEnd && c < cols; x += stepX, c++)
            {
                int i = row + x * 4;
                float luma = 0.114f * frame.Pixels[i] + 0.587f * frame.Pixels[i + 1] + 0.299f * frame.Pixels[i + 2];
                sig[outRow + c * 2] = luma;
                sig[outRow + c * 2 + 1] = c == 0 ? 0f : MathF.Abs(luma - prevLuma);
                prevLuma = luma;
            }
        }
        return sig;
    }

    private static double EvaluateOffset(float[] prevSig, float[] nextSig, int cols, int contentTop, int dy, int overlap, int maxSampleRows = 42)
    {
        int rowStep = Math.Max(1, overlap / Math.Max(8, maxSampleRows));
        int rowWidth = cols * 2;
        double totalDiff = 0;
        double totalWeight = 0;

        for (int r = 0; r < overlap; r += rowStep)
        {
            int prevRow = (contentTop + dy + r) * rowWidth;
            int nextRow = (contentTop + r) * rowWidth;
            double rowDiff = 0;
            double rowEnergy = 0;

            for (int c = 0; c < cols; c++)
            {
                int off = c * 2;
                float pl = prevSig[prevRow + off];
                float nl = nextSig[nextRow + off];
                float pg = prevSig[prevRow + off + 1];
                float ng = nextSig[nextRow + off + 1];
                rowDiff += MathF.Abs(pl - nl) + 0.65f * MathF.Abs(pg - ng);
                rowEnergy += pg + ng;
            }

            // Slightly prioritize high-detail text/edge rows over flat whitespace
            double weight = 1.0 + Math.Min(3.0, rowEnergy / (cols * 18.0));
            totalDiff += (rowDiff / cols) * weight;
            totalWeight += weight;
        }

        return totalWeight <= 0 ? double.MaxValue : totalDiff / totalWeight;
    }

    private static double VerifyPixelOverlap(
        CaptureFrame prev, CaptureFrame next,
        int contentTop, int dy, int overlap, int xStart, int xEnd)
    {
        int yStep = Math.Max(1, overlap / 18);
        int xStep = Math.Max(1, (xEnd - xStart) / 64);
        long sum = 0;
        int count = 0;

        for (int r = 0; r < overlap; r += yStep)
        {
            int pRow = (contentTop + dy + r) * prev.Stride;
            int nRow = (contentTop + r) * next.Stride;
            for (int x = xStart; x < xEnd; x += xStep)
            {
                int pi = pRow + x * 4;
                int ni = nRow + x * 4;
                sum += Math.Abs(prev.Pixels[pi] - next.Pixels[ni]) +
                       Math.Abs(prev.Pixels[pi + 1] - next.Pixels[ni + 1]) +
                       Math.Abs(prev.Pixels[pi + 2] - next.Pixels[ni + 2]);
                count += 3;
            }
        }
        return count == 0 ? 0 : (double)sum / count;
    }
}
