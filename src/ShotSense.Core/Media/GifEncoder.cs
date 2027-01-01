using ShotSense.Core.Capture;

namespace ShotSense.Core.Media;

/// <summary>
/// Pure C# zero-dependency animated GIF89a encoder with:
/// - Adaptive Octree color quantization (up to 255 crisp colors per frame + transparent delta index)
/// - Dirty-rectangle frame diffing for dramatically smaller UI/screen recording GIFs
/// - Optional Floyd-Steinberg dithering
/// - Full variable-code-size LZW compression with Netscape 2.0 infinite loop extension
/// </summary>
public static class GifEncoder
{
    public sealed record GifFrame(CaptureFrame Frame, int DelayCentiseconds);

    public static void Encode(
        Stream output,
        IReadOnlyList<GifFrame> frames,
        bool loopForever = true,
        bool enableDithering = false,
        int maxColors = 255,
        int octreeDepth = 8,
        int pixelTolerance = 0,
        bool fullSample = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (frames is null || frames.Count == 0)
            throw new ArgumentException("At least one frame is required to encode a GIF.", nameof(frames));

        maxColors = Math.Clamp(maxColors, 16, 255); // reserve slot 255 for transparent unchanged delta pixels
        octreeDepth = Math.Clamp(octreeDepth, 4, 8);
        pixelTolerance = Math.Clamp(pixelTolerance, 0, 16);
        bool exactMode = octreeDepth >= 8 && pixelTolerance == 0;
        int canvasW = frames[0].Frame.Width;
        int canvasH = frames[0].Frame.Height;
        if (canvasW > ushort.MaxValue || canvasH > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(frames), $"GIF dimensions ({canvasW}x{canvasH}) exceed GIF89a 65535 px limit.");

        // 1. GIF89a Header
        output.Write("GIF89a"u8);

        // 2. Logical Screen Descriptor (no global color table; each frame writes an optimized local table)
        WriteUInt16(output, (ushort)canvasW);
        WriteUInt16(output, (ushort)canvasH);
        output.WriteByte(0x70); // 8-bit color resolution (0b0_111_0_000), no GCT
        output.WriteByte(0x00); // background color index
        output.WriteByte(0x00); // pixel aspect ratio

        // 3. Netscape 2.0 Looping Application Extension
        if (loopForever && frames.Count > 1)
        {
            output.WriteByte(0x21); // Extension Introducer
            output.WriteByte(0xFF); // Application Extension Label
            output.WriteByte(0x0B); // Block size 11
            output.Write("NETSCAPE2.0"u8);
            output.WriteByte(0x03); // Sub-block length
            output.WriteByte(0x01); // Loop sub-block ID
            WriteUInt16(output, 0); // 0 = infinite loop
            output.WriteByte(0x00); // Block terminator
        }

        CaptureFrame? previous = null;

        for (int f = 0; f < frames.Count; f++)
        {
            var current = frames[f].Frame;
            if (current.Width != canvasW || current.Height != canvasH)
                current = current.Resize(canvasW, canvasH);

            int delayCs = Math.Max(2, frames[f].DelayCentiseconds);

            int left = 0, top = 0, rectW = canvasW, rectH = canvasH;
            bool useTransparency = false;

            if (previous is not null)
            {
                if (!ComputeDirtyRect(previous, current, pixelTolerance, out left, out top, out rectW, out rectH))
                {
                    // Identical frame: emit a tiny 1x1 fully transparent pixel patch with delay
                    left = 0; top = 0; rectW = 1; rectH = 1;
                    useTransparency = true;
                }
                else
                {
                    useTransparency = true;
                }
            }

            // Build adaptive palette from the changed region (full sampling preserves every rare accent/text pixel!)
            var quantizer = new OctreeQuantizer(octreeDepth, maxLeafCap: exactMode ? 8192 : 4096);
            int sampleStep = fullSample ? 1 : Math.Max(1, (int)Math.Sqrt((rectW * rectH) / 60000.0));
            for (int y = top; y < top + rectH; y += sampleStep)
            {
                int row = y * current.Stride;
                for (int x = left; x < left + rectW; x += sampleStep)
                {
                    int i = row + x * 4;
                    quantizer.AddColor(current.Pixels[i + 2], current.Pixels[i + 1], current.Pixels[i]);
                }
            }

            var palette = quantizer.BuildPalette(maxColors);
            // Local Color Table must be a power of 2 in size (2..256)
            int totalSlots = useTransparency ? palette.Length + 1 : palette.Length;
            int tableBits = Math.Max(2, (int)Math.Ceiling(Math.Log2(Math.Max(2, totalSlots))));
            int tableSize = 1 << tableBits;
            byte transparentIndex = (byte)(tableSize - 1);

            var fullTable = new (byte R, byte G, byte B)[tableSize];
            for (int i = 0; i < palette.Length; i++)
                fullTable[i] = palette[i];

            // Build quantized pixel index buffer for dirty rect
            byte[] indices = new byte[rectW * rectH];
            if (rectW == 1 && rectH == 1 && previous is not null && PixelsClose(previous, current, 0, 0, pixelTolerance))
            {
                indices[0] = transparentIndex;
            }
            else
            {
                MapPixelsToPalette(current, previous, left, top, rectW, rectH, fullTable, palette.Length, useTransparency, transparentIndex, enableDithering, pixelTolerance, exactMode, indices);
            }

            // 4. Graphic Control Extension
            output.WriteByte(0x21);
            output.WriteByte(0xF9);
            output.WriteByte(0x04);
            // Disposal method 1 (do not dispose — keep previous canvas) + optional transparent flag
            byte packedGce = (byte)((1 << 2) | (useTransparency ? 1 : 0));
            output.WriteByte(packedGce);
            WriteUInt16(output, (ushort)delayCs);
            output.WriteByte(useTransparency ? transparentIndex : (byte)0);
            output.WriteByte(0x00);

            // 5. Image Descriptor
            output.WriteByte(0x2C);
            WriteUInt16(output, (ushort)left);
            WriteUInt16(output, (ushort)top);
            WriteUInt16(output, (ushort)rectW);
            WriteUInt16(output, (ushort)rectH);
            // Local Color Table flag (0x80) | (tableBits - 1)
            output.WriteByte((byte)(0x80 | (tableBits - 1)));

            // 6. Local Color Table (RGB triplets)
            for (int i = 0; i < tableSize; i++)
            {
                output.WriteByte(fullTable[i].R);
                output.WriteByte(fullTable[i].G);
                output.WriteByte(fullTable[i].B);
            }

            // 7. LZW compressed image data
            int minCodeSize = Math.Max(2, tableBits);
            output.WriteByte((byte)minCodeSize);
            WriteLzwSubBlocks(output, indices, minCodeSize);

            previous = current;
        }

        // 8. GIF Trailer
        output.WriteByte(0x3B);
    }

