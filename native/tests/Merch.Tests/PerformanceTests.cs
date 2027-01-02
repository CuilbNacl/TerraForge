using System.Buffers.Binary;
using System.IO.Compression;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class PerformanceTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(257)]
    [InlineData(16384)]
    public void PackBitsRoundTripsAllChannelsAtPacketBoundaries(int width)
    {
        const int height = 6;
        byte[] pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        for (int x = 0; x < width; x++)
        {
            pixels[x * 4] = 37;
            pixels[x * 4 + 1] = (byte)(x / 2);
            pixels[x * 4 + 2] = (byte)(x / 3);
            pixels[x * 4 + 3] = (byte)(x / 129);
            if (x % 131 >= 126) pixels[(width + x) * 4] = 255;
        }
        var rgba = new RgbaBuffer(width, height, pixels);
        using var stream = new MemoryStream();
        PsdWriter.Write(stream, rgba, [new(LayerRole.Character, "人物", rgba)]);
        stream.Position = 0;
        var read = Assert.Single(PsdReader.Read(stream).Layers);
        Assert.Equal(pixels, read.Image.Pixels);
    }

    [Fact]
    public void LargeSourceReuseRequiresMatchingUncappedRenderRevisionAndStamp()
    {
        var guard = new ExportStateGuard();
        guard.OnTemplateChanged("ram", 7);
        Assert.True(guard.TryAcceptRenderSuccess("ram", 7, true, "original"));
        Assert.False(guard.CanReuseCachedResult("ram", 7, true, true, "original"));
        Assert.True(guard.TryAcceptRenderSuccess("ram", 7, true, "original", renderedForExport: true));
        Assert.True(guard.CanReuseCachedResult("ram", 7, true, true, "original"));
        Assert.False(guard.CanReuseCachedResult("ram", 7, true, true, "changed"));
        Assert.False(guard.CanReuseCachedResult("ram", 7, false, true, "original"));
        Assert.False(guard.CanReuseCachedResult("pass1", 7, true, true, "original"));
        Assert.True(guard.TryAcceptRenderSuccess("ram", 7, false, "original"));
        Assert.False(guard.CanReuseCachedResult("ram", 7, true, true, "original"));
        Assert.True(guard.TryAcceptRenderSuccess("ram", 7, true, "original", renderedForExport: true));
        guard.OnDocumentEdited(8);
        Assert.False(guard.CanReuseCachedResult("ram", 7, true, true, "original"));
        Assert.True(guard.TryAcceptRenderSuccess("ram", 8, true, "original"));
        Assert.False(guard.CanReuseCachedResult("ram", 8, true, true, "original"));
    }

    [Fact]
    public void LayerCompositionKeepsInputIntactThroughClippingAndVisibilityChanges()
    {
        byte[] data = [7, 91, 52, 255, 201, 50, 23, 255, 4, 90, 99, 0];
        var original = data.ToArray();
        RenderedLayer[] layers = [new(LayerRole.Character, "a", new(3, 1, data), -1, 0)];
        Assert.Equal(new byte[] { 201, 50, 23, 255, 0, 0, 0, 0 }, LayerCompositor.Composite(2, 1, layers, [true]).Pixels);
        Assert.Equal(new byte[8], LayerCompositor.Composite(2, 1, layers, [false]).Pixels);
        Assert.Equal(original, data);
    }

    [Fact]
    public void EditingCopyPreservesNaturalDimensionsRawAlphaAndAssetIdentity()
    {
        using var renderer = new RenderService();
        var doc = new DocumentSnapshot(TemplateId.Ram) { PortraitRevision = 1, PortraitBytes = Solid(23) };
        var first = renderer.CopyPortraitForEditing(doc, 4);
        using (first.Bitmap)
        {
            Assert.Equal((8, 6, 4, 3), (first.NaturalWidth, first.NaturalHeight, first.Bitmap.Width, first.Bitmap.Height));
            BitmapDecodeCache.ApplyAlphaLevelsLut(first.Bitmap, 175, 241, 1);
            Assert.Equal(0, first.Bitmap.GetPixel(0, 0).Alpha);
        }
        using var raw = renderer.CopyPortraitForEditing(doc, 4).Bitmap;
        Assert.Equal(new SKColor(23, 71, 122, 109), raw.GetPixel(0, 0));
        using var other = renderer.CopyPortraitForEditing(doc with { PortraitBytes = Solid(194) }, 4).Bitmap;
        Assert.Equal(194, other.GetPixel(0, 0).Red);
        using var full = renderer.CopyPortraitForEditing(doc, 8).Bitmap;
        Assert.Equal(8, full.Width);
    }

    [Fact]
    public void EditingRetainsExactSemiTransparentChannelBytes()
    {
        using var renderer = new RenderService();
        var pixels = new byte[514 * 18 * 4];
        new Random(328).NextBytes(pixels);
        using var png = PaethPng(514, 18, pixels);
        var doc = new DocumentSnapshot(TemplateId.Ram) { PortraitBytes = png.ToArray() };
        using var reference = BitmapDecodeCache.DecodeStreamBounded(png, 257);
        using var editor = renderer.CopyPortraitForEditing(doc, 257).Bitmap;
        Assert.Equal(reference.GetPixelSpan().ToArray(), editor.GetPixelSpan().ToArray());
    }

    [Fact]
    public void EditingCacheHitStillRejectsModifiedLinkedSource()
    {
        using var renderer = new RenderService();
        string path = Path.Combine(Path.GetTempPath(), $"editing-{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(path, Solid(42));
            var doc = new DocumentSnapshot(TemplateId.Ram) { PortraitFilePath = path, PortraitRevision = 1,
                ExpectedPortraitToken = PortraitSourceValidator.ProbeReadableFile(path, true).ContentToken };
            using var first = renderer.CopyPortraitForEditing(doc, 4).Bitmap;
            File.WriteAllBytes(path, Solid(93));
            var error = Assert.Throws<PortraitSourceException>(() => renderer.CopyPortraitForEditing(doc, 4));
            Assert.Equal(PortraitSourceFailureReason.Modified, error.Reason);
        }
        finally { File.Delete(path); }
    }

    private static byte[] Solid(byte red)
    {
        using var stream = new MemoryStream();
        PngExport.Write(stream, new(8, 6, Enumerable.Range(0, 48).SelectMany(_ => new byte[] { red, 71, 122, 109 }).ToArray()));
        return stream.ToArray();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(34)]
    [InlineData(514)]
    public void PaethRgbaMatchesScalarBoxAverages(int width)
    {
        const int height = 18;
        var pixels = new byte[width * height * 4];
        new Random(907).NextBytes(pixels);
        Array.Clear(pixels, 0, Math.Min(8, width) * 4 * 2);
        using var source = PaethPng(width, height, pixels);
        using var image = BitmapDecodeCache.DecodeStreamBounded(source, Math.Max(width, height) / 2);
        Assert.Equal((width / 2, height / 2), (image.Width, image.Height));
        var expected = new byte[width * height];
        for (int y = 0; y < height; y += 2)
        for (int x = 0; x < width; x += 2)
        {
            int p = (y * width + x) * 4, dst = y / 2 * width * 2 + x * 2;
            int[] offsets = [p, p + 4, p + width * 4, p + width * 4 + 4];
            int a = offsets.Sum(i => pixels[i + 3]);
            expected[dst + 3] = (byte)((a + 2) / 4);
            if (a == 0) continue;
            for (int c = 0; c < 3; c++)
                expected[dst + c] = (byte)((offsets.Sum(i => pixels[i + c] * pixels[i + 3]) + a / 2) / a);
        }
        Assert.Equal(expected, image.GetPixelSpan().ToArray());
    }

    // Explicitly select Paeth on every row, independent of the installed PNG encoder.
    private static MemoryStream PaethPng(int width, int height, byte[] pixels)
    {
        var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk("IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            int stride = width * 4;
            for (int i = 0; i < pixels.Length; i++)
            {
                int x = i % stride;
                if (x == 0) z.WriteByte(4);
                int a = x < 4 ? 0 : pixels[i - 4];
                int b = i < stride ? 0 : pixels[i - stride];
                int c = x < 4 || i < stride ? 0 : pixels[i - stride - 4];
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                int prediction = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                z.WriteByte(unchecked((byte)(pixels[i] - prediction)));
            }
        }
        Chunk("IDAT"u8, compressed.ToArray());
        Chunk("IEND"u8, []);
        png.Position = 0;
        return png;

        void Chunk(ReadOnlySpan<byte> tag, byte[] data)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
            png.Write(word);
            png.Write(tag);
            png.Write(data);
            uint crc = uint.MaxValue;
            foreach (byte b in tag.ToArray().Concat(data))
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            png.Write(word);
        }
    }
}
