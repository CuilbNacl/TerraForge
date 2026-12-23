using Merch.Core;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class StageTransformTests
{
    [Theory]
    [InlineData("pass1", false)]
    [InlineData("elite", true)]
    [InlineData("pass2", true)]
#if EDITION_FULL
    [InlineData("card", false)]
    [InlineData("nameplate", false)]
    [InlineData("skinpass", false)]
    [InlineData("as25", true)]
    [InlineData("floppy", true)]
    [InlineData("hangtag", true)]
    [InlineData("badge", true)]
    [InlineData("endfield", true)]
#endif
    [InlineData("ram", false)]
    [InlineData("ram", true)]
    public void LogoBoundsAndRenderedPixelsFollowTheSameTransform(string id, bool back)
    {
        using var renderer = new RenderService();
        var original = new DocumentSnapshot(new TemplateId(id));
        if (id == "endfield")
        {
            using var portrait = new SKBitmap(6, 6);
            portrait.Erase(SKColors.Magenta);
            using var encoded = portrait.Encode(SKEncodedImageFormat.Png, 100);
            original = original with { PortraitBytes = encoded.ToArray() };
        }
        var before = renderer.RenderPreview(original, CoreTests.Assets, maxPreviewEdge: 640);
        var geometry = Assert.Single(before.StageLogos, g => g.Bounds.OnBackCard == back);
        var actual = StageElementPlacement.ComputeLogoRect(geometry, original);
        Assert.Equal(back, actual.OnBackCard);
        Assert.Equal(id == "ram", actual.SupportsRotation);
        Assert.True(actual.Width > 0 && actual.Height > 0);
        Assert.True(actual.OffsetScaleX > 0 && actual.OffsetScaleY > 0);
        var t = before.Template;
        (float X, float Y)? expectedPivot = id switch
        {
            "card" => (193.7f * t.Width / (float)t.ArtboardW, 98.4f * t.Height / (float)t.ArtboardH),
            "nameplate" => (1465f * t.Width / 2117, 505f * t.Height / 1370),
            "skinpass" => (964f * t.Width / 1275, 2199f * t.Height / 2457),
            "pass1" => (715f * t.Width / 1275, 1945f * t.Height / 2457),
            "elite" => (388f * t.Width / 1275, 1607.4f * t.Height / 2457),
            "as25" => (968.5f * t.Width / 1275, 2027.5f * t.Height / 2457),
            "floppy" => (1360f * t.Width / 2220, 1520f * t.Height / 2315),
            "hangtag" => (1102f * t.Width / 2102, 1835f * t.Height / 2457),
            _ => null
        };
        if (expectedPivot is { } pivot)
        {
            Near(pivot.X, geometry.PivotX);
            Near(pivot.Y, geometry.PivotY);
        }

        var shift = new ImagePlacement(111, -73, .73f);
        var moved = id switch
        {
            "skinpass" => original with { SkinpassFrontBrand = shift },
            _ => original with { LogoX = shift.X, LogoY = shift.Y, LogoScale = shift.Scale }
        };
        var prediction = StageElementPlacement.ComputeLogoRect(geometry, moved);
        if (id == "hangtag")
            Assert.Equal(prediction, StageElementPlacement.ComputeLogoRect(geometry,
                original with { HangtagBrandTransform = shift }));
        Near(geometry.PivotX + (actual.X - geometry.PivotX) * shift.Scale + shift.X * actual.OffsetScaleX, prediction.X);
        Near(geometry.PivotY + (actual.Y - geometry.PivotY) * shift.Scale + shift.Y * actual.OffsetScaleY, prediction.Y);
        Near(actual.Width * shift.Scale, prediction.Width);
        Near(actual.Height * shift.Scale, prediction.Height);

        var after = renderer.RenderPreview(moved, CoreTests.Assets, maxPreviewEdge: 640);
        var rerendered = StageElementPlacement.ComputeLogoRect(
            Assert.Single(after.StageLogos, g => g.Bounds.OnBackCard == back), moved);
        Near(prediction.X, rerendered.X);
        Near(prediction.Y, rerendered.Y);
        Near(prediction.Width, rerendered.Width);
        Near(prediction.Height, rerendered.Height);
        Different(back ? before.BackPreview! : before.Preview, back ? after.BackPreview! : after.Preview);
    }

    [Theory]
    [InlineData("ram", 1, 1)]
    [InlineData("skinpass", 1, 1)]
    [InlineData("card", 1984, 1276)]
    [InlineData("nameplate", 2117, 1370)]
    [InlineData("floppy", 1, 1)]
    public void BackBoundsUseRendererOffsetsAndScale(string id, int unitWidth, int unitHeight)
    {
        // Non-native dimensions exercise both raw pixel and scaled offset conventions in Lite too.
        var template = new TemplateDefinition(id, id, id, [], 1800, 2400, 100, 100, 3, 600, []);
        var baseline = Assert.IsType<StageTransformBounds>(
            StageElementPlacement.ComputeBackPortraitRect(template, 400, 600, 1, 0, 0));
        var moved = Assert.IsType<StageTransformBounds>(
            StageElementPlacement.ComputeBackPortraitRect(template, 400, 600, .62f, 130, -44));
        Assert.True(moved.OnBackCard);
        Assert.False(moved.SupportsRotation);
        Assert.True(moved.Width > 0 && moved.Height > 0);
        Near(unitWidth == 1 ? 1 : 1800f / unitWidth, moved.OffsetScaleX);
        Near(unitHeight == 1 ? 1 : 2400f / unitHeight, moved.OffsetScaleY);
        Near(baseline.Width * .62f, moved.Width);
        Near(baseline.Height * .62f, moved.Height);
        Near(baseline.X + baseline.Width / 2 + 130 * moved.OffsetScaleX, moved.X + moved.Width / 2);
        Near(baseline.Y + baseline.Height / 2 - 44 * moved.OffsetScaleY, moved.Y + moved.Height / 2);
    }

#if EDITION_FULL
    [Theory]
    [InlineData("card")]
    [InlineData("nameplate")]
    [InlineData("floppy")]
    public void UploadedPortraitRendersAndTransformsOnBack(string id)
    {
        using var bitmap = new SKBitmap(60, 90);
        bitmap.Erase(SKColors.Magenta);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.Lime })
            canvas.DrawRect(SKRect.Create(10, 20, 22, 37), paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var renderer = new RenderService();
        var original = new DocumentSnapshot(new TemplateId(id));
        var empty = renderer.RenderPreview(original, CoreTests.Assets, maxPreviewEdge: 640);
        var upload = original with { BackImageBytes = encoded.ToArray(), BackImageScale = .72f };
        var baseline = renderer.RenderPreview(upload, CoreTests.Assets, maxPreviewEdge: 640);
        Different(empty.BackPreview!, baseline.BackPreview!);
        Assert.True(empty.Preview.Pixels.AsSpan().SequenceEqual(baseline.Preview.Pixels));
        foreach (var changed in new[] { upload with { BackImageX = 140 }, upload with { BackImageY = 100 },
                     upload with { BackImageScale = .53f } })
        {
            Different(baseline.BackPreview!,
                renderer.RenderPreview(changed, CoreTests.Assets, maxPreviewEdge: 640).BackPreview!);
        }
    }
#endif

    private static void Different(RgbaBuffer left, RgbaBuffer right) =>
        Assert.False(left.Pixels.AsSpan().SequenceEqual(right.Pixels));

    private static void Near(float expected, float actual) => Assert.InRange(actual, expected - .015f, expected + .015f);
}
