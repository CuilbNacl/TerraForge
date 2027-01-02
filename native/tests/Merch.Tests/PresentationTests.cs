using System.Text.Json;
using Merch.Core;
using Merch.Rendering.Templates.BuiltIn;
using Xunit;

namespace Merch.Tests;

public sealed class PresentationTests
{
    private static readonly TemplateDefinition Template = new("ext:demo", "测试", "Demo", [], 8, 10, 8, 10, 3, 600, []);
    private static RgbaBuffer Solid(byte red, byte blue) =>
        new(8, 10, Enumerable.Range(0, 80).SelectMany(_ => new byte[] { red, 0, blue, 255 }).ToArray());

    private static RgbaBuffer Render(PromoLayout layout, string format = "side-by-side")
    {
        var doc = new DocumentSnapshot(Template.TemplateId) { PromoLayout = layout, PromoBgColor = "#223344" };
        var result = new RenderResult(Template, [], Solid(255, 0)) { BackPreview = Solid(0, 255) };
        var manifest = new AkmtManifest { Promo = new AkmtPromoSpec { Layout = format, GapPx = 3 } };
        return PromoRenderer.Render(doc, result, "", new(Template.Id, "", false, manifest, new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("side-by-side")]
    [InlineData("stacked")]
    public void NativeGapAndSidesSurviveIsolation(string format)
    {
        var native = Render(PromoLayout.Template, format);
        Assert.Equal(format == "stacked" ? (8, 23) : (19, 10), (native.Width, native.Height));
        Assert.Equal(Solid(255, 0).Pixels, Render(PromoLayout.Front, format).Pixels);
        Assert.Equal(Solid(0, 255).Pixels, Render(PromoLayout.Back, format).Pixels);
    }

    [Theory]
    [InlineData(PromoLayout.Pair, 19, 12)]
    [InlineData(PromoLayout.Staggered, 19, 14)]
    [InlineData(PromoLayout.Tilted, 23, 14)]
    public void ReflowKeepsFacesAndBackground(PromoLayout layout, int w, int h)
    {
        var r = Render(layout);
        Assert.Equal((w, h), (r.Width, r.Height));
        Assert.Equal(new byte[] { 34, 51, 68, 255 }, r.Pixels[..4]);
        Assert.Equal(255, r.Pixels[4 * ((h / 2) * w + w / 4)]);
        Assert.Equal(255, r.Pixels[4 * ((h / 2) * w + 3 * w / 4) + 2]);
        Assert.Equal(r.Pixels, Render(layout, "stacked").Pixels);
    }

    [Fact]
    public void FrontOnlyTemplateDoesNotInventReverse() =>
        Assert.Equal(Solid(255, 0).Pixels, Render(PromoLayout.Back, "front-only").Pixels);

    [Fact]
    public void LayoutInvalidatesExportAndSurvivesControlResync()
    {
        var settings = new PromoSettingsState();
        var before = settings.Snapshot;
        Assert.True(settings.SetLayout(PromoLayout.Tilted));
        Assert.False(settings.CanCommitExport(before.Version));
        Assert.False(settings.SetLayout(PromoLayout.Tilted));
        Assert.False(settings.SetLayout((PromoLayout)45));
        Assert.Equal(PromoLayout.Tilted, settings.ApplyExternal("#333333", 0.8f, false).Layout);
        Assert.Equal(PromoLayout.Template, settings.ApplyExternal("#333333", 0.8f, false, (PromoLayout)45).Layout);
    }

    [Fact]
    public void OldProjectsKeepTemplateLayoutAndNewChoicesRoundTrip()
    {
        var doc = new DocumentSnapshot(Template.TemplateId);
        var old = JsonSerializer.Serialize(doc);
        Assert.DoesNotContain("PromoLayout", old);
        Assert.Equal(PromoLayout.Template, JsonSerializer.Deserialize<DocumentSnapshot>(old)!.PromoLayout);
        var json = JsonSerializer.Serialize(doc with { PromoLayout = PromoLayout.Back });
        Assert.Equal(PromoLayout.Back, JsonSerializer.Deserialize<DocumentSnapshot>(json)!.PromoLayout);
    }

    [Fact]
    public void CameraBookmarkBoundsAndPersistence()
    {
        var saved = new CameraBookmark(1, .1f, 250, -18, 40, 25, 35, false, 2);
        Assert.True(saved.IsValid());
        Assert.Equal(saved, JsonSerializer.Deserialize<CameraBookmark>(JsonSerializer.Serialize(saved)));
        Assert.False((saved with { PanX = float.NaN }).IsValid());
        Assert.False((saved with { Distance = 0 }).IsValid());
        Assert.False((saved with { Layout = 3 }).IsValid());
        Assert.False((saved with { Back = double.PositiveInfinity }).IsValid());
    }

    [Theory]
    [InlineData(LayerRole.Back, true)]
    [InlineData(LayerRole.WhiteInkBack, true)]
    [InlineData(LayerRole.TextWhite, false)]
    [InlineData(LayerRole.Character, false)]
    [InlineData(LayerRole.TextColor, false)]
    public void InspectionGroupsUsePlateRole(LayerRole role, bool back) => Assert.Equal(back, LayerInspection.IsBack(role));

    [Fact]
    public void DuplicatePlateNamesKeepIndependentVisibility()
    {
        var layer = new RenderedLayer(LayerRole.Character, "A", Solid(255, 0));
        var keys = LayerInspection.Keys([layer, layer with { Role = LayerRole.Back }, layer]).ToArray();
        Assert.Equal(3, keys.Distinct().Count());
        Assert.Equal(1, keys[2].Occurrence);
    }
}
