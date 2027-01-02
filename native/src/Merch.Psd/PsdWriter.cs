using System.Buffers.Binary;
using System.Text;
using Merch.Core;

namespace Merch.Psd;

public static class PsdWriter
{
    public const int PixelsPerInch = 600;
    private static readonly int[] ChannelIds = [-1, 0, 1, 2];

    // Layers are supplied in Adobe PSD binary order: bottom to top.
    public static void Write(Stream destination, RgbaBuffer composite, IReadOnlyList<RenderedLayer> layers, int dpi = 600)
    {
        if (!destination.CanWrite || !destination.CanSeek)
            throw new ArgumentException("PSD output must be writable and seekable.", nameof(destination));
        Validate(composite);
        if (layers.Count > short.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(layers));
        long estLayerBytes = 0;
        foreach (var layer in layers)
        {
            Validate(layer.Buffer);
            _ = checked(layer.OffsetX + layer.Width);
            _ = checked(layer.OffsetY + layer.Height);
            long w = layer.Width, h = layer.Height;
            // Conservative upper bound: PackBits worst-case + 2-byte row table + record metadata per 4 channels
            long planeWorst = h * 2L + h * (w + (w + 127L) / 128L + 2L) + 16L;
            long nameBytes = Math.Max(4, Encoding.BigEndianUnicode.GetByteCount(layer.Name)) + 300L;
            estLayerBytes += planeWorst * 4L + nameBytes;
            if (estLayerBytes > int.MaxValue - 64 * 1024)
                throw new InvalidDataException("PSD v1 layer section exceeds 2 GiB safety limit.");
        }

        Text(destination, "8BPS");
        U16(destination, 1);
        destination.Write(new byte[6]);
        U16(destination, 3);
        I32(destination, composite.Height);
        I32(destination, composite.Width);
        U16(destination, 8);
        U16(destination, 3);
        I32(destination, 0);

        I32(destination, 28);
        Text(destination, "8BIM");
        U16(destination, 0x03ED);
        U16(destination, 0);
        I32(destination, 16);
        int safeDpi = Math.Clamp(dpi, 72, 1200);
        for (int i = 0; i < 2; i++)
        {
            I32(destination, safeDpi << 16);
            U16(destination, 1);
            U16(destination, 1);
        }

        var section = Reserve(destination);
        var layerInfo = Reserve(destination);
        U16(destination, layers.Count);
        var channelLengths = new long[layers.Count, 4];
        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            I32(destination, layer.OffsetY);
            I32(destination, layer.OffsetX);
            I32(destination, layer.OffsetY + layer.Height);
            I32(destination, layer.OffsetX + layer.Width);
            U16(destination, 4);
            for (int c = 0; c < 4; c++)
            {
                U16(destination, ChannelIds[c]);
                channelLengths[i, c] = Reserve(destination);
            }
            Text(destination, "8BIMnorm");
            destination.Write([255, 0, (byte)(layer.Role is LayerRole.WhiteInkBack or LayerRole.Back ? 2 : 0), 0]);
            var extra = Reserve(destination);
            I32(destination, 0);
            I32(destination, 0);
            var ascii = Encoding.ASCII.GetBytes(layer.Name);
            int count = Math.Min(255, ascii.Length);
            destination.WriteByte((byte)count);
            destination.Write(ascii.AsSpan(0, count));
            Pad(destination, count + 1, 4);
            Text(destination, "8BIMluni");
            var unicode = Encoding.BigEndianUnicode.GetBytes(layer.Name);
            I32(destination, checked(4 + unicode.Length));
            I32(destination, unicode.Length / 2);
            destination.Write(unicode);
            Pad(destination, unicode.Length, 2);
            Finish(destination, extra);
        }

        for (int i = 0; i < layers.Count; i++)
            for (int c = 0; c < 4; c++)
            {
                long start = destination.Position;
                U16(destination, 1);
                WritePlaneRle(destination, layers[i].Buffer, c == 0 ? 3 : c - 1);
                Patch(destination, channelLengths[i, c], checked((int)(destination.Position - start)));
            }

        Pad(destination, destination.Position - layerInfo - 4, 2);
        Finish(destination, layerInfo);
        I32(destination, 0);
        Finish(destination, section);

        U16(destination, 0);
        var row = new byte[composite.Width];
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < composite.Height; y++)
            {
                for (int x = 0; x < row.Length; x++)
                {
                    int pixel = (y * row.Length + x) * 4;
                    int alpha = composite.Pixels[pixel + 3];
                    row[x] = (byte)((composite.Pixels[pixel + c] * alpha + 255 * (255 - alpha) + 127) / 255);
                }
                destination.Write(row);
            }
    }

    private static void Validate(RgbaBuffer buffer)
    {
        if (buffer.Width is < 1 or > 30000 || buffer.Height is < 1 or > 30000 ||
            buffer.Pixels.LongLength != (long)buffer.Width * buffer.Height * 4)
            throw new ArgumentException("Invalid PSD v1 RGBA buffer.");
    }

    private static void WritePlaneRle(Stream stream, RgbaBuffer buffer, int channel)
    {
        var row = new byte[buffer.Width];
        // Each packet consumes at least one input byte and adds at most one header byte.
        var encoded = new byte[buffer.Width * 2];
        var lengths = new byte[buffer.Height * 2];
        long table = stream.Position;
        stream.Write(lengths);
        for (int y = 0; y < buffer.Height; y++)
        {
            for (int x = 0; x < row.Length; x++)
                row[x] = buffer.Pixels[(y * row.Length + x) * 4 + channel];
            int length = PackRow(encoded, row);
            stream.Write(encoded, 0, length);
            BinaryPrimitives.WriteUInt16BigEndian(lengths.AsSpan(y * 2), checked((ushort)length));
        }
        long end = stream.Position;
        stream.Position = table;
        stream.Write(lengths);
        stream.Position = end;
    }

    private static int PackRow(Span<byte> output, ReadOnlySpan<byte> row)
    {
        int index = 0, written = 0;
        while (index < row.Length)
        {
            int limit = Math.Min(index + 128, row.Length);
            byte value = row[index];
            if (StartsRun(row, index))
            {
                int different = row[(index + 3)..limit].IndexOfAnyExcept(value);
                int run = different < 0 ? limit - index : 3 + different;
                output[written++] = unchecked((byte)(1 - run));
                output[written++] = value;
                index += run;
                continue;
            }

            int start = index++;
            while (index < limit && !StartsRun(row, index)) index++;
            output[written++] = (byte)(index - start - 1);
            row[start..index].CopyTo(output[written..]);
            written += index - start;
        }
        return written;
    }

    private static bool StartsRun(ReadOnlySpan<byte> row, int i) =>
        i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2];

    private static void Text(Stream stream, string text) => stream.Write(Encoding.ASCII.GetBytes(text));
    private static void U16(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, unchecked((ushort)value));
        stream.Write(bytes);
    }

    private static void I32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static long Reserve(Stream stream)
    {
        long position = stream.Position;
        I32(stream, 0);
        return position;
    }

    private static void Finish(Stream stream, long position) =>
        Patch(stream, position, checked((int)(stream.Position - position - 4)));

    private static void Patch(Stream stream, long position, int length)
    {
        long end = stream.Position;
        stream.Position = position;
        I32(stream, length);
        stream.Position = end;
    }

    private static void Pad(Stream stream, long length, int alignment)
    {
        for (long i = length % alignment; i != 0 && i < alignment; i++)
            stream.WriteByte(0);
    }
}
