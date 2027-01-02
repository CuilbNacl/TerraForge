using System.Text.Json;
using Merch.Core;
using Xunit;

namespace Merch.Tests;

public class BrowseHistoryTests
{
    private static TemplateEntry Entry(string id) => new(new(id, "通行证", "Access Pass", [],
        1275, 2457, 54 * 72 / 25.4, 104 * 72 / 25.4, 4, 600, [], "contour1"), "背景 background");

    [Theory]
    [InlineData("通行证 背景 600 DPI")]
    [InlineData("pass 1275 × 2457 px")]
    [InlineData("54 104 mm")]
    [InlineData("EXTERNAL akmt CONTOUR1")]
    [InlineData("ext:one Access Background")]
    public void SearchCombinesSizeNamesAndMetadata(string terms)
    {
        var entry = Entry("ext:one");
        Assert.True(entry.Matches(terms));
        Assert.False(entry.Matches(terms + " absent"));
        Assert.Equal("54 × 104 mm", entry.Size);
    }

    [Fact]
    public void CategoriesRespectFavoritesAndUsageOrderAndIgnoreUnavailableTemplates()
    {
        TemplateEntry[] items = [Entry("one"), Entry("ext:one"), Entry("two")];
        var history = new BrowseHistory(["ONE", "one"], ["TWO", "missing", "one", "two"]);
        string[] Filter(TemplateFilter filter) => history.Filter(items, filter, null).Select(x => x.Template.Id).ToArray();
        Assert.Equal(["one"], Filter(TemplateFilter.Favorites));
        Assert.Equal(["two", "one"], Filter(TemplateFilter.Recent));
        Assert.Equal(["one", "two"], Filter(TemplateFilter.BuiltIn));
        Assert.Equal(["ext:one"], Filter(TemplateFilter.External));
        history.Visit("ext:one");
        history.Toggle("EXT:one");
        history.Toggle("one");
        Assert.Equal(["ext:one"], Filter(TemplateFilter.Favorites));
        Assert.Equal(["ext:one", "two", "one"], Filter(TemplateFilter.Recent));
        history.RemoveTemplate("ext:ONE");
        Assert.Empty(Filter(TemplateFilter.Favorites));
        Assert.Equal(["two", "one"], Filter(TemplateFilter.Recent));
    }

    [Theory]
    [InlineData("logo.svg", ImportSlotKind.CustomLogo, true)]
    [InlineData("logo.svg", ImportSlotKind.Background, false)]
    [InlineData("layer.psd", ImportSlotKind.Background, true)]
    [InlineData("layer.psd", ImportSlotKind.CustomLogo, false)]
    [InlineData("frame.BMP", ImportSlotKind.FrontPortrait, true)]
    [InlineData("frame.bmp", ImportSlotKind.BackImage, false)]
    [InlineData("file.akmt", ImportSlotKind.FrontPortrait, false)]
    [InlineData("file.tfproj", ImportSlotKind.FrontPortrait, false)]
    [InlineData("photo.webp", ImportSlotKind.BackImage, true)]
    public void AssetCompatibilityIsSlotSpecific(string path, ImportSlotKind slot, bool allowed) =>
        Assert.Equal(allowed, BrowseHistory.Accepts(path, slot));

    [Fact]
    public void HistoriesBoundAndDeduplicateAndRoundTripWithoutOpeningAnyFile()
    {
        var history = new BrowseHistory();
        string PathOf(int i) => Path.GetFullPath($"sample-{i}.png");
        for (int i = 0; i < 20; i++)
        {
            history.Visit($"t{i}");
            history.Remember(PathOf(i), ImportSlotKind.Background);
        }
        history.Remember(PathOf(19).ToUpperInvariant(), ImportSlotKind.Background);
        history.Remember(PathOf(19), ImportSlotKind.CustomLogo);
        history.Remember("relative.png", ImportSlotKind.CustomLogo);
        history.Remember(PathOf(1), (ImportSlotKind)99);
        var restored = new BrowseHistory(null, history.Recent, JsonSerializer.Deserialize<RecentAsset[]>(JsonSerializer.Serialize(history.Assets)));
        Assert.Equal(12, restored.Assets.Count);
        Assert.Equal(12, restored.Recent.Count);
        Assert.Equal("t8", restored.Recent.Last());
        Assert.Equal(ImportSlotKind.CustomLogo, restored.Assets[0].Slot);
        Assert.Equal(ImportSlotKind.Background, restored.Assets[1].Slot);
        Assert.Equal(PathOf(18), restored.Assets[2].Path);
        restored.Forget(new(PathOf(19), ImportSlotKind.Background));
        Assert.Equal(11, restored.Assets.Count);
        restored.ClearAssets();
        Assert.Empty(restored.Assets);
        Assert.NotEmpty(restored.Recent);
    }
}
