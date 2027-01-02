using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SkiaSharp;

namespace Merch.Rendering;

/// <summary>
/// True streaming row-by-row PNG decoder &amp; premultiplied box downsampler powered by .NET ZLibStream.
/// Avoids Skia m119's lack of PNG scanline decoding, cutting 20000×20000 PNG peak RAM
/// from ~1.5 GiB down to ~20–36 MiB (single 80 KiB row buffer + target proxy!).
/// Handles non-interlaced 8-bit Grayscale (0), RGB (2), GrayAlpha (4), and RGBA (6).
/// Returns null for Adam7 interlaced, 16-bit, palette, or unusual PNGs so caller falls back to SKCodec.
/// </summary>
internal static class PngStreamDownsampler
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static SKBitmap? TryDecode(Stream stream, int maxEdge)
    {
        if (maxEdge <= 0 || !stream.CanSeek) return null;
        long startPos = stream.Position;
        try
        {
            Span<byte> sig = stackalloc byte[8];
            if (ReadExact(stream, sig) != 8 || !sig.SequenceEqual(Signature))
                return null;

            int srcW = 0, srcH = 0, bitDepth = 0, colorType = 0, interlace = 0;
            bool gotIhdr = false, gotIend = false;
            bool hasTrns = false;
            ushort trnsR = 0, trnsG = 0, trnsB = 0;
            var idatSegments = new List<long>();

            Span<byte> chunkHdr = stackalloc byte[8];
            Span<byte> crcSkip = stackalloc byte[4];
            Span<byte> ihdr = stackalloc byte[13];
            Span<byte> trnsBuf = stackalloc byte[6];
            while (ReadExact(stream, chunkHdr) == 8)
            {
                uint len = BinaryPrimitives.ReadUInt32BigEndian(chunkHdr[..4]);
                uint type = BinaryPrimitives.ReadUInt32BigEndian(chunkHdr[4..]);
                long dataPos = stream.Position;

                if (type == 0x49484452) // IHDR
                {
                    if (len != 13 || gotIhdr) return null;
                    if (ReadExact(stream, ihdr) != 13) return null;
                    if (ReadExact(stream, crcSkip) != 4) return null;
                    if (!VerifyChunkCrc(chunkHdr[4..], ihdr, crcSkip)) return null;
                    uint rawW = BinaryPrimitives.ReadUInt32BigEndian(ihdr[..4]);
                    uint rawH = BinaryPrimitives.ReadUInt32BigEndian(ihdr[4..8]);
                    if (rawW == 0 || rawH == 0 || rawW > int.MaxValue || rawH > int.MaxValue) return null;
                    srcW = (int)rawW;
                    srcH = (int)rawH;
                    bitDepth = ihdr[8];
                    colorType = ihdr[9];
                    byte compression = ihdr[10];
                    byte filter = ihdr[11];
                    interlace = ihdr[12];
                    gotIhdr = true;

                    if (bitDepth != 8 || compression != 0 || filter != 0 || interlace != 0)
                        return null;
                    if (colorType is not (0 or 2 or 4 or 6))
                        return null;
                    if (Math.Max(srcW, srcH) <= maxEdge)
                        return null; // Small enough for regular SKCodec fast path
                    continue;
                }
                else if (type == 0x74524E53) // tRNS transparency key
                {
                    if (!gotIhdr) return null;
                    if (colorType == 0 && len == 2 && ReadExact(stream, trnsBuf[..2]) == 2)
                    {
                        hasTrns = true;
                        trnsR = BinaryPrimitives.ReadUInt16BigEndian(trnsBuf[..2]);
                    }
                    else if (colorType == 2 && len == 6 && ReadExact(stream, trnsBuf) == 6)
                    {
                        hasTrns = true;
                        trnsR = BinaryPrimitives.ReadUInt16BigEndian(trnsBuf[..2]);
                        trnsG = BinaryPrimitives.ReadUInt16BigEndian(trnsBuf[2..4]);
                        trnsB = BinaryPrimitives.ReadUInt16BigEndian(trnsBuf[4..6]);
                    }
                    else
                    {
                        stream.Seek(len, SeekOrigin.Current);
                    }
                }
                else if (type == 0x49444154) // IDAT
                {
                    if (!gotIhdr) return null;
                    idatSegments.Add(dataPos);
                    idatSegments.Add(len);
                    stream.Seek(len, SeekOrigin.Current);
                }
                else if (type == 0x49454E44) // IEND
                {
                    if (len != 0) return null;
                    if (ReadExact(stream, crcSkip) != 4) return null;
                    if (BinaryPrimitives.ReadUInt32BigEndian(crcSkip) != 0xAE426082U) return null;
                    gotIend = true;
                    break;
                }
                else
                {
                    stream.Seek(len, SeekOrigin.Current);
                }
                if (ReadExact(stream, crcSkip) != 4) return null;
            }

            if (!gotIhdr || !gotIend || idatSegments.Count == 0) return null;

            int bpp = colorType switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
            long rowBytesLong = (long)srcW * bpp;
            if (rowBytesLong <= 0 || rowBytesLong > 256L * 1024 * 1024) return null;
            int rowBytes = (int)rowBytesLong;
            double scale = maxEdge / (double)Math.Max(srcW, srcH);
            int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
            int dstH = Math.Max(1, (int)Math.Round(srcH * scale));

            var prevRow = new byte[rowBytes];
            var curRow = new byte[rowBytes];
            var accR = new ulong[dstW];
            var accG = new ulong[dstW];
            var accB = new ulong[dstW];
            var accA = new ulong[dstW];
            var accCnt = new ulong[dstW];
            var xMap = new int[srcW];
            for (int x = 0; x < srcW; x++)
                xMap[x] = (int)((long)x * dstW / srcW);

            var dst = new SKBitmap(new SKImageInfo(dstW, dstH, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            bool ok = false;
            try
            {
                var dstSpan = dst.GetPixelSpan();
                var dstWrite = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(dstSpan), dstSpan.Length);
                int dstStride = dst.RowBytes;
                int curDstY = 0;

                using var idatStream = new MultiSliceStream(stream, idatSegments);
                using var zlib = new ZLibStream(idatStream, CompressionMode.Decompress, leaveOpen: true);

                for (int sy = 0; sy < srcH; sy++)
                {
                    int filterType = zlib.ReadByte();
                    if (filterType < 0 || filterType > 4) return null;
                    if (ReadExact(zlib, curRow) != rowBytes) return null;
                    UnfilterRow((byte)filterType, curRow, prevRow, bpp);

                    int dy = (int)((long)sy * dstH / srcH);
                    if (dy != curDstY)
                    {
                        FlushAccumRow(curDstY, dstW, dstStride, dstWrite, accR, accG, accB, accA, accCnt);
                        curDstY = dy;
                    }

                    AccumulateRow(curRow, srcW, colorType, hasTrns, trnsR, trnsG, trnsB, xMap, accR, accG, accB, accA, accCnt);

                    // Swap prev/cur with zero allocation
                    (prevRow, curRow) = (curRow, prevRow);
                }
                // Ensure zlib stream ends cleanly with no trailing corrupt/extra data.
                if (zlib.ReadByte() != -1) return null;
                if (!idatStream.IsAtEnd) return null;
                FlushAccumRow(Math.Min(curDstY, dstH - 1), dstW, dstStride, dstWrite, accR, accG, accB, accA, accCnt);
                dst.NotifyPixelsChanged();
                ok = true;
                return dst;
            }
            finally
            {
                if (!ok) dst.Dispose();
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            stream.Position = startPos;
        }
    }

    private static void AccumulateRow(byte[] row, int srcW, int colorType,
        bool hasTrns, ushort trnsR, ushort trnsG, ushort trnsB, int[] xMap,
        ulong[] accR, ulong[] accG, ulong[] accB, ulong[] accA, ulong[] accCnt)
    {
        if (colorType == 6) // RGBA
        {
            int off = 0;
            for (int x = 0; x < srcW; x++, off += 4)
            {
                int dx = xMap[x];
                ulong a = row[off + 3];
                accA[dx] += a;
                accCnt[dx]++;
                if (a > 0)
                {
                    accR[dx] += row[off] * a;
                    accG[dx] += row[off + 1] * a;
                    accB[dx] += row[off + 2] * a;
                }
            }
        }
        else if (colorType == 2) // RGB (+ optional tRNS key)
        {
            int off = 0;
            for (int x = 0; x < srcW; x++, off += 3)
            {
                int dx = xMap[x];
                accCnt[dx]++;
                byte r = row[off], g = row[off + 1], b = row[off + 2];
                if (hasTrns && r == trnsR && g == trnsG && b == trnsB)
                    continue;
                accA[dx] += 255ul;
                accR[dx] += r * 255ul;
                accG[dx] += g * 255ul;
                accB[dx] += b * 255ul;
            }
        }
        else if (colorType == 4) // GrayAlpha
        {
            int off = 0;
            for (int x = 0; x < srcW; x++, off += 2)
            {
                int dx = xMap[x];
                ulong a = row[off + 1];
                ulong g = row[off];
                accA[dx] += a;
                accCnt[dx]++;
                if (a > 0)
                {
                    ulong ga = g * a;
                    accR[dx] += ga;
                    accG[dx] += ga;
                    accB[dx] += ga;
                }
            }
        }
        else // Grayscale (+ optional tRNS key)
        {
            for (int x = 0; x < srcW; x++)
            {
                int dx = xMap[x];
                accCnt[dx]++;
                byte g = row[x];
                if (hasTrns && g == trnsR)
                    continue;
                accA[dx] += 255ul;
                ulong ga = g * 255ul;
                accR[dx] += ga;
                accG[dx] += ga;
                accB[dx] += ga;
            }
        }
    }

    private static void FlushAccumRow(int dy, int dstW, int dstStride, Span<byte> outSpan,
        ulong[] accR, ulong[] accG, ulong[] accB, ulong[] accA, ulong[] accCnt)
    {
        int outOff = dy * dstStride;
        for (int dx = 0; dx < dstW; dx++)
        {
            ulong cnt = accCnt[dx];
            if (cnt == 0) continue;
            ulong sumA = accA[dx];
            byte a = (byte)Math.Min(255ul, (sumA + (cnt >> 1)) / cnt);
            if (sumA > 0)
            {
                outSpan[outOff + dx * 4] = (byte)Math.Min(255ul, (accR[dx] + (sumA >> 1)) / sumA);
                outSpan[outOff + dx * 4 + 1] = (byte)Math.Min(255ul, (accG[dx] + (sumA >> 1)) / sumA);
                outSpan[outOff + dx * 4 + 2] = (byte)Math.Min(255ul, (accB[dx] + (sumA >> 1)) / sumA);
            }
            outSpan[outOff + dx * 4 + 3] = a;
        }
        Array.Clear(accR);
        Array.Clear(accG);
        Array.Clear(accB);
        Array.Clear(accA);
        Array.Clear(accCnt);
    }

    private static void UnfilterRow(byte filter, byte[] cur, byte[] prev, int bpp)
    {
        int len = cur.Length;
        switch (filter)
        {
            case 0: return;
            case 1: // Sub
                for (int i = bpp; i < len; i++)
                    cur[i] = unchecked((byte)(cur[i] + cur[i - bpp]));
                break;
            case 2: // Up
                for (int i = 0; i < len; i++)
                    cur[i] = unchecked((byte)(cur[i] + prev[i]));
                break;
            case 3: // Average
                for (int i = 0; i < len; i++)
                {
                    int left = i >= bpp ? cur[i - bpp] : 0;
                    cur[i] = unchecked((byte)(cur[i] + ((left + prev[i]) >> 1)));
                }
                break;
            case 4 when bpp == 4 && Vector128.IsHardwareAccelerated:
                UnfilterPaethRgba(cur, prev);
                break;
            case 4: // Paeth
                for (int i = 0; i < len; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0;
                    int b = prev[i];
                    int c = i >= bpp ? prev[i - bpp] : 0;
                    int p = a + b - c;
                    int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    int pr = (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
                    cur[i] = unchecked((byte)(cur[i] + pr));
                }
                break;
        }
    }

    // Left depends on the previous pixel. Process its four channels together, using
    // signed 16-bit intermediates for distances and byte addition for PNG wraparound.
    private static void UnfilterPaethRgba(Span<byte> current, ReadOnlySpan<byte> previous)
    {
        var row = MemoryMarshal.Cast<byte, uint>(current);
        var above = MemoryMarshal.Cast<byte, uint>(previous);
        var left = Vector128<short>.Zero;
        var upperLeft = Vector128<short>.Zero;
        for (int i = 0; i < row.Length; i++)
        {
            var up = Vector128.WidenLower(Vector128.CreateScalar(above[i]).AsByte()).AsInt16();
            var dx = up - upperLeft;
            var dy = left - upperLeft;
            var pa = Vector128.Abs(dx);
            var pb = Vector128.Abs(dy);
            var pc = Vector128.Abs(dx + dy);
            var closest = Vector128.Min(Vector128.Min(pa, pb), pc);
            // Preserve the PNG tie order: left, then above, then upper left.
            var prediction = Vector128.ConditionalSelect(Vector128.Equals(closest, pa), left,
                Vector128.ConditionalSelect(Vector128.Equals(closest, pb), up, upperLeft));
            var delta = Vector128.WidenLower(Vector128.CreateScalar(row[i]).AsByte());
            left = (prediction.AsByte() + delta.AsByte()).AsInt16();
            row[i] = Vector128.Narrow(left.AsUInt16(), Vector128<ushort>.Zero).AsUInt32().ToScalar();
            upperLeft = up;
        }
    }

    private static int ReadExact(Stream s, Span<byte> dst)
    {
        int total = 0;
        while (total < dst.Length)
        {
            int n = s.Read(dst[total..]);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static bool VerifyChunkCrc(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data, ReadOnlySpan<byte> expectedCrc)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in typeBytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320U : crc >> 1;
        }
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320U : crc >> 1;
        }
        return ~crc == BinaryPrimitives.ReadUInt32BigEndian(expectedCrc);
    }

    private sealed class MultiSliceStream(Stream inner, List<long> segs) : Stream
    {
        private int _segIdx;
        private long _segRemaining;

        public bool IsAtEnd => _segRemaining == 0 && _segIdx >= segs.Count;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            while (_segRemaining == 0)
            {
                if (_segIdx >= segs.Count) return 0;
                long pos = segs[_segIdx];
                long len = segs[_segIdx + 1];
                _segIdx += 2;
                inner.Position = pos;
                _segRemaining = len;
            }
            int toRead = (int)Math.Min(buffer.Length, _segRemaining);
            int n = inner.Read(buffer[..toRead]);
            if (n <= 0) return 0;
            _segRemaining -= n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