    public static void SaveToFile(
        string filePath,
        IReadOnlyList<GifFrame> frames,
        bool loopForever = true,
        bool enableDithering = false,
        int maxColors = 255,
        int octreeDepth = 8,
        int pixelTolerance = 0,
        bool fullSample = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        Encode(fs, frames, loopForever, enableDithering, maxColors, octreeDepth, pixelTolerance, fullSample);
    }

    private static unsafe bool ComputeDirtyRect(
        CaptureFrame prev, CaptureFrame curr, int pixelTolerance,
        out int left, out int top, out int width, out int height)
    {
        int w = curr.Width;
        int h = curr.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;

        fixed (byte* pBase = prev.Pixels)
        fixed (byte* cBase = curr.Pixels)
        {
            for (int y = 0; y < h; y++)
            {
                byte* pr = pBase + (long)y * curr.Stride;
                byte* cr = cBase + (long)y * curr.Stride;

                // Fast 64-bit row check skips identical rows 8 bytes at a time
                ulong* pu = (ulong*)pr;
                ulong* cu = (ulong*)cr;
                int pairs = w / 2;
                bool rowDifferent = false;
                for (int i = 0; i < pairs; i++)
                {
                    if (pu[i] != cu[i]) { rowDifferent = true; break; }
                }
                if (!rowDifferent && (w & 1) != 0)
                {
                    int tail = (w - 1) * 4;
                    rowDifferent = *(uint*)(pr + tail) != *(uint*)(cr + tail);
                }
                if (!rowDifferent) continue;

                for (int x = 0; x < w; x++)
                {
                    int i = x * 4;
                    if (Math.Abs(pr[i] - cr[i]) > pixelTolerance ||
                        Math.Abs(pr[i + 1] - cr[i + 1]) > pixelTolerance ||
                        Math.Abs(pr[i + 2] - cr[i + 2]) > pixelTolerance)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            left = top = width = height = 0;
            return false;
        }

        left = minX;
        top = minY;
        width = maxX - minX + 1;
        height = maxY - minY + 1;
        return true;
    }

    private static bool PixelsClose(CaptureFrame a, CaptureFrame b, int x, int y, int pixelTolerance)
    {
        int i = y * a.Stride + x * 4;
        return Math.Abs(a.Pixels[i] - b.Pixels[i]) <= pixelTolerance &&
               Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) <= pixelTolerance &&
               Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]) <= pixelTolerance;
    }

    private static void MapPixelsToPalette(
        CaptureFrame curr, CaptureFrame? prev,
        int left, int top, int rectW, int rectH,
        (byte R, byte G, byte B)[] table, int usableColors,
        bool useTransparency, byte transparentIndex,
        bool enableDithering,
        int pixelTolerance,
        bool exactMode,
        byte[] outIndices)
    {
        float[]? errR = enableDithering ? new float[rectW * rectH] : null;
        float[]? errG = enableDithering ? new float[rectW * rectH] : null;
        float[]? errB = enableDithering ? new float[rectW * rectH] : null;

        // Exact 24-bit RGB cache when exactMode is active so colors within +/-7 levels NEVER collide!
        Dictionary<int, byte>? exactCache = exactMode ? new Dictionary<int, byte>(Math.Min(4096, usableColors * 4 + 16)) : null;
        // Fast 5-bit-per-channel LUT (32KB) for Balanced/Compact presets
        short[]? lut = exactMode ? null : new short[32 * 32 * 32];
        if (lut is not null) Array.Fill(lut, (short)-1);

        for (int ry = 0; ry < rectH; ry++)
        {
            int sy = top + ry;
            int row = sy * curr.Stride;
            int outRow = ry * rectW;

            for (int rx = 0; rx < rectW; rx++)
            {
                int sx = left + rx;
                int oi = outRow + rx;

                if (useTransparency && prev is not null && PixelsClose(prev, curr, sx, sy, pixelTolerance))
                {
                    outIndices[oi] = transparentIndex;
                    continue;
                }

                int pi = row + sx * 4;
                int b = curr.Pixels[pi];
                int g = curr.Pixels[pi + 1];
                int r = curr.Pixels[pi + 2];

                if (enableDithering)
                {
                    r = Math.Clamp((int)MathF.Round(r + errR![oi]), 0, 255);
                    g = Math.Clamp((int)MathF.Round(g + errG![oi]), 0, 255);
                    b = Math.Clamp((int)MathF.Round(b + errB![oi]), 0, 255);
                }

                byte bestIdx;
                if (exactCache is not null)
                {
                    int rgb24 = (r << 16) | (g << 8) | b;
                    if (!exactCache.TryGetValue(rgb24, out bestIdx))
                    {
                        bestIdx = FindNearestPaletteIndex(r, g, b, table, usableColors);
                        if (exactCache.Count < 131072)
                            exactCache[rgb24] = bestIdx;
                    }
                }
                else
                {
                    int key = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                    short cached = lut![key];
                    if (cached >= 0)
                    {
                        bestIdx = (byte)cached;
                    }
                    else
                    {
                        bestIdx = FindNearestPaletteIndex(r, g, b, table, usableColors);
                        lut[key] = bestIdx;
                    }
                }

                outIndices[oi] = bestIdx;

                if (enableDithering)
                {
                    var matched = table[bestIdx];
                    float er = r - matched.R;
                    float eg = g - matched.G;
                    float eb = b - matched.B;

                    if (rx + 1 < rectW)
                    {
                        errR![oi + 1] += er * (7f / 16f);
                        errG![oi + 1] += eg * (7f / 16f);
                        errB![oi + 1] += eb * (7f / 16f);
                    }
                    if (ry + 1 < rectH)
                    {
                        int next = oi + rectW;
                        if (rx > 0)
                        {
                            errR![next - 1] += er * (3f / 16f);
                            errG![next - 1] += eg * (3f / 16f);
                            errB![next - 1] += eb * (3f / 16f);
                        }
                        errR![next] += er * (5f / 16f);
                        errG![next] += eg * (5f / 16f);
                        errB![next] += eb * (5f / 16f);
                        if (rx + 1 < rectW)
                        {
                            errR![next + 1] += er * (1f / 16f);
                            errG![next + 1] += eg * (1f / 16f);
                            errB![next + 1] += eb * (1f / 16f);
                        }
                    }
                }
            }
        }
    }

    private static void WriteLzwSubBlocks(Stream output, byte[] indices, int minCodeSize)
    {
        int clearCode = 1 << minCodeSize;
        int eoiCode = clearCode + 1;
        int nextCode = eoiCode + 1;
        int codeSize = minCodeSize + 1;
        const int maxDictSize = 4096;

        // Hash table (open addressing) for fast (prefix, suffix) -> code lookup
        const int hashSize = 8192;
        int[] hashKeys = new int[hashSize];
        short[] hashVals = new short[hashSize];
        Array.Fill(hashKeys, -1);

        var writer = new BitSubBlockWriter(output);
        writer.WriteBits(clearCode, codeSize);

        int prefix = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            int suffix = indices[i];
            int key = (prefix << 8) | suffix;
            int slot = (int)((unchecked((uint)key * 2654435761u) >> 19) & (hashSize - 1));

            int found = -1;
            while (hashKeys[slot] != -1)
            {
                if (hashKeys[slot] == key)
                {
                    found = hashVals[slot];
                    break;
                }
                slot = (slot + 1) & (hashSize - 1);
            }

            if (found != -1)
            {
                prefix = found;
                continue;
            }

            writer.WriteBits(prefix, codeSize);

            if (nextCode < maxDictSize)
            {
                hashKeys[slot] = key;
                hashVals[slot] = (short)nextCode;
                if (nextCode == (1 << codeSize) && codeSize < 12)
                    codeSize++;
                nextCode++;
            }
            else
            {
                writer.WriteBits(clearCode, codeSize);
                Array.Fill(hashKeys, -1);
                nextCode = eoiCode + 1;
                codeSize = minCodeSize + 1;
            }

            prefix = suffix;
        }

        writer.WriteBits(prefix, codeSize);
        writer.WriteBits(eoiCode, codeSize);
        writer.Flush();
        output.WriteByte(0x00); // Block terminator
    }

    private static void WriteUInt16(Stream s, ushort v)
    {
        s.WriteByte((byte)(v & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF));
    }

    private sealed class BitSubBlockWriter(Stream output)
    {
        private readonly byte[] _block = new byte[255];
        private int _blockLen;
        private int _bitBuffer;
        private int _bitCount;

        public void WriteBits(int value, int count)
        {
            _bitBuffer |= value << _bitCount;
            _bitCount += count;
            while (_bitCount >= 8)
            {
                _block[_blockLen++] = (byte)(_bitBuffer & 0xFF);
                _bitBuffer >>= 8;
                _bitCount -= 8;
                if (_blockLen == 255)
                    FlushBlock();
            }
        }

        public void Flush()
        {
            if (_bitCount > 0)
            {
                _block[_blockLen++] = (byte)(_bitBuffer & 0xFF);
                _bitBuffer = 0;
                _bitCount = 0;
            }
            FlushBlock();
        }

        private void FlushBlock()
        {
            if (_blockLen == 0) return;
            output.WriteByte((byte)_blockLen);
            output.Write(_block, 0, _blockLen);
            _blockLen = 0;
        }
    }

    private static byte FindNearestPaletteIndex(int r, int g, int b, (byte R, byte G, byte B)[] table, int usableColors)
    {
        int bestDist = int.MaxValue;
        int idx = 0;
        for (int c = 0; c < usableColors; c++)
        {
            int dr = r - table[c].R;
            int dg = g - table[c].G;
            int db = b - table[c].B;
            int dist = dr * dr * 3 + dg * dg * 4 + db * db * 2;
            if (dist < bestDist)
            {
                bestDist = dist;
                idx = c;
                if (dist == 0) break;
            }
        }
        return (byte)idx;
    }

    private sealed class OctreeQuantizer(int maxDepth = 8, int maxLeafCap = 8192)
    {
        private sealed class Node
        {
            public bool IsLeaf;
            public long PixelCount;
            public long Red;
            public long Green;
            public long Blue;
            public Node?[] Children = new Node?[8];
            public Node? Next;
        }

        private readonly Node _root = new();
        private readonly Node?[] _reducible = new Node?[9];
        private int _leafCount;
        private readonly int _maxDepth = Math.Clamp(maxDepth, 4, 8);
        private readonly int _maxLeafCap = Math.Max(256, maxLeafCap);

        public void AddColor(byte r, byte g, byte b)
        {
            Insert(_root, r, g, b, 0);
            if (_leafCount > _maxLeafCap)
                ReduceOne();
        }

        public (byte R, byte G, byte B)[] BuildPalette(int maxColors)
        {
            while (_leafCount > maxColors)
                ReduceOne();

            var list = new List<(byte R, byte G, byte B)>(Math.Max(1, _leafCount));
            CollectLeaves(_root, list);
            if (list.Count == 0)
                list.Add((0, 0, 0));
            return list.ToArray();
        }

        private void Insert(Node node, byte r, byte g, byte b, int level)
        {
            if (node.IsLeaf)
            {
                node.PixelCount++;
                node.Red += r;
                node.Green += g;
                node.Blue += b;
                return;
            }

            int shift = 7 - level;
            int idx = (((r >> shift) & 1) << 2) | (((g >> shift) & 1) << 1) | ((b >> shift) & 1);
            var child = node.Children[idx];
            if (child is null)
            {
                child = new Node();
                if (level == _maxDepth - 1)
                {
                    child.IsLeaf = true;
                    _leafCount++;
                }
                else
                {
                    child.Next = _reducible[level];
                    _reducible[level] = child;
                }
                node.Children[idx] = child;
            }

            Insert(child, r, g, b, level + 1);
        }

        private void ReduceOne()
        {
            int level = _maxDepth - 2;
            while (level >= 0 && _reducible[level] is null)
                level--;

            if (level < 0) return;

            var node = _reducible[level]!;
            _reducible[level] = node.Next;

            long r = 0, g = 0, b = 0, count = 0;
            int removed = 0;
            for (int i = 0; i < 8; i++)
            {
                var c = node.Children[i];
                if (c is null) continue;
                r += c.Red;
                g += c.Green;
                b += c.Blue;
                count += c.PixelCount;
                node.Children[i] = null;
                removed++;
            }

            node.IsLeaf = true;
            node.Red = r;
            node.Green = g;
            node.Blue = b;
            node.PixelCount = count;
            _leafCount -= (removed - 1);
        }

        private static void CollectLeaves(Node node, List<(byte R, byte G, byte B)> output)
        {
            if (node.IsLeaf)
            {
                if (node.PixelCount > 0)
                {
                    output.Add((
                        (byte)Math.Clamp(node.Red / node.PixelCount, 0, 255),
                        (byte)Math.Clamp(node.Green / node.PixelCount, 0, 255),
                        (byte)Math.Clamp(node.Blue / node.PixelCount, 0, 255)));
                }
                return;
            }

            for (int i = 0; i < 8; i++)
            {
                if (node.Children[i] is not null)
                    CollectLeaves(node.Children[i]!, output);
            }
        }
    }
}
