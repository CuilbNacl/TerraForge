using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

// Document colors are independent of the application appearance.
internal static class ArtworkSwatches
{
    public static readonly (string NameZh, string NameEn, string Top, string Bottom)[] GradientPresets =
    [
        ("结城理蓝", "Makoto Blue", "#0eb1f4", "#5066a0"),
        ("罗德岛青", "Rhodes Cyan", "#22d3ee", "#0284c7"),
        ("博士银灰", "Doctor Slate", "#94a3b8", "#475569"),
        ("赤红", "Crimson", "#f43f5e", "#9f1239"),
        ("琥珀金", "Amber Gold", "#fbbf24", "#b45309"),
        ("幻紫", "Phantom Violet", "#c084fc", "#6b21a8")
    ];

    public static LinearGradientBrush MakeVerticalGradient(string topHex, string bottomHex) => new()
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse(topHex), 0),
            new GradientStop(Color.Parse(bottomHex), 1)
        ]
    };

    public static LinearGradientBrush MakeDiagonalGradient(string topHex, string bottomHex) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse(topHex), 0),
            new GradientStop(Color.Parse(bottomHex), 1)
        ]
    };

    public static readonly string[] ThemePresets =
    [
        "#159ECF", "#dce16a", "#5b9028", "#82bf25", "#f59e0b",
        "#e11d48", "#8b5cf6", "#06b6d4", "#e5e7eb", "#1f2937"
    ];

    public static void UpdateSwatch(Border swatch, string? hex, string fallback = "#159ECF")
    {
        string value = !string.IsNullOrWhiteSpace(hex) ? hex.Trim() : fallback;
        if (value.Length is 4 or 7 && value[0] == '#' && Color.TryParse(value, out var parsed))
            swatch.Background = new SolidColorBrush(parsed);
        else
            swatch.Background = Brushes.Transparent;
    }
}
