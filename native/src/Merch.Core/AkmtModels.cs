using System.Text.Json.Serialization;

namespace Merch.Core;

public sealed record AkmtManifest
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("englishName")] public string? EnglishName { get; init; }
    [JsonPropertyName("version")] public string Version { get; init; } = "1.0.0";
    [JsonPropertyName("width")] public int Width { get; init; } = 1275;
    [JsonPropertyName("height")] public int Height { get; init; } = 2457;
    [JsonPropertyName("artboardW")] public double ArtboardW { get; init; }
    [JsonPropertyName("artboardH")] public double ArtboardH { get; init; }
    [JsonPropertyName("dpi")] public int Dpi { get; init; } = 600;
    [JsonPropertyName("thicknessMm")] public float ThicknessMm { get; init; } = 4f;
    [JsonPropertyName("contour")] public string? Contour { get; init; }
    [JsonPropertyName("defaultColorTop")] public string DefaultColorTop { get; init; } = "#dce16a";
    [JsonPropertyName("defaultColorBottom")] public string DefaultColorBottom { get; init; } = "#5b9028";
    [JsonPropertyName("defaultBottomColorLeft")] public string? DefaultBottomColorLeft { get; init; }
    [JsonPropertyName("defaultBottomColorRight")] public string? DefaultBottomColorRight { get; init; }
    [JsonPropertyName("defaultEnglishName")] public string? DefaultEnglishName { get; init; }
    [JsonPropertyName("defaultBadgeDataNo")] public string? DefaultBadgeDataNo { get; init; }
    [JsonPropertyName("defaultFactionText")] public string? DefaultFactionText { get; init; }
    [JsonPropertyName("splitFrontLayers")] public bool SplitFrontLayers { get; init; }
    [JsonPropertyName("supportsBackground")] public bool SupportsBackground { get; init; }
    [JsonPropertyName("supportsDualBottomColors")] public bool SupportsDualBottomColors { get; init; }
    [JsonPropertyName("supportsBackBadgeTransform")] public bool SupportsBackBadgeTransform { get; init; }
    [JsonPropertyName("supportsFactionText")] public bool SupportsFactionText { get; init; }
    [JsonIgnore] public string? StudioPreset { get; init; }
    [JsonIgnore] public IReadOnlyList<AkmtFontSpec> Fonts { get; init; } = [];
    [JsonPropertyName("layers")] public List<AkmtLayerSpec> Layers { get; init; } = [];
    [JsonPropertyName("promo")] public AkmtPromoSpec? Promo { get; init; }
}

public sealed record AkmtFontSpec(string Family, string Asset, string? Weight, string? Stretch);

public sealed record AkmtPromoSpec
{
    [JsonPropertyName("layout")] public string Layout { get; init; } = "side-by-side";
    [JsonPropertyName("gapPx")] public int GapPx { get; init; } = 1;
    [JsonPropertyName("maskAsset")] public string? MaskAsset { get; init; }
    [JsonPropertyName("overlayAsset")] public string? OverlayAsset { get; init; }
    [JsonPropertyName("baseAlpha")] public byte BaseAlpha { get; init; }
    [JsonPropertyName("backBackgroundPassThrough")] public bool BackBackgroundPassThrough { get; init; }
}

public sealed record AkmtGradientRegionSpec
{
    [JsonPropertyName("x")] public float X { get; init; }
    [JsonPropertyName("y")] public float Y { get; init; }
    [JsonPropertyName("w")] public float W { get; init; }
    [JsonPropertyName("h")] public float H { get; init; }
    [JsonPropertyName("x0")] public float X0 { get; init; }
    [JsonPropertyName("y0")] public float Y0 { get; init; }
    [JsonPropertyName("x1")] public float X1 { get; init; }
    [JsonPropertyName("y1")] public float Y1 { get; init; }
    [JsonPropertyName("color0")] public string Color0 { get; init; } = "colorBottom";
    [JsonPropertyName("color1")] public string Color1 { get; init; } = "colorTop";
}

