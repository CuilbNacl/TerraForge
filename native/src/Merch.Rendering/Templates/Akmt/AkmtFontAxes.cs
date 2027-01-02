using System.Globalization;
using Merch.Core;
using Merch.Rendering.Fonts;

namespace Merch.Rendering.Templates.Akmt;

internal static class AkmtFontAxes
{
    public static float ReadStretch(string? value) => ParseStretch(value) ?? 100f;

    public static FontAxisValue[] ForFace(FontEngine fonts, string path, AkmtFontSpec declaration, AkmtLayerSpec layer)
    {
        var weight = ReadRange(declaration.Weight, ParseWeight);
        var stretch = ReadRange(declaration.Stretch, ParseStretch);
        if (weight is null && stretch is null) return [];

        var axes = new List<FontAxisValue>(2);
        foreach (var axis in fonts.InspectFont(path).Axes)
        {
            var (range, requested) = axis.Tag switch
            {
                "wght" => (weight, layer.Weight),
                "wdth" => (stretch, layer.WidthAxis),
                _ => (null, 0f)
            };
            if (range is not { } allowed || !float.IsFinite(requested)) continue;

            // Clamp to the declared face, then to the actual font's supported range.
            float declaredValue = Math.Clamp(requested, allowed.Minimum, allowed.Maximum);
            axes.Add(new(axis.Tag, Math.Clamp(declaredValue, axis.Minimum, axis.Maximum)));
        }
        return axes.ToArray();
    }

    private static (float Minimum, float Maximum)? ReadRange(string? value, Func<string, float?> parse)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2) return null;
        float? first = parse(parts[0]);
        float? last = parse(parts[^1]);
        return first is { } min && last is { } max && min <= max ? (min, max) : null;
    }

    private static float? ParseWeight(string value) => value.ToLowerInvariant() switch
    {
        "normal" => 400f,
        "bold" => 700f,
        _ => ParseNumber(value) is { } number and >= 1 and <= 1000 ? number : null
    };

    private static float? ParseStretch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string token = value.Trim().ToLowerInvariant();
        return token switch
        {
            "ultra-condensed" => 50f,
            "extra-condensed" => 62.5f,
            "condensed" => 75f,
            "semi-condensed" => 87.5f,
            "normal" => 100f,
            "semi-expanded" => 112.5f,
            "expanded" => 125f,
            "extra-expanded" => 150f,
            "ultra-expanded" => 200f,
            _ => token.EndsWith('%') && ParseNumber(token[..^1]) is { } number and > 0 ? number : null
        };
    }

    private static float? ParseNumber(string value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) && float.IsFinite(number)
            ? number : null;
}
