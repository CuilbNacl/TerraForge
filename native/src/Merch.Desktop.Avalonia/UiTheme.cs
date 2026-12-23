using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Faithful v1.6 design tokens and reusable controls (dark/light palettes, checkerboard tile,
/// section cards, hex color swatches, tabular slider readouts, pill buttons, dashed dropzones).
/// </summary>
internal sealed class UiTheme
{
    public bool IsLight { get; }

    public IBrush Bg { get; }
    public IBrush Panel { get; }
    public IBrush PanelAlt { get; }
    public IBrush Border { get; }
    public IBrush Text { get; }
    public IBrush Muted { get; }
    public IBrush Accent { get; }
    public IBrush AccentHover { get; }
    public IBrush AccentInk { get; }
    public IBrush AccentTint { get; }
    public IBrush AccentTintBorder { get; }
    public IBrush InputBg { get; }
    public IBrush StageBg { get; }
    public IBrush TabsBg { get; }
    public IBrush DropzoneBg { get; }
    public IBrush DropzoneBorder { get; }
    public IBrush CheckerA { get; }
    public IBrush CheckerB { get; }
    public IBrush DangerText { get; }
    public Color ShadowColor { get; }
    public IBrush Checkerboard { get; }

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

    public UiTheme(bool isLight)
    {
        IsLight = isLight;
        if (isLight)
        {
            Bg = Brush.Parse("#eef2f7");
            Panel = Brush.Parse("#ffffff");
            PanelAlt = Brush.Parse("#f5f7fb");
            Border = Brush.Parse("#d7e0ec");
            Text = Brush.Parse("#161d29");
            Muted = Brush.Parse("#5b667c");
            Accent = Brush.Parse("#0369a1");
            AccentHover = Brush.Parse("#075985");
            AccentInk = Brush.Parse("#ffffff");
            AccentTint = Brush.Parse("#1a0369a1");
            AccentTintBorder = Brush.Parse("#550369a1");
            InputBg = Brush.Parse("#ffffff");
            StageBg = Brush.Parse("#e3e8f0");
            TabsBg = Brush.Parse("#f8fafd");
            DropzoneBg = Brush.Parse("#0a0284c7");
            DropzoneBorder = Brush.Parse("#9eb0c7");
            CheckerA = Brush.Parse("#edf1f7");
            CheckerB = Brush.Parse("#dce3ee");
            DangerText = Brush.Parse("#be123c");
            ShadowColor = Color.FromArgb(42, 15, 23, 42);
        }
        else
        {
            Bg = Brush.Parse("#111318");
            Panel = Brush.Parse("#191c24");
            PanelAlt = Brush.Parse("#212632");
            Border = Brush.Parse("#2c3344");
            Text = Brush.Parse("#eef1f7");
            Muted = Brush.Parse("#8b95ad");
            Accent = Brush.Parse("#0eb1f4");
            AccentHover = Brush.Parse("#35c2ff");
            AccentInk = Brush.Parse("#06141f");
            AccentTint = Brush.Parse("#240eb1f4");
            AccentTintBorder = Brush.Parse("#590eb1f4");
            InputBg = Brush.Parse("#13161d");
            StageBg = Brush.Parse("#0d0f13");
            TabsBg = Brush.Parse("#151820");
            DropzoneBg = Brush.Parse("#2e000000");
            DropzoneBorder = Brush.Parse("#4a5572");
            CheckerA = Brush.Parse("#20242c");
            CheckerB = Brush.Parse("#2a2f3a");
            DangerText = Brush.Parse("#fb7185");
            ShadowColor = Color.FromArgb(120, 0, 0, 0);
        }
        Checkerboard = BuildCheckerboard(CheckerA, CheckerB);
    }

    public static DrawingBrush BuildCheckerboard(IBrush a, IBrush b, double cell = 10)
    {
        double size = cell * 2;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing { Brush = a, Geometry = new RectangleGeometry(new Rect(0, 0, size, size)) });
        group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(0, 0, cell, cell)) });
        group.Children.Add(new GeometryDrawing { Brush = b, Geometry = new RectangleGeometry(new Rect(cell, cell, cell, cell)) });
        return new DrawingBrush
        {
            Drawing = group,
            TileMode = TileMode.Tile,
            SourceRect = new RelativeRect(0, 0, size, size, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, size, size, RelativeUnit.Absolute),
            Stretch = Stretch.None
        };
    }

    public static void StyleButton(Button b, IBrush bg, IBrush fg, IBrush border, double fontSize = 12,
        FontWeight? weight = null, Thickness? padding = null, double radius = 6)
    {
        b.Background = bg;
        b.Foreground = fg;
        b.BorderBrush = border;
        b.BorderThickness = new Thickness(1);
        b.FontSize = fontSize;
        b.FontWeight = weight ?? FontWeight.Medium;
        b.Padding = padding ?? new Thickness(10, 5);
        b.CornerRadius = new CornerRadius(radius);
        b.VerticalContentAlignment = VerticalAlignment.Center;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
    }

    public Border MakeSectionCard(TextBlock titleBlock, Control body)
    {
        var inner = new StackPanel { Spacing = 8 };
        titleBlock.FontSize = 12.5;
        titleBlock.FontWeight = FontWeight.Bold;
        titleBlock.Foreground = Text;
        inner.Children.Add(titleBlock);
        inner.Children.Add(body);
        return new Border
        {
            Background = PanelAlt,
            BorderBrush = Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 10),
            Child = inner
        };
    }

    public Border MakeDropzoneButtonHost(Button btn, bool dashed = false)
    {
        btn.Background = Brushes.Transparent;
        btn.BorderThickness = new Thickness(0);
        btn.Foreground = Text;
        btn.FontSize = 12;
        btn.FontWeight = FontWeight.SemiBold;
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Center;
        btn.Padding = new Thickness(10, 10);
        var host = new Border
        {
            Background = DropzoneBg,
            BorderBrush = DropzoneBorder,
            BorderThickness = new Thickness(dashed ? 0 : 1),
            CornerRadius = new CornerRadius(6)
        };
        if (dashed)
        {
            var outline = new global::Avalonia.Controls.Shapes.Rectangle
            {
                RadiusX = 6, RadiusY = 6, StrokeThickness = 1,
                StrokeDashArray = new global::Avalonia.Collections.AvaloniaList<double> { 4, 3 },
                IsHitTestVisible = false
            };
            outline.Bind(global::Avalonia.Controls.Shapes.Shape.StrokeProperty, host.GetObservable(global::Avalonia.Controls.Border.BorderBrushProperty));
            host.Child = new Grid { Children = { btn, outline } };
        }
        else host.Child = btn;
        return host;
    }

    public static BoxShadows MakeShadow(Color color, double blur = 28, double offsetY = 10) =>
        new(new BoxShadow { Blur = blur, OffsetX = 0, OffsetY = offsetY, Color = color });

    public static void UpdateSwatch(Border swatch, string? hex, string fallback = "#159ECF")
    {
        string value = !string.IsNullOrWhiteSpace(hex) ? hex.Trim() : fallback;
        if (value.Length is 4 or 7 && value[0] == '#' && Color.TryParse(value, out var parsed))
            swatch.Background = new SolidColorBrush(parsed);
        else
            swatch.Background = Brushes.Transparent;
    }

    /// <summary>
    /// Creates a compact inline editable TextBox synchronized bidirectionally with a Slider.
    /// Automatically strips unit suffixes (%, °, mm, px) on edit and clamps to [Minimum, Maximum] on Enter / LostFocus.
    /// </summary>
    public static TextBox CreateEditableSliderBox(
        Slider slider,
        Func<double, string> format,
        double displayScale = 1.0,
        double width = 54,
        double fontSize = 11)
    {
        var box = new TextBox
        {
            Text = format(slider.Value),
            Width = width,
            MinHeight = 20,
            Padding = new Thickness(4, 1),
            FontSize = fontSize,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1)
        };
        ToolTip.SetTip(box, "可直接输入数值，按 Enter 确认 / Esc 取消");

        bool syncing = false;
        bool dirty = false;
        bool cancelOnBlur = false;
        string lastSliderText = format(slider.Value);

        void SyncFromSlider()
        {
            if (syncing || box.IsFocused) return;
            syncing = true;
            lastSliderText = format(slider.Value);
            box.Text = lastSliderText;
            dirty = false;
            syncing = false;
        }

        static string StripUnitSuffix(string s)
        {
            s = s.Trim();
            foreach (var u in new[] { "mm", "px", "%", "°" })
            {
                if (s.EndsWith(u, StringComparison.OrdinalIgnoreCase))
                {
                    s = s[..^u.Length].TrimEnd();
                    break;
                }
            }
            return s;
        }

        void RevertDisplay()
        {
            syncing = true;
            lastSliderText = format(slider.Value);
            box.Text = lastSliderText;
            dirty = false;
            syncing = false;
        }

        void Commit()
        {
            if (syncing) return;
            if (cancelOnBlur)
            {
                cancelOnBlur = false;
                RevertDisplay();
                return;
            }
            if (!dirty)
            {
                // Avoid rewriting rounded display text (e.g. 123.4% shown as 123%) when user didn't edit.
                RevertDisplay();
                return;
            }

            string raw = StripUnitSuffix(box.Text ?? "");
            if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double num)
                && double.IsFinite(num))
            {
                double v = num / (displayScale <= 0 ? 1.0 : displayScale);
                v = Math.Clamp(v, slider.Minimum, slider.Maximum);
                if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
                    v = slider.Minimum + Math.Round((v - slider.Minimum) / slider.TickFrequency) * slider.TickFrequency;
                v = Math.Clamp(v, slider.Minimum, slider.Maximum);
                syncing = true;
                slider.Value = v;
                lastSliderText = format(slider.Value);
                box.Text = lastSliderText;
                dirty = false;
                syncing = false;
            }
            else
            {
                RevertDisplay();
            }
        }

        slider.ValueChanged += (_, _) => SyncFromSlider();
        box.TextChanged += (_, _) => { if (!syncing) dirty = true; };
        box.GotFocus += (_, e) =>
        {
            dirty = false;
            cancelOnBlur = false;
            if (e.NavigationMethod == global::Avalonia.Input.NavigationMethod.Tab ||
                e.NavigationMethod == global::Avalonia.Input.NavigationMethod.Directional)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() => box.SelectAll());
            }
        };
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == global::Avalonia.Input.Key.Enter)
            {
                Commit();
                cancelOnBlur = false;
                dirty = false;
                TopLevel.GetTopLevel(box)?.FocusManager?.Focus(null);
                e.Handled = true;
            }
            else if (e.Key == global::Avalonia.Input.Key.Escape)
            {
                cancelOnBlur = true;
                RevertDisplay();
                TopLevel.GetTopLevel(box)?.FocusManager?.Focus(null);
                e.Handled = true;
            }
        };
        return box;
    }

    public static void StyleSliderBox(TextBox box, UiTheme theme)
    {
        box.Background = theme.InputBg;
        box.Foreground = theme.Text;
        box.BorderBrush = theme.Border;
    }
}
