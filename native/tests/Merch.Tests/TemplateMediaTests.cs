using Merch.Core;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class TemplateMediaTests
{
    [Theory]
    [InlineData("ram", true)]
    [InlineData("pass1", true)]
    [InlineData("pass2", false)]
    [InlineData("elite", false)]
#if EDITION_FULL
    [InlineData("as25", false)]
    [InlineData("card", true)]
    [InlineData("endfield", false)]
    [InlineData("skinpass", true)]
    [InlineData("badge", false)]
    [InlineData("nameplate", true)]
    [InlineData("floppy", false)]
    [InlineData("hangtag", false)]
#endif
    public void LogoRespondsIndependentlyToScaleAndBothOffsets(string id, bool front)
    {
        using var renderer = new RenderService();
        var document = new DocumentSnapshot(new TemplateId(id));
        if (id == "endfield")
            document = document with { PortraitBytes = Solid(6, 6, 230, 40, 170) };
        var before = renderer.RenderPreview(document, CoreTests.Assets, maxPreviewEdge: 720);
        var face = front ? before.Preview : before.BackPreview!;
        foreach (var placement in new[] { new ImagePlacement(Scale: .65f), new ImagePlacement(X: 170), new ImagePlacement(Y: 146) })
        {
            var moved = document with
            {
                LogoX = placement.X, LogoY = placement.Y, LogoScale = placement.Scale,
                SkinpassFrontBrand = placement, HangtagBrandTransform = placement
            };
            var result = renderer.RenderPreview(moved, CoreTests.Assets, maxPreviewEdge: 720);
            Different(face, front ? result.Preview : result.BackPreview!);
            if (id == "skinpass") Equal(before.BackPreview!, result.BackPreview!);
        }
        if (id is "ram" or "pass1" or "card" or "nameplate" or "skinpass")
        {
            var original = renderer.RenderPreviewSandwich(document, CoreTests.Assets);
            var moved = renderer.RenderPreviewSandwich(document with
            {
                LogoX = 160, LogoY = 90, LogoScale = .7f, SkinpassFrontBrand = new(160, 90, .7f)
            }, CoreTests.Assets);
            Assert.True(!original.Underlay.Pixels.AsSpan().SequenceEqual(moved.Underlay.Pixels) ||
                        !original.Overlay.Pixels.AsSpan().SequenceEqual(moved.Overlay.Pixels));
        }
    }

    [Theory]
    [InlineData("pass1")]
    [InlineData("pass2")]
    [InlineData("elite")]
#if EDITION_FULL
    [InlineData("as25")]
    [InlineData("card")]
    [InlineData("endfield")]
    [InlineData("skinpass")]
    [InlineData("badge")]
    [InlineData("nameplate")]
    [InlineData("floppy")]
    [InlineData("hangtag")]
#endif
    public void PenMaskAffectsExportAndDragPreview(string id)
    {
        using var renderer = new RenderService();
        var snapshot = new DocumentSnapshot(new TemplateId(id)) { PortraitBytes = Solid(5, 6, 230, 40, 170) };
        var visible = renderer.Render(snapshot, CoreTests.Assets);
        var hidden = snapshot with { PortraitMask = new PortraitMask([], StartOpaque: false) };
        var masked = renderer.Render(hidden, CoreTests.Assets);
        Different(visible.Preview, masked.Preview);
        var preview = renderer.RenderPreviewSandwich(hidden, CoreTests.Assets);
        var alpha = Assert.IsType<RgbaBuffer>(preview.PortraitClipMask);
        Assert.DoesNotContain(alpha.Pixels, value => value != 0);
    }

#if EDITION_FULL
    [Fact]
    public void SkinpassArchAndBackAreIndependentOfClearingFrontPortrait()
    {
        using var renderer = new RenderService();
        var empty = new DocumentSnapshot(new TemplateId("skinpass"));
        var front = empty with { PortraitBytes = Portrait(), PortraitScaleX = .68f };
        var frontOnly = renderer.Render(front, CoreTests.Assets);
        var unfilled = renderer.Render(empty, CoreTests.Assets);
        Equal(unfilled.BackPreview!, frontOnly.BackPreview!);
        var withArch = front with { BackgroundBytes = Solid(6, 8, 40, 165, 218) };
        var arch = renderer.Render(withArch, CoreTests.Assets);
        Equal(frontOnly.BackPreview!, arch.BackPreview!);
        Different(frontOnly.Preview, arch.Preview);
        var layers = renderer.RenderPreviewSandwich(withArch, CoreTests.Assets);
        Assert.NotNull(layers.LinkedBackground);
        var clip = Assert.IsType<RgbaBuffer>(layers.LinkedBackgroundClip);
        Assert.Equal(0, Alpha(clip, 0, 0));
        Assert.Equal(255, Alpha(clip, clip.Width / 2, clip.Height / 2));

        var both = withArch with { BackImageBytes = Portrait(), BackImageScale = .72f, BackImageX = 130, BackImageY = 68 };
        var rendered = renderer.Render(both, CoreTests.Assets);
        Equal(arch.Preview, rendered.Preview);
        Different(arch.BackPreview!, rendered.BackPreview!);
        var before3D = AcrylicTexturePrep.Prepare(arch, maxTextureEdge: 512);
        var after3D = AcrylicTexturePrep.Prepare(rendered, maxTextureEdge: 512);
        Equal(before3D.Mid, after3D.Mid);
        Different(before3D.Back, after3D.Back);
        Different(rendered.BackPreview!, renderer.Render(both with { BackImageScale = 1 }, CoreTests.Assets).BackPreview!);
        Different(rendered.BackPreview!, renderer.Render(both with { BackImageX = 0 }, CoreTests.Assets).BackPreview!);
        Different(rendered.BackPreview!, renderer.Render(both with { BackImageY = 0 }, CoreTests.Assets).BackPreview!);
        var cleared = renderer.Render(both with { PortraitBytes = default, PortraitMask = null }, CoreTests.Assets);
        Different(rendered.Preview, cleared.Preview);
        Equal(rendered.BackPreview!, cleared.BackPreview!);
        Equal(arch.BackPreview!, renderer.Render(both with { BackImageBytes = default }, CoreTests.Assets).BackPreview!);

        Export("skinpass-front-only.png", frontOnly.Preview, frontOnly.BackPreview!);
        Export("skinpass-with-bg-and-back.png", rendered.Preview, rendered.BackPreview!);

        // Preview-only shows a subtle arch guide when BackgroundBytes is empty; 600 DPI export stays transparent.
        var previewGuide = renderer.RenderPreview(front, CoreTests.Assets, maxPreviewEdge: 0);
        int guideIdx = (600 * 1275 + 900) * 4 + 3; // inside top-right arch, outside portrait
        Assert.Equal(0, frontOnly.Preview.Pixels[guideIdx]);
        Assert.True(previewGuide.Preview.Pixels[guideIdx] > 0);
    }

    [Fact]
    public void NameplateBackPlacementAndDefaultMaskFrameAreUsed()
    {
        using var renderer = new RenderService();
        var front = new DocumentSnapshot(new TemplateId("nameplate")) { PortraitBytes = Portrait() };
        var back = front with { BackImageBytes = Portrait(), BackImageScale = .69f, BackImageX = 110, BackImageY = 74 };
        var a = renderer.Render(front, CoreTests.Assets);
        var b = renderer.Render(back, CoreTests.Assets);
        Equal(a.Preview, b.Preview);
        Different(a.BackPreview!, b.BackPreview!);
        Different(b.BackPreview!, renderer.Render(back with { BackImageScale = 1 }, CoreTests.Assets).BackPreview!);
        Different(b.BackPreview!, renderer.Render(back with { BackImageX = 0 }, CoreTests.Assets).BackPreview!);
        Different(b.BackPreview!, renderer.Render(back with { BackImageY = 0 }, CoreTests.Assets).BackPreview!);
        var masked = back with
        {
            PortraitMask = new PortraitMask(
                [new(PortraitMaskOperation.Subtract, true, [Point(290, 430), Point(790, 430), Point(790, 600), Point(290, 600)])],
                StartOpaque: false, UseDefaultFrame: true)
        };
        var c = renderer.Render(masked, CoreTests.Assets);
        var mask = Assert.IsType<RgbaBuffer>(renderer.RenderPreviewSandwich(masked, CoreTests.Assets).PortraitClipMask);
        Assert.Equal(0, Alpha(mask, 0, mask.Height / 2));
        Assert.Equal(255, Alpha(mask, mask.Width / 4, mask.Height / 5));
        Assert.Equal(0, Alpha(mask, mask.Width / 4, mask.Height * 3 / 8));
        Different(c.Preview, b.Preview);
        Equal(c.BackPreview!, b.BackPreview!);

        var moved = renderer.Render(masked with { LogoScale = .7f, LogoX = 185, LogoY = 70 }, CoreTests.Assets);
        Equal(c.Layers.Single(l => l.Role == LayerRole.Character).Buffer,
            moved.Layers.Single(l => l.Role == LayerRole.Character).Buffer); // Includes the fixed branch icon.
        Export("nameplate-back-and-mask.png", c.Preview, c.BackPreview!);
        Export("logo-move-scale-check.png", c.Preview, moved.Preview);
    }

    private static MaskAnchor Point(float x, float y) => new(x, y, x, y, x, y);

    private static int Alpha(RgbaBuffer buffer, int x, int y) => buffer.Pixels[(y * buffer.Width + x) * 4 + 3];

    private static byte[] Portrait()
    {
        using var bitmap = new SKBitmap(240, 400);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(35, 51, 95) };
        canvas.DrawRoundRect(SKRect.Create(60, 180, 120, 166), 32, 32, paint);
        canvas.DrawRoundRect(SKRect.Create(72, 295, 38, 100), 13, 13, paint);
        canvas.DrawRoundRect(SKRect.Create(130, 295, 38, 100), 13, 13, paint);
        canvas.DrawOval(120, 127, 66, 64, paint);
        canvas.DrawOval(80, 59, 13, 47, paint);
        canvas.DrawOval(156, 59, 13, 47, paint);
        paint.Color = new SKColor(249, 189, 134);
        canvas.DrawOval(120, 136, 48, 38, paint);
        paint.Color = new SKColor(44, 205, 184);
        canvas.DrawRoundRect(SKRect.Create(50, 176, 140, 26), 10, 10, paint);
        canvas.DrawRoundRect(SKRect.Create(165, 211, 67, 41), 13, 13, paint);
        paint.Color = new SKColor(35, 51, 95);
        canvas.DrawCircle(102, 138, 5, paint);
        canvas.DrawCircle(138, 138, 5, paint);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Export(string file, RgbaBuffer left, RgbaBuffer right)
    {
        string? folder = Environment.GetEnvironmentVariable("MERCH_VISUAL_VERIFY_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        int stride = (left.Width + right.Width) * 4;
        byte[] pixels = new byte[stride * left.Height];
        for (int y = 0; y < left.Height; y++)
        {
            left.Pixels.AsSpan(y * left.Width * 4, left.Width * 4).CopyTo(pixels.AsSpan(y * stride));
            right.Pixels.AsSpan(y * right.Width * 4, right.Width * 4).CopyTo(pixels.AsSpan(y * stride + left.Width * 4));
        }
        using var output = File.Create(Path.Combine(folder, file));
        PngExport.Write(output, new RgbaBuffer(left.Width + right.Width, left.Height, pixels));
    }
#endif

    private static byte[] Solid(int w, int h, byte r, byte g, byte b)
    {
        using var png = new MemoryStream();
        byte[] pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = 255;
        }
        PngExport.Write(png, new RgbaBuffer(w, h, pixels));
        return png.ToArray();
    }

    private static void Equal(RgbaBuffer a, RgbaBuffer b) => Assert.True(a.Pixels.AsSpan().SequenceEqual(b.Pixels));
    private static void Different(RgbaBuffer a, RgbaBuffer b) => Assert.False(a.Pixels.AsSpan().SequenceEqual(b.Pixels));
}
