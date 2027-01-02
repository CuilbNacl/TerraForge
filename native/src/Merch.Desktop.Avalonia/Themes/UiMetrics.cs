using Avalonia;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

// Avalonia logical units, matching the original Classic control templates. These are
// appearance values only. Workspace sizes, hit targets and user zoom stay with views.
internal static class UiTypography
{
    public const double RulerSize = 8.5;
    public const double StudioRulerSize = 9;
    public const double Thumbnail = 10;
    public const double Caption = 10.5;
    public const double Small = 11;
    public const double Compact = 11.5;
    public const double Body = 12;
    public const double Section = 12.5;
    public const double Emphasis = 13;
    public const double Title = 15;
    public const double Favorite = 16;
    public static readonly FontFamily ColorValue = new("Consolas, Cascadia Mono, monospace");
    public static readonly Typeface Ruler = new("Consolas, Microsoft YaHei, sans-serif");
}

internal static class UiMetrics
{
    public const double ButtonRadius = 6;
    public const double DropRadius = 6;
    public const double CheckerCell = 10;
    public static readonly Thickness SectionPadding = new(11, 10);
    public static readonly Thickness ButtonPadding = new(10, 5);
    public static readonly Thickness ReadoutPadding = new(4, 1);
    public static readonly CornerRadius Chip = new(3);
    public static readonly CornerRadius Field = new(4);
    public static readonly CornerRadius Tile = new(5);
    public static readonly CornerRadius Toolbar = new(6);
    public static readonly CornerRadius Selector = new(7);
    public static readonly CornerRadius Card = new(8);
    public static readonly CornerRadius Panel = new(10);
    public static readonly CornerRadius StudioDrop = new(12);
    public static readonly CornerRadius StudioPill = new(14);
    public static readonly CornerRadius Circle = new(99);
}
