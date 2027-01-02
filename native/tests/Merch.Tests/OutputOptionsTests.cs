using System.Text.Json;
using Merch.Core;
using Xunit;

namespace Merch.Tests;

public sealed class OutputOptionsTests
{
    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(". ")]
    [InlineData("foo.")]
    [InlineData("../pass")]
    [InlineData(@"..\pass")]
    [InlineData("pass:alt")]
    [InlineData("a|b")]
    [InlineData("aux")]
    [InlineData("COM1.extra")]
    [InlineData("lpt²")]
    [InlineData("nul .txt")]
    [InlineData("a\nb")]
    public void InvalidNamesCannotBecomePairedOutputPaths(string name) => Assert.False(OutputOptions.ValidStem(name));

    [Fact]
    public void PairedPreviewUsesTheActualWriterNamingConvention()
    {
        var options = new OutputOptions(OutputKind.Both, OutputName.Custom, "  音律 - 01  ");
        string stem = options.Stem("ram", "sample.tfproj");
        Assert.Equal("音律 - 01", stem);
        Assert.True(OutputOptions.ValidStem(stem));
        var plan = PairedExportWriter.Plan(Path.GetFullPath("not-an-output-location"), stem);
        Assert.Equal([Path.GetFileName(plan.PngPath), Path.GetFileName(plan.PsdPath)], options.Files(stem));
    }

    [Fact]
    public void DefaultsAndProjectNamingHandleUntitledDocuments()
    {
        var quick = new OutputOptions();
        Assert.Equal("ram", quick.Stem("ram", "sample.tfproj"));
        var project = quick with { Naming = OutputName.Project };
        Assert.Equal("ram", project.Stem("ram", null));
        Assert.Equal("版本.2", project.Stem("ram", Path.Combine("folder", "版本.2.tfproj")));
        Assert.Equal(["ram-promo.png"], (quick with { Kind = OutputKind.Promo }).Files("ram"));
        Assert.Equal(["ram.psd"], (quick with { Kind = OutputKind.Print }).Files("ram"));
    }

    [Fact]
    public void InvalidPreferencesFallBackToSafeDefaults()
    {
        var invalid = new OutputOptions((OutputKind)99, (OutputName)(-1), null!, "relative");
        Assert.Equal(new OutputOptions(), invalid.Normalize());
        Assert.False(OutputOptions.ValidStem(new string('a',151)));
        Assert.True(OutputOptions.ValidStem(new string('a',150)));
    }

    [Fact]
    public void PreferencesRoundTripWithoutAnOverwriteDecision()
    {
        var settings = new OutputOptions(OutputKind.Print, OutputName.Custom, "小样", Path.GetFullPath("prints"));
        var json = JsonSerializer.Serialize(settings);
        Assert.Equal(settings, JsonSerializer.Deserialize<OutputOptions>(json)!.Normalize());
        Assert.DoesNotContain("Overwrite", json);
    }
}
