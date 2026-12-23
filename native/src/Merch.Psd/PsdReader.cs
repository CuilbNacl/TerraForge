using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Merch.Core;

namespace Merch.Psd;

public sealed record PsdDecodedLayer(
    string Name,
    int Top,
    int Left,
    int Bottom,
    int Right,
    bool Visible,
    byte Opacity,
    bool HasMask,
    RgbaBuffer Image,
    bool HasVectorMask = false)
{
    public int Width => (int)Math.Clamp((long)Right - Left, 0, int.MaxValue);
    public int Height => (int)Math.Clamp((long)Bottom - Top, 0, int.MaxValue);
}

public sealed record PsdDocument(
    int Width,
    int Height,
    int BitDepth,
    int ColorMode,
    double? HorizontalPpi,
    double? VerticalPpi,
    IReadOnlyList<PsdDecodedLayer> Layers);

public sealed record E2SplitResult(
    RgbaBuffer? Portrait,
    RgbaBuffer? Background,
    string? PortraitLayerName,
    int LayerCount);

/// <summary>
/// Pure C# layered PSD reader supporting 8-bit and 16-bit RGB,
/// Raw, PackBits RLE, ZIP, and ZIP-with-prediction, Lr16/Layr fallback,
/// pixel mask (-2) compositing, Unicode layer names (luni), and strict bounds/memory budgets.
/// </summary>
public static class PsdReader
{
    private const long MaxDecodedBytes = 512L * 1024 * 1024;
    private const int MaxDimension = 16384;

    public static RgbaBuffer ReadFlattened(Stream input)
    {
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("PSD input must be readable and seekable.", nameof(input));
        long start = input.Position;
        if (Ascii(input, 4) != "8BPS" || U16(input) != 1)
            throw new InvalidDataException("Expected an 8BPS version 1 PSD file.");
        Skip(input, 6);
        int channels = U16(input);
        int height = I32(input), width = I32(input), depth = U16(input), mode = U16(input);
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension
            || channels is < 3 or > 56 || mode != 3 || depth is not (8 or 16))
            throw new InvalidDataException("Unsupported PSD composite format.");
        Skip(input, U32(input));
        Skip(input, U32(input));
        uint layerLength = U32(input);
        long compositeStart = End(input, layerLength, input.Length);
        bool hasAlpha = layerLength == 0 && channels == 4;
        if (layerLength >= 6 && U32(input) >= 2)
            hasAlpha = channels >= 4 && unchecked((short)U16(input)) < 0;
        input.Position = compositeStart;
        if (input.Length - compositeStart < 2)
        {
            input.Position = start;
            var document = Read(input);
            long retained = document.Layers.Sum(layer => layer.Image.Pixels.LongLength);
            return BlitToCanvas(width, height, document.Layers.Where(layer => layer.Visible).ToArray(), ref retained);
        }

