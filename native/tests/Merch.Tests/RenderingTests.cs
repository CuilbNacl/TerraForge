using Merch.Core;
using Merch.Rendering;
using Merch.Psd;
using Merch.Rendering.Fonts;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class RenderingTests
{
    [Fact]
    public void AcuminWidthAxisAndClusterTrackingAffectMeasurement()
    {
        using var fonts = new FontEngine();
        var path = Path.Combine(CoreTests.Assets, "fonts", "AcuminVariableConcept.otf");
        Assert.Contains(fonts.InspectFont(path).Axes, a => a.Tag == "wdth");
        FontAxisValue[] narrowAxes = [new("wdth", 50), new("wght", 800), new("slnt", 0)];
        const float size = 100;
        var narrow = fonts.ShapeAndMeasure("AMIYA", path, size, narrowAxes);
        var wide = fonts.ShapeAndMeasure("AMIYA", path, size, [new("wdth", 100), new("wght", 800), new("slnt", 0)]);
        Assert.True(narrow.Width < wide.Width * 0.9f, $"Narrow {narrow.Width:F4}, wide {wide.Width:F4}");

        var calibrated = fonts.ShapeAndMeasure("AMIYA", path, size, narrowAxes, -0.020f);
        var old = fonts.ShapeAndMeasure("AMIYA", path, size, narrowAxes, -0.059f);
        int gaps = narrow.Glyphs.Zip(narrow.Glyphs.Skip(1)).Count(p => p.First.Cluster != p.Second.Cluster);
        Assert.Equal(4, gaps);
        Assert.InRange(Math.Abs(calibrated.Width - old.Width - gaps * size * 0.039f), 0f, 0.001f);
        Assert.Equal(calibrated.Glyphs.Select(g => g.XAdvance), old.Glyphs.Select(g => g.XAdvance));
        int narrowInk = InkWidth(fonts, narrow);
        int wideInk = InkWidth(fonts, wide);
        Assert.True(narrowInk > 0 && narrowInk < wideInk, $"Narrow ink {narrowInk}px, wide ink {wideInk}px");
    }

    [Theory]
    [InlineData("ram", 1205, 2929, 5)]
    [InlineData("pass1", 1275, 2457, 6)]
    [InlineData("pass2", 1275, 2457, 6)]
    [InlineData("elite", 1275, 2457, 6)]
#if EDITION_FULL
    [InlineData("as25", 1275, 2457, 5)]
    [InlineData("card", 1984, 1276, 3)]
    [InlineData("endfield", 1275, 2457, 5)]
    [InlineData("skinpass", 1275, 2457, 4)]
    [InlineData("badge", 1370, 2150, 4)]
    [InlineData("nameplate", 2117, 1370, 3)]
    [InlineData("floppy", 2220, 2315, 4)]
    [InlineData("hangtag", 2102, 2457, 3)]
#endif
    public void RenderReturnsProductionLayers(string id, int width, int height, int count)
    {
        // Exercise portrait decoding and the alpha-levels path.
        var seed = new RgbaBuffer(1, 1, [123, 173, 217, 255]);
        using var png = new MemoryStream();
        PngExport.Write(png, seed);
        using var renderer = new RenderService();
        var result = renderer.Render(new DocumentSnapshot(new TemplateId(id))
        {
            PortraitBytes = png.ToArray(),
            AlterSubName = "GUARD"
        }, CoreTests.Assets);
        Assert.Null(result.Diagnostic);
        Assert.Equal((width, height, 600), (result.Preview.Width, result.Preview.Height, result.Template.Dpi));
        Assert.Equal(width * height * 4, result.Preview.Pixels.Length);
        (LayerRole Role, string Name) back = (LayerRole.Back, "背面");
        (LayerRole Role, string Name) ink = (LayerRole.WhiteInkBack, "背面白墨");
        (LayerRole Role, string Name) character = (LayerRole.Character, "人物层");
        (LayerRole Role, string Name) color = (LayerRole.TextColor, "文字层-彩");
        (LayerRole Role, string Name) white = (LayerRole.TextWhite, "文字层-白");
        (LayerRole Role, string Name) overlay = (LayerRole.TextOverlay, "文字层");
        (LayerRole Role, string Name) background = (LayerRole.TextColor, "背景层");
        (LayerRole Role, string Name) foreground = (LayerRole.Character, "文字人物层");
        (LayerRole Role, string Name)[] expected = id switch
        {
            "card" or "hangtag" => [back, character, overlay],
            "nameplate" => [back, background, foreground],
            "floppy" => [ink, back, background, foreground],
            "badge" or "skinpass" => [back, character, color, white],
            "pass1" or "pass2" or "elite" => [ink, back, character, color, white, overlay],
            _ => [ink, back, character, color, white]
        };
        Assert.Equal(count, result.Layers.Count);
        Assert.Equal(expected, result.Layers.Select(l => (l.Role, l.Name)));
        var names = expected.Select(l => l.Name);

        foreach (var layer in result.Layers)
        {
            Assert.Equal(layer.Width * layer.Height * 4, layer.Buffer.Pixels.Length);
            Assert.True(HasInk(layer.Buffer), $"Transparent layer: {layer.Name}");
        }

        if (id == "ram")
        {
            Assert.Equal((0, 196), (result.Layers[3].OffsetX, result.Layers[3].Width));
            Assert.Equal((196, 807), (result.Layers[4].OffsetX, result.Layers[4].Width));
            var whiteLayer = result.Layers[4].Buffer;
            for (int y = 133; y < 368; y++)
                Assert.Equal(0, whiteLayer.Pixels[(y * whiteLayer.Width) * 4 + 3]);
        }

        Assert.True(HasInk(result.Preview));
        var readable = Assert.IsType<RgbaBuffer>(result.BackPreview);
        Assert.Equal((width, height), (readable.Width, readable.Height));
        if (id == "pass1")
            Assert.True(WhitePixelCount(result.Preview, 896, 2275, 912, 2303) >= 70);
        if (id == "pass2")
            Assert.True(WhitePixelCount(readable, 914, 1209, 931, 1235) >= 70);
        var print = Assert.Single(result.Layers, l => l.Role == LayerRole.Back).Buffer;
        var whiteInk = result.Layers.FirstOrDefault(l => l.Role == LayerRole.WhiteInkBack)?.Buffer;
        bool reversed = true;
        bool black = true;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int from = (y * width + x) * 4;
                int to = (y * width + width - x - 1) * 4;
                reversed &= readable.Pixels.AsSpan(from, 4).SequenceEqual(print.Pixels.AsSpan(to, 4));
                if (whiteInk is not null)
                {
                    black &= (whiteInk.Pixels[to] | whiteInk.Pixels[to + 1] | whiteInk.Pixels[to + 2]) == 0;
                    if (id != "elite")
                        black &= whiteInk.Pixels[to + 3] == print.Pixels[to + 3];
                }
            }
        Assert.True(reversed);
        Assert.True(black);

        using var psd = new MemoryStream();
        PsdWriter.Write(psd, result.Preview, result.Layers);
        psd.Position = 0;
        var info = PsdInspector.Read(psd);
        Assert.Equal((width, height), (info.Width, info.Height));
        Assert.Equal(600, info.HorizontalPpi);
        Assert.Equal(600, info.VerticalPpi);
        Assert.Equal(names, info.Layers.Select(l => l.Name));
        Assert.Equal(result.Layers.Select(l => (l.OffsetX, l.OffsetY, l.OffsetX + l.Width, l.OffsetY + l.Height)),
            info.Layers.Select(l => (l.Left, l.Top, l.Right, l.Bottom)));
    }

    [Fact]
    public void MiSansWeightUsesTheSameClampedCoordinatesForShapingAndDrawing()
    {
        using var fonts = new FontEngine();
        var path = Path.Combine(CoreTests.Assets, "fonts", "MiSansVF.ttf");
        var requested = fonts.ShapeAndMeasure("RHODES", path, 70, [new("wght", 800)]);
        var maximum = fonts.ShapeAndMeasure("RHODES", path, 70, [new("wght", 700)]);
        Assert.Equal(new FontAxisValue("wght", 700), Assert.Single(requested.Axes));
        Assert.Equal(maximum.Glyphs.ToArray(), requested.Glyphs.ToArray());
        Assert.Equal(InkWidth(fonts, maximum), InkWidth(fonts, requested));
    }

