using System.Buffers.Binary;
using System.Text;

namespace Merch.Psd;

public enum PsdCompression { Raw, PackBits, Zip, ZipPrediction }
public sealed record PsdChannel(short Id, PsdCompression Compression);
public sealed record PsdLayer(string Name, int Top, int Left, int Bottom, int Right, IReadOnlyList<PsdChannel> Channels)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public sealed record PsdInfo(int Version, int Width, int Height, int BitDepth, int ChannelCount,
    int ColorMode, double? HorizontalPpi, double? VerticalPpi, IReadOnlyList<PsdLayer> Layers,
    PsdCompression CompositeCompression);

public static class PsdInspector
{
    public static PsdInfo Read(Stream input)
    {
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("PSD input must be readable and seekable.", nameof(input));
        if (Ascii(input, 4) != "8BPS" || U16(input) != 1)
            throw new InvalidDataException("Expected an 8BPS version 1 file.");
        Skip(input, 6);
        int channels = U16(input);
        int height = I32(input);
        int width = I32(input);
        int depth = U16(input);
        int mode = U16(input);
        Skip(input, U32(input));

        long resourcesEnd = End(input, U32(input), input.Length);
        double? horizontal = null;
        double? vertical = null;
        while (input.Position < resourcesEnd)
        {
            if (Ascii(input, 4) != "8BIM")
                throw new InvalidDataException("Invalid image resource signature.");
            int id = U16(input);
            ReadPascal(input, 2);
            uint size = U32(input);
            long end = End(input, size + (size & 1L), resourcesEnd);
            if (id == 0x03ED && size >= 16)
            {
                horizontal = U32(input) / 65536.0;
                Skip(input, 4);
                vertical = U32(input) / 65536.0;
            }
            input.Position = end;
        }

        long layerMaskEnd = End(input, U32(input), input.Length);
        var layers = new List<PsdLayer>();
        if (input.Position < layerMaskEnd)
        {
            uint layerInfoLen = U32(input);
            long layerInfoStart = input.Position;
            long layerInfoEnd = End(input, layerInfoLen, layerMaskEnd);

            bool loadedFromGlobal = false;
            if (depth == 16 && layerInfoEnd < layerMaskEnd)
            {
                input.Position = layerInfoEnd;
                SkipOptionalGlobalLayerMask(input, layerMaskEnd);
                loadedFromGlobal = TryReadGlobalLayerMetadata(input, layerMaskEnd, onlyLr16: true, layers);
            }

            if (!loadedFromGlobal && input.Position != layerInfoStart)
                input.Position = layerInfoStart;
            if (!loadedFromGlobal && layerInfoLen > 0)
                ReadLayerInfoMetadata(input, layerInfoEnd, layers);

            if (layers.Count == 0 && layerInfoEnd < layerMaskEnd)
            {
                input.Position = layerInfoEnd;
                SkipOptionalGlobalLayerMask(input, layerMaskEnd);
                TryReadGlobalLayerMetadata(input, layerMaskEnd, onlyLr16: false, layers);
            }
        }

        input.Position = layerMaskEnd;
        return new PsdInfo(1, width, height, depth, channels, mode, horizontal, vertical,
            layers.AsReadOnly(), (PsdCompression)U16(input));
    }

