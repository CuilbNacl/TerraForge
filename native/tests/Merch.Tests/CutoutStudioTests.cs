using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class CutoutStudioTests
{
    [Theory]
    [InlineData(3, 2, 45)]
    [InlineData(-2, 3, 135)]
    [InlineData(-3, -2, -135)]
    [InlineData(2, -3, -45)]
    [InlineData(1, -8, -90)]
    public void SnapAnglePreservesLengthAcrossQuadrants(float dx, float dy, float degrees)
    {
        var (x, y) = CutoutGeometry.SnapAngle45(17, -8, 17 + dx, -8 + dy);
        float angle = MathF.Atan2(y + 8, x - 17) * 180 / MathF.PI;
        Assert.Equal(degrees, angle, 3);
        Assert.Equal(dx * dx + dy * dy, (x - 17) * (x - 17) + (y + 8) * (y + 8), 3);
    }

    [Fact]
    public void DetectsHolesOnlyInsideClosedAddShapes()
    {
        var outer = new PortraitMaskShape(PortraitMaskOperation.Add, true, Rectangle(2, 2, 70, 60));
        var hole = Rectangle(10, 11, 20, 21);
        Assert.True(CutoutGeometry.IsShapeMostlyInsideExistingAdd(hole, [outer]));
        Assert.False(CutoutGeometry.IsShapeMostlyInsideExistingAdd(Rectangle(80, 80, 90, 90), [outer]));
        Assert.False(CutoutGeometry.IsShapeMostlyInsideExistingAdd(hole, [outer with { Operation = PortraitMaskOperation.Subtract }]));
        Assert.False(CutoutGeometry.IsShapeMostlyInsideExistingAdd(hole, [outer with { Closed = false }]));

        // The top cubic bows outside the polygon formed by the four anchors.
        var curve = outer.Points.ToArray();
        curve[0] = curve[0] with { OutX = 18, OutY = -20 };
        curve[1] = curve[1] with { InX = 54, InY = -20 };
        Assert.True(CutoutGeometry.IsShapeMostlyInsideExistingAdd(Rectangle(26, -8, 44, -3), [outer with { Points = curve }]));
    }

    [Fact]
    public void SmoothCornerRoundTripPreservesAnchor()
    {
        var points = Rectangle(10, 15, 30, 50);
        var corner = points[0];
        points[0] = CutoutGeometry.ToggleAnchorSmooth(points, 0);
        Assert.Equal(new MaskAnchor(10, 15, 6, 22, 14, 8), points[0]);
        Assert.Equal(corner, CutoutGeometry.ToggleAnchorSmooth(points, 0));
    }

    [Fact]
    public void ExportsFullBackgroundAndTransparentCharacterAt600Dpi()
    {
        const int width = 48, height = 64;
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(25, 120, 235));
        var mask = new PortraitMask([
            new(PortraitMaskOperation.Add, true, Rectangle(10, 12, 38, 45)),
            new(PortraitMaskOperation.Exclude, true, Rectangle(18, 18, 25, 25))
        ], StartOpaque: false);
        var (character, background) = CutoutRaster.Bake(bitmap, width, height, SKRect.Create(width, height), mask);
        Assert.NotNull(background);

        using var psd = new MemoryStream();
        PsdWriter.Write(psd, background,
            [new(LayerRole.Back, "Source Copy", background), new(LayerRole.Character, "Source", character)]);
        psd.Position = 0;
        var info = PsdInspector.Read(psd);
        Assert.Equal((width, height), (info.Width, info.Height));
        Assert.Equal(600d, info.HorizontalPpi);
        Assert.Equal(600d, info.VerticalPpi);
        Assert.Equal(["Source Copy", "Source"], info.Layers.Select(layer => layer.Name));

        psd.Position = 0;
        var layers = PsdReader.Read(psd).Layers;
        Assert.Equal(new byte[] { 25, 120, 235, 255 }, Pixel(layers[0].Image, 0, 0));
        Assert.Equal(new byte[] { 25, 120, 235, 255 }, Pixel(layers[1].Image, 13, 15));
        Assert.Equal(0, Pixel(layers[1].Image, 0, 0)[3]);
        Assert.Equal(0, Pixel(layers[1].Image, 20, 20)[3]);

        psd.Position = 0;
        var flattened = PsdReader.ReadFlattened(psd);
        Assert.Equal(background.Pixels, flattened.Pixels);
    }

    [Fact]
    public void CanvasAlignedPlacementBypassesTemplatePortraitBox()
    {
        var template = new PreviewPortraitPlacement("card", 120, 200, SKRect.Create(20, 30, 50, 130),
            Cover: true, OffsetScaleX: 0.5f);
        Assert.Equal((0f, 0f, 120f, 200f), template.CanvasAligned().ComputeRect(120, 200, 1, 0, 0));
        Assert.NotEqual((0f, 0f, 120f, 200f), template.ComputeRect(120, 200, 1, 0, 0));
    }

    [Fact]
    public void TrimRespectsSelectedEdgesAndCornerTolerance()
    {
        using var bitmap = new SKBitmap(12, 10);
        bitmap.Erase(new SKColor(100, 120, 200));
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = new SKColor(105, 120, 200) };
        canvas.DrawRect(SKRect.Create(2, 1, 4, 5), paint);
        paint.Color = SKColors.Red;
        canvas.DrawRect(SKRect.Create(3, 2, 5, 4), paint);
        canvas.Flush();

        Assert.Equal(new SKRectI(3, 2, 12, 6),
            CutoutRaster.TrimBounds(bitmap, 2, top: true, left: true, bottom: true, right: false));
        Assert.Equal(new SKRectI(0, 0, 12, 10),
            CutoutRaster.TrimBounds(bitmap, 0, top: true, left: true, bottom: true, right: true));
    }

    private static byte[] Pixel(RgbaBuffer buffer, int x, int y) =>
        buffer.Pixels.AsSpan((y * buffer.Width + x) * 4, 4).ToArray();

    private static MaskAnchor[] Rectangle(float left, float top, float right, float bottom) =>
        [Point(left, top), Point(right, top), Point(right, bottom), Point(left, bottom)];

    private static MaskAnchor Point(float x, float y) => new(x, y, x, y, x, y);
}
