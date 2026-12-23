using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

internal static class Raster
{
    internal static SKBitmap Draw(int width, int height, Action<SKCanvas> draw)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            draw(canvas);
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static RgbaBuffer GetBuffer(SKBitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        int stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var image = SKImage.FromBitmap(bitmap);
            if (!image.ReadPixels(info, handle.AddrOfPinnedObject(), stride, 0, 0))
                throw new InvalidOperationException("Could not read Skia pixels.");
        }
        finally
        {
            handle.Free();
        }
        return new RgbaBuffer(width, height, pixels);
    }

    internal static RgbaBuffer GetBufferScaled(SKBitmap bitmap, int maxEdge)
    {
        int maxDim = Math.Max(bitmap.Width, bitmap.Height);
        if (maxEdge <= 0 || maxDim <= maxEdge)
            return GetBuffer(bitmap);
        float scale = maxEdge / (float)maxDim;
        int w = Math.Max(1, (int)MathF.Round(bitmap.Width * scale));
        int h = Math.Max(1, (int)MathF.Round(bitmap.Height * scale));
        using var scaled = Draw(w, h, canvas =>
        {
            using var img = SKImage.FromBitmap(bitmap);
            canvas.DrawImage(img, SKRect.Create(w, h), new SKSamplingOptions(SKFilterMode.Linear));
        });
        return GetBuffer(scaled);
    }

    internal static SKBitmap Crop(SKBitmap bitmap, int left, int width) =>
        Draw(width, bitmap.Height, canvas => canvas.DrawBitmap(bitmap, -left, 0));

    internal static void PaintBitmap(SKCanvas canvas, SKBitmap bitmap, SKRect target, SKPaint? paint = null)
    {
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, target, new SKSamplingOptions(SKFilterMode.Linear), paint);
    }
}

public static class PngExport
{
    public static RgbaBuffer DarkSheet(RgbaBuffer front, RgbaBuffer back)
    {
        int width = checked(front.Width + back.Width);
        int height = Math.Max(front.Height, back.Height);
        var pixels = new byte[checked(width * height * 4)];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 25;
            pixels[i + 1] = 28;
            pixels[i + 2] = 36;
            pixels[i + 3] = 255;
        }
        Composite(front, 0);
        Composite(back, front.Width);
        return new RgbaBuffer(width, height, pixels);

        void Composite(RgbaBuffer source, int offset)
        {
            for (int y = 0; y < source.Height; y++)
                for (int x = 0; x < source.Width; x++)
                {
                    int from = (y * source.Width + x) * 4;
                    int to = (y * width + x + offset) * 4;
                    int alpha = source.Pixels[from + 3];
                    for (int c = 0; c < 3; c++)
                        pixels[to + c] = (byte)((source.Pixels[from + c] * alpha + pixels[to + c] * (255 - alpha) + 127) / 255);
                }
        }
    }

    public static void Write(Stream destination, RgbaBuffer buffer, int dpi = 600)
    {
        if (dpi <= 0)
            throw new ArgumentOutOfRangeException(nameof(dpi));
        double ppmDouble = Math.Round(dpi / 0.0254);
        if (!double.IsFinite(ppmDouble) || ppmDouble < 1 || ppmDouble > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI is outside valid PNG pHYs range.");
        uint ppm = (uint)ppmDouble;
        if (buffer.Width < 1 || buffer.Height < 1 || buffer.Pixels.LongLength != (long)buffer.Width * buffer.Height * 4)
            throw new ArgumentException("Invalid RGBA buffer.", nameof(buffer));

        // Build pHYs chunk before writing any bytes to destination so failures leave zero partial output.
        Span<byte> chunk = stackalloc byte[21];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk[4..]);
        BinaryPrimitives.WriteUInt32BigEndian(chunk[8..], ppm);
        BinaryPrimitives.WriteUInt32BigEndian(chunk[12..], ppm);
        chunk[16] = 1;
        uint crc = uint.MaxValue;
        foreach (byte b in chunk[4..17])
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xedb88320U : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk[17..], ~crc);

        using var bitmap = new SKBitmap(buffer.Width, buffer.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        for (int y = 0; y < buffer.Height; y++)
            Marshal.Copy(buffer.Pixels, y * buffer.Width * 4, bitmap.GetPixels() + y * bitmap.RowBytes, buffer.Width * 4);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("PNG encoding failed.");
        var bytes = png.AsSpan();
        const int afterIhdr = 33;
        destination.Write(bytes[..afterIhdr]);
        destination.Write(chunk);
        destination.Write(bytes[afterIhdr..]);
    }
}
