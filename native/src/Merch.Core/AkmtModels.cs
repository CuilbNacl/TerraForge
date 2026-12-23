using System.Text.Json.Serialization;

namespace Merch.Core;

public sealed record AkmtManifest
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("version")] public string Version { get; init; } = "1.0.0";
    [JsonPropertyName("width")] public int Width { get; init; } = 1275;
    [JsonPropertyName("height")] public int Height { get; init; } = 2457;
    [JsonPropertyName("dpi")] public int Dpi { get; init; } = 600;
    [JsonPropertyName("thicknessMm")] public float ThicknessMm { get; init; } = 4f;
    [JsonPropertyName("defaultColorTop")] public string DefaultColorTop { get; init; } = "#dce16a";
    [JsonPropertyName("defaultColorBottom")] public string DefaultColorBottom { get; init; } = "#5b9028";
    [JsonPropertyName("layers")] public List<AkmtLayerSpec> Layers { get; init; } = [];
    [JsonPropertyName("promo")] public AkmtPromoSpec? Promo { get; init; }
}

public sealed record AkmtPromoSpec
{
    [JsonPropertyName("layout")] public string Layout { get; init; } = "side-by-side";
    [JsonPropertyName("gapPx")] public int GapPx { get; init; } = 1;
    [JsonPropertyName("maskAsset")] public string? MaskAsset { get; init; }
    [JsonPropertyName("overlayAsset")] public string? OverlayAsset { get; init; }
}

public sealed record AkmtLayerSpec
{
    [JsonPropertyName("type")] public string Type { get; init; } = "image";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("side")] public string Side { get; init; } = "front";
    [JsonPropertyName("role")] public string Role { get; init; } = "textWhite";
    [JsonPropertyName("src")] public string? Src { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("bind")] public string? Bind { get; init; }
    [JsonPropertyName("font")] public string? Font { get; init; }
    [JsonPropertyName("color")] public string? Color { get; init; }
    [JsonPropertyName("x")] public float X { get; init; }
    [JsonPropertyName("y")] public float Y { get; init; }
    [JsonPropertyName("w")] public float W { get; init; }
    [JsonPropertyName("h")] public float H { get; init; }
    [JsonPropertyName("fontSize")] public float FontSize { get; init; } = 48f;
    [JsonPropertyName("weight")] public float Weight { get; init; } = 700f;
    [JsonPropertyName("widthAxis")] public float WidthAxis { get; init; } = 100f;
    [JsonPropertyName("trackingEm")] public float TrackingEm { get; init; }
    [JsonPropertyName("align")] public string Align { get; init; } = "left";
    [JsonPropertyName("opacity")] public float Opacity { get; init; } = 1f;
    [JsonPropertyName("uppercase")] public bool Uppercase { get; init; }
    [JsonPropertyName("rotationDeg")] public float RotationDeg { get; init; }
    [JsonPropertyName("maxWidthPx")] public float MaxWidthPx { get; init; }
    [JsonPropertyName("autoRule")] public AkmtAutoRuleSpec? AutoRule { get; init; }
}

public sealed record AkmtAutoRuleSpec
{
    [JsonPropertyName("enabled")] public bool Enabled { get; init; }
    [JsonPropertyName("position")] public string Position { get; init; } = "bottom";
    [JsonPropertyName("gapPx")] public float GapPx { get; init; } = 12f;
    [JsonPropertyName("thicknessPx")] public float ThicknessPx { get; init; } = 4f;
    [JsonPropertyName("extraWidthPx")] public float ExtraWidthPx { get; init; }
    [JsonPropertyName("color")] public string? Color { get; init; }
}

public sealed record AkmtTemplatePackage(
    string Id,
    string SourcePath,
    bool IsInstalled,
    AkmtManifest Manifest,
    IReadOnlyDictionary<string, byte[]> Assets)
{
    public TemplateDefinition ToDefinition()
    {
        int w = Math.Clamp(Manifest.Width, 64, 8192);
        int h = Math.Clamp(Manifest.Height, 64, 8192);
        int dpi = Math.Clamp(Manifest.Dpi, 72, 1200);
        return new(
            Id: Id.StartsWith("ext:", StringComparison.Ordinal) ? Id : $"ext:{Id}",
            ChineseName: string.IsNullOrWhiteSpace(Manifest.Name) ? Id : Manifest.Name,
            EnglishName: string.IsNullOrWhiteSpace(Manifest.Name) ? Id : Manifest.Name,
            Editions: ["full", "lite"],
            Width: w,
            Height: h,
            ArtboardW: w * 72.0 / dpi,
            ArtboardH: h * 72.0 / dpi,
            ThicknessMm: Math.Clamp(Manifest.ThicknessMm, 0.5, 20),
            Dpi: dpi,
            PrivateFonts: []);
    }
}
