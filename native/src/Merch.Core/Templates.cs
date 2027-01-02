namespace Merch.Core;

public readonly record struct TemplateId(string Value)
{
    public static readonly TemplateId Ram = new("ram");
    public static readonly TemplateId As25 = new("as25");
    public override string ToString() => Value;
}

public sealed record TemplateDefinition(
    string Id, string ChineseName, string EnglishName, string[] Editions,
    int Width, int Height, double ArtboardW, double ArtboardH, double ThicknessMm,
    int Dpi, string[] PrivateFonts, string? ContourId = null)
{
    public bool UsesStudioPreset { get; init; }
    public bool FullHeightPortrait { get; init; }
    public TemplateId TemplateId => new(Id);
    public override string ToString() => ChineseName;
}
