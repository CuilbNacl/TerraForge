using Merch.Core;
using Merch.Psd;
using Xunit;

namespace Merch.Tests;

public sealed class PsdTests
{
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void PsdRoundTripPreservesLayerMetadata(int count)
    {
        var layers = new[]
        {
            new RenderedLayer(LayerRole.WhiteInkBack, "背面白墨", Buffer(200, 2), 1, 2),
            new RenderedLayer(LayerRole.Back, "背面", Buffer(128, 3), 2, 3),
            new RenderedLayer(LayerRole.Character, "人物层", Buffer(11, 4), 3, 4),
            new RenderedLayer(LayerRole.TextColor, "文字层-彩", Buffer(196, 5), 0, 5),
            new RenderedLayer(LayerRole.TextWhite, "文字层-白", Buffer(807, 6), 196, 7),
            new RenderedLayer(LayerRole.Preview, "补充图层 𠀀", Buffer(1, 1), -5, -3)
        }[..count];
        using var stream = new MemoryStream();
        PsdWriter.Write(stream, Buffer(1205, 13), layers);
        stream.Position = 0;
        var read = PsdInspector.Read(stream);

        Assert.Equal(1, read.Version);
        Assert.Equal((1205, 13, 8, 3, 3), (read.Width, read.Height, read.BitDepth, read.ChannelCount, read.ColorMode));
        Assert.Equal(600d, read.HorizontalPpi);
        Assert.Equal(600d, read.VerticalPpi);
        Assert.Equal(PsdCompression.Raw, read.CompositeCompression);
        Assert.Equal(count, read.Layers.Count);
        for (int i = 0; i < count; i++)
        {
            var source = layers[i];
            var actual = read.Layers[i];
            Assert.Equal(source.Name, actual.Name);
            Assert.Equal((source.OffsetX, source.OffsetY, source.OffsetX + source.Width, source.OffsetY + source.Height),
                (actual.Left, actual.Top, actual.Right, actual.Bottom));
            Assert.Equal(new short[] { -1, 0, 1, 2 }, actual.Channels.Select(c => c.Id));
            Assert.All(actual.Channels, c => Assert.Equal(PsdCompression.PackBits, c.Compression));
        }
        Assert.Equal(807, read.Layers[4].Width);
    }

    private static RgbaBuffer Buffer(int width, int height)
    {
        var bytes = new byte[width * height * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = 49;
            bytes[i + 1] = (byte)(i / 4 % 251);
            bytes[i + 2] = 120;
            bytes[i + 3] = 255;
        }
        return new RgbaBuffer(width, height, bytes);
    }
}
