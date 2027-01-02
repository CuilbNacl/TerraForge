using System.Security.Cryptography;
using Merch.Core;
using Merch.Rendering;
using Xunit;

namespace Merch.Tests;

public sealed class PreviewSandwichTests
{
    [Fact]
    public void RamDragKeepsColorStripAtTheSameWidthAsTheStationaryPreview()
    {
        using var renderer = new RenderService();
        var doc = new DocumentSnapshot(new TemplateId("ram"))
        {
            ColorTop = "#ff00ff", ColorBottom = "#ff00ff",
            PortraitScale = 1.13f, PortraitX = 35, PortraitY = -20
        };
        var stationary = renderer.RenderPreview(doc, CoreTests.Assets, maxPreviewEdge: PreviewSandwich.MaxTextureEdge).Preview;
        var overlay = renderer.RenderPreviewSandwich(doc, CoreTests.Assets).Overlay;
        Assert.Equal((stationary.Width, stationary.Height), (overlay.Width, overlay.Height));
        int split = (int)Math.Round(196.0 * overlay.Width / 1205);
        // The strip is opaque except at the artwork edges. Neither the barcode nor the
        // portrait behind it should affect a single opaque pixel in the stationary view.
        int covered = 0;
        for (int y = 0; y < overlay.Height; y++)
        for (int x = 0; x < overlay.Width; x++)
        {
            int i = (y * overlay.Width + x) * 4;
            var pixel = overlay.Pixels.AsSpan(i, 4);
            if (x < split && pixel[3] == 255)
            {
                Assert.True(pixel.SequenceEqual(stationary.Pixels.AsSpan(i, 4)), $"Strip differs at {x},{y}");
                covered++;
            }
            if (x >= split && pixel[3] != 0 && pixel[0] == 255 && pixel[1] == 0 && pixel[2] == 255)
                Assert.Fail($"Color strip leaked into the portrait at {x},{y} (split {split})");
        }
        Assert.True(covered > 0);
    }

    [Theory]
    [InlineData("ram")]
    [InlineData("pass1")]
    [InlineData("pass2")]
    [InlineData("elite")]
#if EDITION_FULL
    [InlineData("as25")]
    [InlineData("badge")]
    [InlineData("card")]
    [InlineData("endfield")]
    [InlineData("floppy")]
    [InlineData("hangtag")]
    [InlineData("nameplate")]
    [InlineData("skinpass")]
#endif
    public void StaticLayersExcludePortraitAndPreserveProductionOutput(string id)
    {
        using var png = new MemoryStream();
        PngExport.Write(png, new RgbaBuffer(2, 2,
            [255, 0, 211, 255, 255, 0, 211, 207, 255, 0, 211, 197, 255, 0, 211, 250]));
        using var background = new MemoryStream();
        PngExport.Write(background, new RgbaBuffer(1, 1, [45, 86, 110, 255]));
        var snapshot = new DocumentSnapshot(new TemplateId(id))
        {
            PortraitBytes = png.ToArray(),
            BackgroundBytes = background.ToArray(),
            PortraitRevision = 1,
            PortraitAlphaLevelsEnabled = true,
            PortraitX = 14,
            PortraitY = -11,
            PortraitRotationDeg = 13,
            PortraitScaleX = 0.9f,
            PortraitScaleY = 1.2f,
            PortraitFlipH = true
        };
        using var renderer = new RenderService();
        var original = Fingerprint(renderer.Render(snapshot, CoreTests.Assets));
        var preview = renderer.RenderPreviewSandwich(snapshot, CoreTests.Assets);
        var empty = renderer.RenderPreviewSandwich(snapshot with { PortraitBytes = default }, CoreTests.Assets);

        int width = preview.Underlay.Width, height = preview.Underlay.Height;
        Assert.InRange(width, 1, PreviewSandwich.MaxTextureEdge);
        Assert.InRange(height, 1, PreviewSandwich.MaxTextureEdge);
        CheckBuffer(preview.Underlay);
        CheckBuffer(preview.Overlay);
        Assert.True(preview.Underlay.Pixels.AsSpan().SequenceEqual(empty.Underlay.Pixels));
        Assert.True(preview.Overlay.Pixels.AsSpan().SequenceEqual(empty.Overlay.Pixels));
        Assert.Contains(Enumerable.Range(0, width * height), i => preview.Overlay.Pixels[i * 4 + 3] > 0);
        Assert.Contains(Enumerable.Range(0, width * height), i => preview.Overlay.Pixels[i * 4 + 3] == 0);

        var placement = preview.Placement;
        Assert.Equal(id, placement.TemplateId);
        if (id is "card" or "nameplate" or "floppy")
        {
            var mask = Assert.IsType<RgbaBuffer>(preview.PortraitClipMask);
            CheckBuffer(mask);
            Assert.Contains(Enumerable.Range(0, width * height), i => mask.Pixels[i * 4 + 3] == 0);
            Assert.Contains(Enumerable.Range(0, width * height), i => mask.Pixels[i * 4 + 3] == 255);
        }
        else
            Assert.Null(preview.PortraitClipMask);

        var rect = placement.ComputeRect(2, 2, 1, 0, 0);
        if (id is "card" or "nameplate" or "floppy" or "skinpass" or "hangtag")
        {
            Assert.True(placement.PortraitBox.HasValue);
            if (id == "card") Assert.Equal((112f, 113f, 400f, 962f), (placement.PortraitBox.Value.Left,
                placement.PortraitBox.Value.Top, placement.PortraitBox.Value.Width, placement.PortraitBox.Value.Height));
            if (id == "nameplate") Assert.Equal((544f, 1370f), (rect.X + rect.W / 2, rect.Y + rect.H));
        }
        else
            Assert.Equal(PortraitPlacement.ComputeRect(id, placement.Width, placement.Height, 2, 2, 1, 0, 0), rect);

        Assert.Equal(original, Fingerprint(renderer.Render(snapshot, CoreTests.Assets)));

        void CheckBuffer(RgbaBuffer buffer)
        {
            Assert.Equal((width, height, width * height * 4), (buffer.Width, buffer.Height, buffer.Pixels.Length));
        }
    }

    [Fact]
    public void DocumentMaskStaysInDocumentCoordinatesWhenPortraitMoves()
    {
        using var renderer = new RenderService();
        var snapshot = new DocumentSnapshot(new TemplateId("pass2"))
        {
            PortraitMask = new PortraitMask([], StartOpaque: false)
        };
        var start = renderer.RenderPreviewSandwich(snapshot, CoreTests.Assets);
        var moved = renderer.RenderPreviewSandwich(snapshot with { PortraitX = 155, PortraitRotationDeg = 45 }, CoreTests.Assets);
        var mask = Assert.IsType<RgbaBuffer>(start.PortraitClipMask);
        Assert.DoesNotContain(mask.Pixels, value => value != 0);
        Assert.True(mask.Pixels.AsSpan().SequenceEqual(Assert.IsType<RgbaBuffer>(moved.PortraitClipMask).Pixels));
    }

    private static string[] Fingerprint(RenderResult result) =>
        [Digest(result.Preview), Digest(result.BackPreview!),
            .. result.Layers.Select(layer => $"{layer.Role}|{layer.Name}|{layer.Width}|{layer.Height}|{layer.OffsetX}|{layer.OffsetY}|{Digest(layer.Buffer)}")];

    private static string Digest(RgbaBuffer buffer) => Convert.ToHexString(SHA256.HashData(buffer.Pixels));
}