#if EDITION_LITE
    [Fact]
    public void LiteRejectsFullTemplatesAndOmitsTheirIndexes()
    {
        using var renderer = new RenderService();
        foreach (string id in new[] { "as25", "card", "endfield", "skinpass", "badge", "nameplate", "floppy", "hangtag" })
            Assert.Throws<ArgumentException>(() => renderer.Render(new DocumentSnapshot(new TemplateId(id)), CoreTests.Assets));
        Assert.False(File.Exists(Path.Combine(CoreTests.Assets, "fonts", "SourceHanSerifSC-Bold.otf")));
        Assert.False(File.Exists(Path.Combine(CoreTests.Assets, "templates", "branchIcons.json")));
        Assert.False(File.Exists(Path.Combine(CoreTests.Assets, "templates", "outfitBrands.json")));
    }
#endif

    private static int InkWidth(FontEngine fonts, ShapedRun run)
    {
        using var bitmap = new SKBitmap(700, 150, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        fonts.DrawShapedText(canvas, run, 10, 120, SKColors.White);
        canvas.Flush();
        int left = bitmap.Width;
        int right = -1;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).Alpha > 80)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
        return Math.Max(0, right - left + 1);
    }

    private static int WhitePixelCount(RgbaBuffer buffer, int left, int top, int right, int bottom)
    {
        int count = 0;
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int i = (y * buffer.Width + x) * 4;
                if (buffer.Pixels[i] > 220 && buffer.Pixels[i + 1] > 220 &&
                    buffer.Pixels[i + 2] > 220 && buffer.Pixels[i + 3] > 220)
                    count++;
            }
        return count;
    }

    private static bool HasInk(RgbaBuffer buffer)
    {
        for (int i = 3; i < buffer.Pixels.Length; i += 4)
            if (buffer.Pixels[i] > 0)
                return true;
        return false;
    }
}
