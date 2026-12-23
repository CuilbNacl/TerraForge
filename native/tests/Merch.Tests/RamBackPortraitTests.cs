using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class RamBackPortraitTests
{
    private static readonly DocumentSnapshot Empty = new(new TemplateId("ram"))
    {
        ColorTop = "#17577F",
        ColorBottom = "#38CF9A"
    };

    [Fact]
    public void FrontPortraitAloneCreatesMirroredThemeSilhouette()
    {
        using var renderer = new RenderService();
        var front = FrontOnly();
        var back = PreviewBack(renderer, front);
        var upper = Pixel(back, 840, 1450);
        var lower = Pixel(back, 840, 1850);
        Assert.Equal(255, upper.Alpha);
        Assert.Equal(255, lower.Alpha);
        Assert.True(lower.Green > upper.Green);
        Assert.Equal(0, Pixel(back, 430, 1450).Alpha);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackPortraitRespondsToScaleBothOffsetsAndOpacity(bool withFront)
    {
        using var renderer = new RenderService();
        var original = withFront ? FrontOnly() : Empty with { BackSilhouetteOpacity = 0 };
        var document = original with { BackImageBytes = Portrait(true), BackImageOpacity = .8f };
        var back = PreviewBack(renderer, document);
        var baseline = PreviewBack(renderer, original);
        AssertChanged(baseline, back);
        AssertSame(baseline, PreviewBack(renderer, document with { BackImageOpacity = 0 }));
        AssertChanged(back, PreviewBack(renderer, document with { BackImageScale = .68f }));
        AssertChanged(back, PreviewBack(renderer, document with { BackImageX = 116 }));
        AssertChanged(back, PreviewBack(renderer, document with { BackImageY = 175 }));
        var faded = PreviewBack(renderer, document with { BackImageOpacity = .35f });
        AssertChanged(back, faded);

        var normal = Pixel(back, 590, 1500);
        if (withFront)
        {
            var theme = Pixel(baseline, 590, 1500);
            Assert.Equal(255, normal.Alpha);
            Assert.True(normal.Green > normal.Red);
            Assert.NotEqual(theme, normal);
            Assert.Equal(Pixel(baseline, 430, 1500), Pixel(back, 430, 1500));
        }
        else
        {
            Assert.Equal(204, normal.Alpha);
            Assert.Equal(89, Pixel(faded, 590, 1500).Alpha);
            Assert.True(normal.Red > normal.Green);
            Assert.Equal(0, Pixel(baseline, 590, 1500).Alpha);
        }
    }

    [Fact]
    public void BackPortraitFeedsPrintAnd3DWhileClearingRestoresSilhouette()
    {
        using var renderer = new RenderService();
        var frontOnly = FrontOnly();
        var backOnly = Empty with { BackImageBytes = Portrait(true), BackImageOpacity = .86f };
        var both = frontOnly with
        {
            BackImageBytes = backOnly.BackImageBytes, BackImageScale = .74f,
            BackImageX = -35, BackImageY = 115, BackImageOpacity = .85f
        };
        var front = renderer.Render(frontOnly, CoreTests.Assets);
        var back = renderer.Render(backOnly, CoreTests.Assets);
        var combined = renderer.Render(both, CoreTests.Assets);
        var cleared = PreviewBack(renderer, both with { BackImageBytes = default });
        AssertSame(front.BackPreview!, cleared);
        AssertSame(front.Preview, combined.Preview);
        AssertChanged(front.BackPreview!, combined.BackPreview!);
        AssertSame(back.BackPreview!, PreviewBack(renderer, backOnly));
        AssertSame(combined.BackPreview!, PreviewBack(renderer, both));

        var frontDrag = renderer.RenderPreviewSandwich(frontOnly, CoreTests.Assets);
        var bothDrag = renderer.RenderPreviewSandwich(both, CoreTests.Assets);
        AssertSame(frontDrag.Underlay, bothDrag.Underlay);
        AssertSame(frontDrag.Overlay, bothDrag.Overlay);

        var before3D = AcrylicTexturePrep.Prepare(front, maxTextureEdge: 512);
        var after3D = AcrylicTexturePrep.Prepare(combined, maxTextureEdge: 512);
        AssertSame(before3D.Mid, after3D.Mid);
        AssertChanged(before3D.Back, after3D.Back);
        Assert.False(after3D.BackMirrored);

        var print = back.Layers.Single(layer => layer.Role == LayerRole.Back).Buffer;
        var ink = back.Layers.Single(layer => layer.Role == LayerRole.WhiteInkBack).Buffer;
        int mirroredX = print.Width - 1 - 590;
        var backPixel = Pixel(back.BackPreview!, 590, 1500);
        Assert.True(backPixel.Alpha > 0);
        Assert.Equal(backPixel, Pixel(print, mirroredX, 1500));
        Assert.Equal(new SKColor(0, 0, 0, backPixel.Alpha), Pixel(ink, mirroredX, 1500));

        using var psd = new MemoryStream();
        PsdWriter.Write(psd, back.Preview, back.Layers);
        psd.Position = 0;
        var info = PsdInspector.Read(psd);
        Assert.Equal((1205, 2929, 600, 600), (info.Width, info.Height, info.HorizontalPpi, info.VerticalPpi));
        Assert.Equal(new[] { "背面白墨", "背面", "人物层", "文字层-彩", "文字层-白" }, info.Layers.Select(layer => layer.Name));
        Assert.Equal((0, 196), (info.Layers[3].Left, info.Layers[3].Right));
        Assert.Equal((196, 1003), (info.Layers[4].Left, info.Layers[4].Right));

        ExportTriptych(front.BackPreview!, back.BackPreview!, combined.BackPreview!);
    }

    private static DocumentSnapshot FrontOnly() => Empty with
    {
        PortraitBytes = Portrait(false), PortraitScale = .8f, PortraitX = -180
    };

    private static RgbaBuffer PreviewBack(RenderService renderer, DocumentSnapshot document)
    {
        var preview = renderer.RenderPreview(document, CoreTests.Assets, maxPreviewEdge: 2929);
        Assert.Empty(preview.Layers);
        return Assert.IsType<RgbaBuffer>(preview.BackPreview);
    }

    private static SKColor Pixel(RgbaBuffer image, int x, int y)
    {
        int i = (y * image.Width + x) * 4;
        return new SKColor(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2], image.Pixels[i + 3]);
    }

    private static byte[] Portrait(bool back)
    {
        using var bitmap = new SKBitmap(160, 400);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { IsAntialias = true, Color = back ? new SKColor(106, 28, 57) : new SKColor(42, 48, 71) };
        canvas.DrawRoundRect(SKRect.Create(30, 150, 100, 200), 28, 28, paint);
        canvas.DrawOval(80, 112, 44, 57, paint);
        canvas.DrawOval(52, 56, 13, 43, paint);
        canvas.DrawOval(104, 51, 12, 48, paint);
        paint.Color = new SKColor(251, 208, 158);
        canvas.DrawOval(80, 120, 31, 30, paint);
        paint.Color = back ? new SKColor(235, 100, 32) : new SKColor(129, 62, 194);
        canvas.DrawRoundRect(SKRect.Create(27, 165, 106, 49), 12, 12, paint);
        canvas.DrawRoundRect(SKRect.Create(85, 202, 22, 80), 8, 8, paint);
        paint.Color = new SKColor(42, 48, 71);
        canvas.DrawCircle(68, 118, 4, paint);
        canvas.DrawCircle(92, 118, 4, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void ExportTriptych(params RgbaBuffer[] panels)
    {
        string? folder = Environment.GetEnvironmentVariable("MERCH_VISUAL_VERIFY_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;

        Directory.CreateDirectory(folder);
        int height = panels[0].Height;
        int width = panels.Sum(panel => panel.Width);
        var pixels = new byte[width * height * 4];
        int x = 0;
        foreach (var panel in panels)
        {
            int rowBytes = panel.Width * 4;
            for (int y = 0; y < height; y++)
                panel.Pixels.AsSpan(y * rowBytes, rowBytes).CopyTo(pixels.AsSpan((y * width + x) * 4, rowBytes));
            x += panel.Width;
        }

        using var output = File.Create(Path.Combine(folder, "ram-back-portrait-check.png"));
        PngExport.Write(output, new RgbaBuffer(width, height, pixels));
    }

    private static void AssertSame(RgbaBuffer a, RgbaBuffer b) => Assert.True(a.Pixels.AsSpan().SequenceEqual(b.Pixels));
    private static void AssertChanged(RgbaBuffer a, RgbaBuffer b) => Assert.False(a.Pixels.AsSpan().SequenceEqual(b.Pixels));
}