public sealed record AkmtTintGradientSpec
{
    [JsonPropertyName("x0")] public float X0 { get; init; }
    [JsonPropertyName("y0")] public float Y0 { get; init; }
    [JsonPropertyName("x1")] public float X1 { get; init; }
    [JsonPropertyName("y1")] public float Y1 { get; init; }
    [JsonPropertyName("color0")] public string Color0 { get; init; } = "colorBottom";
    [JsonPropertyName("color1")] public string Color1 { get; init; } = "colorTop";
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
    [JsonPropertyName("subBind")] public string? SubBind { get; init; }
    [JsonPropertyName("prefix")] public string? Prefix { get; init; }
    [JsonPropertyName("defaultText")] public string? DefaultText { get; init; }
    [JsonPropertyName("font")] public string? Font { get; init; }
    [JsonPropertyName("color")] public string? Color { get; init; }
    [JsonPropertyName("x")] public float X { get; init; }
    [JsonPropertyName("y")] public float Y { get; init; }
    [JsonPropertyName("w")] public float W { get; init; }
    [JsonPropertyName("h")] public float H { get; init; }
    [JsonPropertyName("fontSize")] public float FontSize { get; init; } = 48f;
    [JsonPropertyName("subFontSize")] public float SubFontSize { get; init; }
    [JsonPropertyName("scaleWithTextScale")] public bool? ScaleWithTextScale { get; init; }
    [JsonPropertyName("weight")] public float Weight { get; init; } = 700f;
    [JsonPropertyName("widthAxis")] public float WidthAxis { get; init; } = 100f;
    [JsonPropertyName("trackingEm")] public float TrackingEm { get; init; }
    [JsonIgnore] public float? TextBoxLineHeight { get; init; }
    [JsonPropertyName("align")] public string Align { get; init; } = "left";
    [JsonPropertyName("opacity")] public float Opacity { get; init; } = 1f;
    [JsonPropertyName("uppercase")] public bool Uppercase { get; init; }
    [JsonPropertyName("rotationDeg")] public float RotationDeg { get; init; }
    [JsonPropertyName("maxWidthPx")] public float MaxWidthPx { get; init; }
    [JsonPropertyName("mirrored")] public bool Mirrored { get; init; }
    [JsonPropertyName("tintGradient")] public AkmtTintGradientSpec? TintGradient { get; init; }
    [JsonPropertyName("gradients")] public List<AkmtGradientRegionSpec>? Gradients { get; init; }
    [JsonPropertyName("backBadgeTransform")] public bool BackBadgeTransform { get; init; }
    [JsonPropertyName("pivotX")] public float PivotX { get; init; }
    [JsonPropertyName("pivotY")] public float PivotY { get; init; }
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
    // Identity of the bytes actually loaded, independent of later edits to SourcePath.
    internal string? ArchiveDigest { get; init; }

    public TemplateDefinition ToDefinition()
    {
        int w = Math.Clamp(Manifest.Width, 64, 8192);
        int h = Math.Clamp(Manifest.Height, 64, 8192);
        int dpi = Math.Clamp(Manifest.Dpi, 72, 1200);
        double artW = Manifest.ArtboardW > 1 && double.IsFinite(Manifest.ArtboardW) ? Manifest.ArtboardW : w * 72.0 / dpi;
        double artH = Manifest.ArtboardH > 1 && double.IsFinite(Manifest.ArtboardH) ? Manifest.ArtboardH : h * 72.0 / dpi;
        string zhName = string.IsNullOrWhiteSpace(Manifest.Name) ? Id : Manifest.Name;
        string enName = string.IsNullOrWhiteSpace(Manifest.EnglishName) ? zhName : Manifest.EnglishName;
        return new(
            Id: Id.StartsWith("ext:", StringComparison.Ordinal) ? Id : $"ext:{Id}",
            ChineseName: zhName,
            EnglishName: enName,
            Editions: ["full", "lite"],
            Width: w,
            Height: h,
            ArtboardW: artW,
            ArtboardH: artH,
            ThicknessMm: Math.Clamp(Manifest.ThicknessMm, 0.5, 20),
            Dpi: dpi,
            PrivateFonts: [],
            ContourId: Manifest.StudioPreset is { } preset ? TemplateContours.ResolveStudioPreset(preset)
                : string.IsNullOrWhiteSpace(Manifest.Contour) ? null : Manifest.Contour.Trim())
        {
            UsesStudioPreset = Manifest.StudioPreset is not null,
            // Layered passes with a linked background use the same full-height frame on both sides.
            FullHeightPortrait = Manifest.SplitFrontLayers && Manifest.SupportsBackground
                && string.Equals(Manifest.Contour?.Trim(), "pass", StringComparison.OrdinalIgnoreCase)
        };
    }
}
