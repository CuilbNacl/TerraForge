using Merch.Core;
using Xunit;

namespace Merch.Tests;

public sealed class CoreTests
{
    internal static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "assets");

    [Theory]
    [InlineData("native build", "native build")]
    [InlineData("项目 空格/解包", "项目 空格/解包")]
    [InlineData("发布/Merch Preview.app/Contents/MacOS", "发布")]
    public void PortableRootFollowsInstallLayout(string executable, string expected)
    {
        var basePath = Path.GetTempPath();
        Assert.Equal(Path.GetFullPath(Path.Combine(basePath, expected)),
            PortablePaths.ResolveRoot([], Path.Combine(basePath, executable)));
    }

    [Fact]
    public void ExplicitPortableRootWinsOverAppImage()
    {
        var basePath = Path.GetTempPath();
        string image = Path.Combine(basePath, "下载 目录", "Merch.AppImage");
        Assert.Equal(Path.GetDirectoryName(image), PortablePaths.ResolveRoot([], basePath, image));
        string custom = Path.Combine(basePath, "便携 根目录");
        Assert.Equal(custom, PortablePaths.ResolveRoot(["--portable-root", custom], basePath, image));
        Assert.Throws<ArgumentException>(() => PortablePaths.ResolveRoot(["--portable-root"], basePath));
    }

    [Fact]
    public void EditionFiltersTemplatesAndComputeFontClosure()
    {
        var full = TemplateCatalog.Load(Assets, Edition.Full);
        var lite = TemplateCatalog.Load(Assets, Edition.Lite);
        Assert.Equal(12, full.Templates.Count);
        Assert.Equal(12, full.Templates.Select(t => t.Id).Distinct().Count());
        Assert.Equal(new[] { "ram", "pass1", "pass2", "elite" }, lite.Templates.Select(t => t.Id));
        const string serif = "SourceHanSerifSC-Bold.otf";
        Assert.Equal(3, full.RequiredFonts.Count);
        Assert.Equal(2, lite.RequiredFonts.Count);
        Assert.Contains(serif, full.RequiredFonts);
        Assert.DoesNotContain(serif, lite.RequiredFonts);
        Assert.Equal("skinpass", Assert.Single(full.Templates, t => t.PrivateFonts.Contains(serif)).Id);
        var installed = Directory.GetFiles(Path.Combine(Assets, "fonts"))
            .Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(TemplateCatalog.Load(Assets).RequiredFonts.ToArray(), installed);
    }

    [Fact]
    public void Code39UsesGuardsQuietZonesAndWideElements()
    {
        var runs = Code39.Encode("a");
        Assert.Equal(new BarcodeRun(false, 10), runs[0]);
        Assert.Equal(new BarcodeRun(false, 10), runs[^1]);
        int[] star = [1, 3, 1, 1, 3, 1, 3, 1, 1];
        Assert.Equal(star, runs.Skip(1).Take(9).Select(r => r.Modules));
        Assert.Equal(star, runs.Skip(21).Take(9).Select(r => r.Modules));
        Assert.Equal(new[] { 3, 1, 1, 1, 1, 3, 1, 1, 3 }, runs.Skip(11).Take(9).Select(r => r.Modules));
        Assert.All(runs.Zip(runs.Skip(1)), adjacent => Assert.NotEqual(adjacent.First.IsBar, adjacent.Second.IsBar));
        Assert.Throws<ArgumentException>(() => Code39.Encode("A*B"));
        Assert.Throws<ArgumentException>(() => Code39.Encode("阿米娅"));
    }

    [Fact]
    public void Code128UsesStartCForNumericPairsAndDropsUnsupportedCharacters()
    {
        int[] reference = [2, 1, 1, 2, 3, 2, 1, 1, 2, 2, 3, 2, 1, 2, 2, 2, 3, 1, 2, 3, 3, 1, 1, 1, 2];
        Assert.Equal(reference, Code128.Encode("1兔2"));
        Assert.Empty(Code128.Encode("兔"));
    }

    [Fact]
    public void Code39LayoutAnchorsAtBottomWithTheSameFitAndStrokeAsHorizontal()
    {
        var horizontal = Code39.Layout("a*兔", 6.8f, 15, 3, false, -0.25f);
        var vertical = Code39.Layout("A", 6.8f, 15, 3, false, -0.25f, fromBottom: true);
        Assert.Equal(5, horizontal.Count);
        Assert.Equal(2.75f, horizontal[0].Extent);
        Assert.Equal(0.125f, horizontal[0].Offset);
        Assert.Equal(horizontal.Select(bar => new Code39Bar(bar.Offset - 15, bar.Extent)), vertical);
        Assert.Equal(15, Code39.Layout("A", 1, 100, 3, true, 0).Count);
    }
}