        int compression = U16(input);
        if (compression > 3) throw new InvalidDataException("Unsupported PSD composite compression.");
        int rowBytes = width * (depth / 8);
        long budget = 0;
        ReserveBudget(ref budget, width * (long)height * 4, "composite RGBA");
        var rgba = new byte[checked(width * height * 4)];
        if (!hasAlpha)
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        int planeCount = hasAlpha ? 4 : 3;
        ushort[]? lengths = null;
        if (compression == 1)
        {
            lengths = new ushort[planeCount * height];
            for (int i = 0; i < lengths.Length; i++) lengths[i] = U16(input);
            Skip(input, (channels - planeCount) * height * 2L);
        }
        using var zip = compression is 2 or 3 ? new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true) : null;
        var row = new byte[rowBytes];
        var packed = lengths is null ? null : new byte[lengths.Max()];
        for (int c = 0; c < planeCount; c++)
        {
            for (int y = 0; y < height; y++)
            {
                if (lengths is not null)
                {
                    var segment = packed.AsSpan(0, lengths[c * height + y]);
                    input.ReadExactly(segment);
                    UnpackRow(segment, row);
                }
                else (zip as Stream ?? input).ReadExactly(row);
                if (compression == 3) UndoPrediction(row, depth);
                for (int x = 0; x < width; x++)
                    rgba[(y * width + x) * 4 + c] = row[x * (depth / 8)];
            }
        }
        return new(width, height, rgba);
    }

    public static PsdDocument Read(Stream input)
    {
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("PSD input must be readable and seekable.", nameof(input));
        if (Ascii(input, 4) != "8BPS" || U16(input) != 1)
            throw new InvalidDataException("Expected an 8BPS version 1 PSD file.");
        Skip(input, 6);
        int channels = U16(input);
        int height = I32(input);
        int width = I32(input);
        int depth = U16(input);
        int colorMode = U16(input);
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || colorMode != 3 || depth is not (8 or 16))
            throw new InvalidDataException($"Unsupported PSD format: {width}x{height}, depth={depth}, mode={colorMode}.");
        _ = channels;
        Skip(input, U32(input)); // color mode data

        long resEnd = End(input, U32(input), input.Length);
        double? hPpi = null, vPpi = null;
        while (input.Position < resEnd)
        {
            if (resEnd - input.Position < 12) break;
            if (Ascii(input, 4) != "8BIM") break;
            int id = U16(input);
            ReadPascal(input, 2);
            uint size = U32(input);
            long end = End(input, size + (size & 1L), resEnd);
            if (id == 0x03ED && size >= 16)
            {
                hPpi = U32(input) / 65536.0;
                Skip(input, 4);
                vPpi = U32(input) / 65536.0;
            }
            input.Position = end;
        }
        input.Position = resEnd;

        long layerMaskEnd = End(input, U32(input), input.Length);
        var decodedLayers = new List<PsdDecodedLayer>();
        long totalAllocated = 0;

        if (input.Position < layerMaskEnd)
        {
            uint layerInfoLen = U32(input);
            long layerInfoStart = input.Position;
            long layerInfoEnd = End(input, layerInfoLen, layerMaskEnd);

            // For 16-bit PSDs, inspect global Lr16 blocks FIRST before decoding primary LayerInfo,
            // because Photoshop may leave an 8-bit placeholder in LayerInfo that would fail 16-bit decoding.
            bool loadedFromGlobal = false;
            if (depth == 16 && layerInfoEnd < layerMaskEnd)
            {
                input.Position = layerInfoEnd;
                SkipOptionalGlobalLayerMask(input, layerMaskEnd);
                loadedFromGlobal = TryReadGlobalLayerBlocks(input, layerMaskEnd, depth, onlyLr16: true, decodedLayers, ref totalAllocated);
            }

            if (!loadedFromGlobal && layerInfoLen > 0)
            {
                input.Position = layerInfoStart;
                decodedLayers.AddRange(ReadLayerRecords(input, layerInfoEnd, depth, ref totalAllocated));
            }

            if (decodedLayers.Count == 0 && layerInfoEnd < layerMaskEnd)
            {
                input.Position = layerInfoEnd;
                SkipOptionalGlobalLayerMask(input, layerMaskEnd);
                TryReadGlobalLayerBlocks(input, layerMaskEnd, depth, onlyLr16: false, decodedLayers, ref totalAllocated);
            }
            input.Position = layerMaskEnd;
        }

        return new PsdDocument(width, height, depth, colorMode, hPpi, vPpi, decodedLayers.AsReadOnly());
    }

    private static void SkipOptionalGlobalLayerMask(Stream input, long layerMaskEnd)
    {
        if (layerMaskEnd - input.Position < 4) return;
        long probePos = input.Position;
        string peek = Ascii(input, 4);
        input.Position = probePos;
        if (peek is not ("8BIM" or "8B64"))
        {
            uint gmLen = U32(input);
            input.Position = End(input, gmLen, layerMaskEnd);
        }
    }

    private static bool TryReadGlobalLayerBlocks(
        Stream input, long layerMaskEnd, int depth, bool onlyLr16,
        List<PsdDecodedLayer> target, ref long totalAllocated)
    {
        while (layerMaskEnd - input.Position >= 12)
        {
            string sig = Ascii(input, 4);
            if (sig is not ("8BIM" or "8B64")) break;
            string key = Ascii(input, 4);
            uint len = U32(input);
            long payloadEnd = End(input, len, layerMaskEnd);
            long paddedEnd = Math.Min(layerMaskEnd, payloadEnd + ((len + 3L) & ~3L) - len);
            bool want = key == "Lr16" || (!onlyLr16 && key == "Layr");
            if (want)
            {
                long blockAlloc = 0;
                var layers = ReadLayerRecords(input, payloadEnd, key == "Lr16" ? 16 : depth, ref blockAlloc);
                if (layers.Count > 0)
                {
                    target.Clear();
                    target.AddRange(layers);
                    totalAllocated = blockAlloc;
                    return true;
                }
            }
            long twoPad = Math.Min(layerMaskEnd, payloadEnd + (len & 1L));
            input.Position = twoPad;
            if (layerMaskEnd - input.Position >= 4)
            {
                long p2 = input.Position;
                string nextSig = Ascii(input, 4);
                input.Position = p2;
                if (nextSig is not ("8BIM" or "8B64"))
                    input.Position = paddedEnd;
            }
        }
        return false;
    }

    public static E2SplitResult SplitE2(Stream input)
    {
        var doc = Read(input);
        return SplitE2(doc);
    }

    public static E2SplitResult SplitE2(PsdDocument doc)
    {
        var visible = doc.Layers.Where(l => l.Visible && l.Width > 0 && l.Height > 0).ToList();
        if (visible.Count == 0)
            return new E2SplitResult(null, null, null, doc.Layers.Count);

        PsdDecodedLayer portraitLayer = visible.LastOrDefault(l => l.HasMask)
            ?? visible.OrderByDescending(TransparentFraction).First();

        // Per Adobe PSD binary spec, layers are stored bottom-to-top, so BlitToCanvas paints
        // lower indices first and higher indices on top.
        long retainedBytes = doc.Layers.Sum(l => l.Image.Pixels.LongLength);
        var portraitCanvas = BlitToCanvas(doc.Width, doc.Height, [portraitLayer], ref retainedBytes);
        var bgLayers = visible.Where(l => !ReferenceEquals(l, portraitLayer)).ToList();
        var backgroundCanvas = bgLayers.Count > 0 ? BlitToCanvas(doc.Width, doc.Height, bgLayers, ref retainedBytes) : null;
        return new E2SplitResult(portraitCanvas, backgroundCanvas, portraitLayer.Name, doc.Layers.Count);
    }

    private static double TransparentFraction(PsdDecodedLayer layer)
    {
        var p = layer.Image.Pixels;
        int total = Math.Max(1, p.Length / 4);
        int transparent = 0;
        for (int i = 3; i < p.Length; i += 4)
            if (p[i] < 16) transparent++;
        return (double)transparent / total;
    }

    private static RgbaBuffer BlitToCanvas(int w, int h, IReadOnlyList<PsdDecodedLayer> layers, ref long totalAllocated)
    {
        long bytesNeeded = (long)w * h * 4;
        ReserveBudget(ref totalAllocated, bytesNeeded, "PSD split output canvas");
        var dst = new byte[bytesNeeded];
        foreach (var layer in layers)
        {
            var src = layer.Image.Pixels;
            int lw = layer.Image.Width;
            int lh = layer.Image.Height;
            float op = layer.Opacity / 255f;
            for (int sy = 0; sy < lh; sy++)
            {
                int dy = layer.Top + sy;
                if ((uint)dy >= (uint)h) continue;
                for (int sx = 0; sx < lw; sx++)
                {
                    int dx = layer.Left + sx;
                    if ((uint)dx >= (uint)w) continue;
                    int si = (sy * lw + sx) * 4;
                    float sa = (src[si + 3] / 255f) * op;
                    if (sa <= 0f) continue;
                    int di = (dy * w + dx) * 4;
                    float da = dst[di + 3] / 255f;
                    float oa = sa + da * (1f - sa);
                    if (oa <= 0f) continue;
                    dst[di + 0] = (byte)Math.Clamp(Math.Round((src[si + 0] * sa + dst[di + 0] * da * (1f - sa)) / oa), 0, 255);
                    dst[di + 1] = (byte)Math.Clamp(Math.Round((src[si + 1] * sa + dst[di + 1] * da * (1f - sa)) / oa), 0, 255);
                    dst[di + 2] = (byte)Math.Clamp(Math.Round((src[si + 2] * sa + dst[di + 2] * da * (1f - sa)) / oa), 0, 255);
                    dst[di + 3] = (byte)Math.Clamp(Math.Round(oa * 255f), 0, 255);
                }
            }
        }
        return new RgbaBuffer(w, h, dst);
    }

    private sealed record MaskInfo(int Top, int Left, int Bottom, int Right, byte DefaultColor, bool Disabled, bool RelativeToLayer)
    {
        public long WidthLong => Math.Max(0L, (long)Right - Left);
        public long HeightLong => Math.Max(0L, (long)Bottom - Top);
        public int Width => (int)Math.Min(WidthLong, int.MaxValue);
        public int Height => (int)Math.Min(HeightLong, int.MaxValue);
    }

    private sealed record LayerHeader(
        string Name, int Top, int Left, int Bottom, int Right,
        bool Visible, byte Opacity, bool HasMask, bool HasVectorMask, MaskInfo? PixelMask,
        (short Id, uint Length)[] Channels);

    private static List<PsdDecodedLayer> ReadLayerRecords(Stream input, long sectionEnd, int depth, ref long totalAllocated)
    {
        if (sectionEnd - input.Position < 2) return [];
        int count = Math.Abs((int)unchecked((short)U16(input)));
        if (count * 18L > sectionEnd - input.Position)
            throw new InvalidDataException($"PSD layer count {count} exceeds remaining section bytes.");
        var headers = new List<LayerHeader>(count);
        for (int i = 0; i < count; i++)
        {
            if (sectionEnd - input.Position < 18)
                throw new InvalidDataException("PSD layer record truncated.");
            int top = I32(input);
            int left = I32(input);
            int bottom = I32(input);
            int right = I32(input);
            int chCount = U16(input);
            if (chCount * 6L > sectionEnd - input.Position)
                throw new InvalidDataException($"PSD channel count {chCount} exceeds remaining section bytes.");
            ReserveBudget(ref totalAllocated, chCount * 8L, "PSD channel descriptor table");
            var chs = new (short Id, uint Length)[chCount];
            for (int c = 0; c < chCount; c++)
                chs[c] = (unchecked((short)U16(input)), U32(input));
            Skip(input, 8); // blend sig + key
            byte opacity = (byte)Math.Max(0, input.ReadByte());
            Skip(input, 1); // clipping
            int flags = input.ReadByte();
            bool visible = (flags & 0x02) == 0;
            Skip(input, 1); // filler
            long extraEnd = End(input, U32(input), sectionEnd);

            uint maskLen = U32(input);
            long maskEnd = End(input, maskLen, extraEnd);
            bool hasMask = false;
            bool hasVectorMask = false;
            MaskInfo? pixelMask = null;
            if (maskLen >= 20)
            {
                int mt = I32(input), ml = I32(input), mb = I32(input), mr = I32(input);
                byte defColor = (byte)Math.Max(0, input.ReadByte());
                int mFlags = input.ReadByte();
                bool relativeToLayer = (mFlags & 0x01) != 0;
                bool disabled = (mFlags & 0x02) != 0;
                hasMask = !disabled;
                pixelMask = new MaskInfo(mt, ml, mb, mr, defColor, disabled, relativeToLayer);
            }
            input.Position = maskEnd;

            input.Position = End(input, U32(input), extraEnd); // blending ranges
            string name = ReadPascal(input, 4);
            while (extraEnd - input.Position >= 12)
            {
                string sig = Ascii(input, 4);
                if (sig is not ("8BIM" or "8B64")) break;
                string key = Ascii(input, 4);
                uint sz = U32(input);
                long end = End(input, sz + (sz & 1L), extraEnd);
                if (key == "luni" && sz >= 4)
                {
                    uint chars = U32(input);
                    long nameBytes = chars * 2L;
                    if (chars <= (sz - 4) / 2 && nameBytes <= 1024 * 1024)
                    {
                        ReserveBudget(ref totalAllocated, nameBytes, "PSD Unicode layer name");
                        name = Encoding.BigEndianUnicode.GetString(ReadBytes(input, (int)nameBytes)).TrimEnd('\0');
                    }
                }
                else if (key is "vmsk" or "vsms")
                {
                    hasVectorMask = true;
                }
                input.Position = end;
            }
            input.Position = extraEnd;
            headers.Add(new LayerHeader(name, top, left, bottom, right, visible, opacity, hasMask, hasVectorMask, pixelMask, chs));
        }

        var results = new List<PsdDecodedLayer>(count);
        foreach (var h in headers)
        {
            long wl = Math.Max(0L, (long)h.Right - h.Left);
            long hhl = Math.Max(0L, (long)h.Bottom - h.Top);
            if (wl > MaxDimension || hhl > MaxDimension)
                throw new InvalidDataException($"Layer '{h.Name}' exceeds dimension limit: {wl}x{hhl}.");
            int w = (int)wl;
            int hh = (int)hhl;
            long layerBytes = (long)w * hh * 4;
            ReserveBudget(ref totalAllocated, layerBytes, $"Layer '{h.Name}'");

            var rgba = new byte[layerBytes];
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;

            byte[]? maskPlane = null;
            long maskBytes = 0;
            foreach (var ch in h.Channels)
            {
                long end = End(input, ch.Length, sectionEnd);
                if (ch.Length < 2)
                    throw new InvalidDataException($"Channel {ch.Id} in layer '{h.Name}' is truncated.");

                if (ch.Id == -2 && h.PixelMask is { Disabled: false } pm && pm.Width > 0 && pm.Height > 0)
                {
                    if (pm.Width > MaxDimension || pm.Height > MaxDimension)
                        throw new InvalidDataException("Pixel mask exceeds dimension limit.");
                    long newMaskBytes = (long)pm.Width * pm.Height;
                    // Account for BOTH decodedMask and destination maskPlane being live simultaneously.
                    byte[] decodedMask = DecodeChannel(input, end, pm.Width, pm.Height, depth, totalAllocated + maskBytes + newMaskBytes);
                    long peak = totalAllocated + maskBytes + decodedMask.LongLength;
                    ReserveBudget(ref peak, newMaskBytes, "Pixel mask plane");
                    ReserveBudget(ref totalAllocated, newMaskBytes, "Pixel mask plane");
                    maskBytes += newMaskBytes;
                    int bps = depth == 16 ? 2 : 1;
                    maskPlane = new byte[newMaskBytes];
                    for (int p = 0; p < maskPlane.Length; p++)
                        maskPlane[p] = decodedMask[p * bps];
                }
                else
                {
                    int targetOffset = ch.Id switch { 0 => 0, 1 => 1, 2 => 2, -1 => 3, _ => -1 };
                    if (targetOffset >= 0 && w > 0 && hh > 0)
                    {
                        byte[] decoded = DecodeChannel(input, end, w, hh, depth, totalAllocated);
                        int bps = depth == 16 ? 2 : 1;
                        for (int p = 0; p < w * hh; p++)
                            rgba[p * 4 + targetOffset] = decoded[p * bps];
                    }
                }
                input.Position = end;
            }
            totalAllocated -= maskBytes;

            // Apply pixel mask (-2) into layer alpha (-1) using mask rectangle, relative flag, and defaultColor.
            if (maskPlane is not null && h.PixelMask is { Disabled: false } mask && w > 0 && hh > 0)
            {
                long mw = mask.WidthLong, mh = mask.HeightLong;
                long maskOriginTop = mask.RelativeToLayer ? (long)h.Top + mask.Top : mask.Top;
                long maskOriginLeft = mask.RelativeToLayer ? (long)h.Left + mask.Left : mask.Left;
                for (int ly = 0; ly < hh; ly++)
                {
                    long my = ((long)h.Top + ly) - maskOriginTop;
                    for (int lx = 0; lx < w; lx++)
                    {
                        long mx = ((long)h.Left + lx) - maskOriginLeft;
                        byte mVal = mx >= 0 && mx < mw && my >= 0 && my < mh
                            ? maskPlane[(int)(my * mw + mx)]
                            : mask.DefaultColor;
                        int ai = (ly * w + lx) * 4 + 3;
                        rgba[ai] = (byte)((rgba[ai] * mVal + 127) / 255);
                    }
                }
            }

            results.Add(new PsdDecodedLayer(h.Name, h.Top, h.Left, h.Bottom, h.Right, h.Visible, h.Opacity, h.HasMask,
                new RgbaBuffer(w, hh, rgba), h.HasVectorMask));
        }
        return results;
    }

    private static void ReserveBudget(ref long current, long add, string context)
    {
        if (add < 0 || add > MaxDecodedBytes - current)
            throw new InvalidDataException($"PSD exceeds total memory budget (512 MB) at {context}.");
        current += add;
    }

    private static byte[] DecodeChannel(Stream input, long channelEnd, int width, int height, int depth, long retainedBytes)
    {
        int bytesPerSample = depth == 16 ? 2 : 1;
        int rowBytes = checked(width * bytesPerSample);
        long expectedLong = (long)rowBytes * height;
        long transient = retainedBytes;
        ReserveBudget(ref transient, expectedLong, "channel decode buffer");
        int expected = (int)expectedLong;

        int compression = U16(input);
        long payloadLen = channelEnd - input.Position;
        if (payloadLen < 0)
            throw new InvalidDataException("Truncated channel header.");

        if (compression == 0) // Raw
        {
            if (payloadLen < expected)
                throw new InvalidDataException($"Raw channel truncated: expected {expected}, got {payloadLen}.");
            return ReadBytes(input, expected);
        }
        if (compression == 1) // PackBits RLE
        {
            if (payloadLen < height * 2L)
                throw new InvalidDataException("PackBits row length table is truncated.");
            long rowTableBytes = height * 2L;
            ReserveBudget(ref transient, rowTableBytes, "PackBits row length table");
            var rowLengths = new ushort[height];
            for (int y = 0; y < height; y++) rowLengths[y] = U16(input);
            var outBuf = new byte[expected];
            for (int y = 0; y < height; y++)
            {
                if (rowLengths[y] > channelEnd - input.Position)
                    throw new InvalidDataException($"PackBits row {y} extends beyond channel boundary.");
                long rowPeak = transient;
                ReserveBudget(ref rowPeak, rowLengths[y], "PackBits row buffer");
                var packed = ReadBytes(input, rowLengths[y]);
                UnpackRow(packed, outBuf.AsSpan(y * rowBytes, rowBytes));
            }
            return outBuf;
        }
        if (compression is 2 or 3) // ZIP / ZIP prediction
        {
            ReserveBudget(ref transient, payloadLen, "ZIP compressed channel buffer");
            var compressed = ReadBytes(input, checked((int)payloadLen));
            var data = new byte[expected];
            using var ms = new MemoryStream(compressed);
            using var z = new ZLibStream(ms, CompressionMode.Decompress);
            int offset = 0;
            while (offset < expected)
            {
                int r = z.Read(data, offset, expected - offset);
                if (r == 0)
                    throw new InvalidDataException($"ZIP channel truncated: expected {expected}, got {offset}.");
                offset += r;
            }
            // Verify there are no trailing uncompressed bytes exceeding declared channel size.
            if (z.ReadByte() != -1)
                throw new InvalidDataException("ZIP channel exceeded expected uncompressed byte count.");

            if (compression == 3)
                for (int y = 0; y < height; y++) UndoPrediction(data.AsSpan(y * rowBytes, rowBytes), depth);
            return data;
        }
        throw new InvalidDataException($"Unsupported PSD compression type: {compression}.");
    }

    private static void UnpackRow(ReadOnlySpan<byte> packed, Span<byte> row)
    {
        int src = 0, dst = 0;
        while (src < packed.Length && dst < row.Length)
        {
            sbyte code = unchecked((sbyte)packed[src++]);
            if (code == -128) continue;
            int count = code >= 0 ? code + 1 : 1 - code;
            int encodedCount = code >= 0 ? count : 1;
            if (encodedCount > packed.Length - src || count > row.Length - dst)
                throw new InvalidDataException("Invalid PackBits run.");
            if (code >= 0) packed.Slice(src, count).CopyTo(row.Slice(dst, count));
            else row.Slice(dst, count).Fill(packed[src]);
            src += encodedCount;
            dst += count;
        }
        if (dst != row.Length) throw new InvalidDataException("Truncated PackBits row.");
    }

    private static void UndoPrediction(Span<byte> row, int depth)
    {
        if (depth == 8)
        {
            for (int x = 1; x < row.Length; x++) row[x] = unchecked((byte)(row[x] + row[x - 1]));
            return;
        }
        for (int x = 2; x < row.Length; x += 2)
        {
            ushort prev = BinaryPrimitives.ReadUInt16BigEndian(row[(x - 2)..]);
            ushort delta = BinaryPrimitives.ReadUInt16BigEndian(row[x..]);
            BinaryPrimitives.WriteUInt16BigEndian(row[x..], unchecked((ushort)(prev + delta)));
        }
    }

    private static string ReadPascal(Stream input, int alignment)
    {
        int size = input.ReadByte();
        if (size < 0) throw new EndOfStreamException();
        string value = Ascii(input, size);
        Skip(input, (alignment - (size + 1) % alignment) % alignment);
        return value;
    }

    private static string Ascii(Stream input, int size) => Encoding.ASCII.GetString(ReadBytes(input, size));
    private static byte[] ReadBytes(Stream input, int size)
    {
        var bytes = new byte[size];
        input.ReadExactly(bytes);
        return bytes;
    }
    private static ushort U16(Stream input)
    {
        Span<byte> b = stackalloc byte[2];
        input.ReadExactly(b);
        return BinaryPrimitives.ReadUInt16BigEndian(b);
    }
    private static int I32(Stream input) => unchecked((int)U32(input));
    private static uint U32(Stream input)
    {
        Span<byte> b = stackalloc byte[4];
        input.ReadExactly(b);
        return BinaryPrimitives.ReadUInt32BigEndian(b);
    }
    private static long End(Stream s, long size, long limit) =>
        size >= 0 && size <= limit - s.Position ? s.Position + size : throw new InvalidDataException("PSD section overflow.");
    private static void Skip(Stream s, long size) => s.Position = End(s, size, s.Length);
}