    private static void ReadLayerInfoMetadata(Stream input, long layerEnd, List<PsdLayer> layers)
    {
        if (layerEnd - input.Position < 2) return;
        int count = Math.Abs((int)unchecked((short)U16(input)));
        if (count * 18L > layerEnd - input.Position)
            throw new InvalidDataException($"PSD layer count {count} exceeds remaining section bytes.");
        var records = new List<(PsdLayer Layer, (short Id, uint Length)[] Channels)>(count);
        for (int i = 0; i < count; i++)
            records.Add(ReadLayer(input, layerEnd));
        foreach (var record in records)
        {
            var types = new List<PsdChannel>(record.Channels.Length);
            foreach (var channel in record.Channels)
            {
                if (channel.Length < 2)
                    throw new InvalidDataException("Missing layer channel compression.");
                long end = End(input, channel.Length, layerEnd);
                types.Add(new PsdChannel(channel.Id, (PsdCompression)U16(input)));
                input.Position = end;
            }
            layers.Add(record.Layer with { Channels = types.AsReadOnly() });
        }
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

    private static bool TryReadGlobalLayerMetadata(Stream input, long layerMaskEnd, bool onlyLr16, List<PsdLayer> layers)
    {
        while (layerMaskEnd - input.Position >= 12)
        {
            string sig = Ascii(input, 4);
            if (sig is not ("8BIM" or "8B64")) break;
            string key = Ascii(input, 4);
            uint len = U32(input);
            long payloadEnd = End(input, len, layerMaskEnd);
            long paddedEnd = Math.Min(layerMaskEnd, payloadEnd + ((len + 3L) & ~3L) - len);
            if (key == "Lr16" || (!onlyLr16 && key == "Layr"))
            {
                var found = new List<PsdLayer>();
                ReadLayerInfoMetadata(input, payloadEnd, found);
                if (found.Count > 0)
                {
                    layers.Clear();
                    layers.AddRange(found);
                    return true;
                }
            }
            input.Position = Math.Min(layerMaskEnd, payloadEnd + (len & 1L));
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

    private static (PsdLayer Layer, (short Id, uint Length)[] Channels) ReadLayer(Stream input, long layerEnd)
    {
        if (layerEnd - input.Position < 18)
            throw new InvalidDataException("PSD layer record truncated.");
        int top = I32(input);
        int left = I32(input);
        int bottom = I32(input);
        int right = I32(input);
        int chCount = U16(input);
        if (chCount * 6L > layerEnd - input.Position)
            throw new InvalidDataException($"PSD channel count {chCount} exceeds remaining section bytes.");
        var channels = new (short Id, uint Length)[chCount];
        for (int i = 0; i < channels.Length; i++)
            channels[i] = (unchecked((short)U16(input)), U32(input));

        Skip(input, 12);
        long extraEnd = End(input, U32(input), layerEnd);
        input.Position = End(input, U32(input), extraEnd);
        input.Position = End(input, U32(input), extraEnd);
        string name = ReadPascal(input, 4);
        while (extraEnd - input.Position >= 12)
        {
            string signature = Ascii(input, 4);
            if (signature is not ("8BIM" or "8B64"))
                break;
            string key = Ascii(input, 4);
            uint size = U32(input);
            long end = End(input, size + (size & 1L), extraEnd);
            if (key == "luni" && size >= 4)
            {
                uint chars = U32(input);
                long byteCount = chars * 2L;
                if (chars > (size - 4) / 2 || byteCount > 1024 * 1024)
                    throw new InvalidDataException("Invalid Unicode layer name length.");
                name = Encoding.BigEndianUnicode.GetString(ReadBytes(input, (int)byteCount)).TrimEnd('\0');
            }
            input.Position = end;
        }
        input.Position = extraEnd;
        return (new PsdLayer(name, top, left, bottom, right, []), channels);
    }

    private static string ReadPascal(Stream input, int alignment)
    {
        int size = input.ReadByte();
        if (size < 0)
            throw new EndOfStreamException();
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
        Span<byte> bytes = stackalloc byte[2];
        input.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt16BigEndian(bytes);
    }

    private static int I32(Stream input) => unchecked((int)U32(input));

    private static uint U32(Stream input)
    {
        Span<byte> bytes = stackalloc byte[4];
        input.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static long End(Stream stream, long size, long limit) =>
        size >= 0 && size <= limit - stream.Position
            ? stream.Position + size
            : throw new InvalidDataException("PSD block extends beyond its enclosing section.");

    private static void Skip(Stream stream, long size) => stream.Position = End(stream, size, stream.Length);
}
