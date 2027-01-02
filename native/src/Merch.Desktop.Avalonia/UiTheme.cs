using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Reusable Classic controls and drawing helpers (checkerboard tile,
/// section cards, editable slider readouts, buttons and dropzones).
/// </summary>
internal sealed partial class UiTheme
{
    public static DrawingBrush BuildCheckerboard(IBrush a, IBrush b, double cell = UiMetrics.CheckerCell)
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

    private void StyleButton(Button b, IBrush bg, IBrush fg, IBrush border, double fontSize = UiTypography.Body,
        FontWeight? weight = null, Thickness? padding = null, double radius = UiMetrics.ButtonRadius)
    {
        b.Background = bg;
        b.Foreground = fg;
        b.BorderBrush = border;
        b.BorderThickness = new Thickness(1);
        b.FontSize = fontSize;
        b.FontWeight = weight ?? FontWeight.Medium;
        b.Padding = padding ?? UiMetrics.ButtonPadding;
        b.CornerRadius = new CornerRadius(IsIndustrial ? 2 : radius);
        b.Classes.Set("tf-primary", IsIndustrial && ReferenceEquals(bg, Signal));
        b.Classes.Set("tf-selected", IsIndustrial && ReferenceEquals(bg, SelectedSurface));
        b.Classes.Set("tf-danger", IsIndustrial && ReferenceEquals(fg, DangerText));
        b.VerticalContentAlignment = VerticalAlignment.Center;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
    }

    public Border MakeSectionCard(TextBlock titleBlock, Control body)
    {
        var inner = new StackPanel { Spacing = 8 };
        titleBlock.FontSize = UiTypography.Section;
        titleBlock.FontWeight = FontWeight.Bold;
        titleBlock.Foreground = Text;
        inner.Children.Add(titleBlock);
        inner.Children.Add(body);
        return new Border
        {
            Background = PanelAlt,
            BorderBrush = Border,
            BorderThickness = new Thickness(1),
            CornerRadius = UiMetrics.Card,
            Padding = UiMetrics.SectionPadding,
            Child = inner
        };
    }

    public Border MakeDropzoneButtonHost(Button btn)
    {
        btn.Background = Brushes.Transparent;
        btn.BorderThickness = new Thickness(0);
        btn.Foreground = Text;
        btn.FontSize = UiTypography.Body;
        btn.FontWeight = FontWeight.SemiBold;
        btn.HorizontalAlignment = HorizontalAlignment.Stretch;
        btn.HorizontalContentAlignment = HorizontalAlignment.Center;
        btn.Padding = new Thickness(10, 10);
        var host = new Border { BorderThickness = new Thickness(1), Child = btn };
        StyleDropzone(host);
        return host;
    }

    public void StyleDropzone(Border host, bool active = false)
    {
        host.Background = active ? AccentTint : DropzoneBg;
        host.BorderBrush = active ? Accent : DropzoneBorder;
        host.CornerRadius = new(IsIndustrial ? 2 : UiMetrics.DropRadius);
    }

    public static BoxShadows MakeShadow(Color color, double blur = 28, double offsetY = 10) =>
        new(new BoxShadow { Blur = blur, OffsetX = 0, OffsetY = offsetY, Color = color });

    /// <summary>
    /// Creates a compact inline editable TextBox synchronized bidirectionally with a Slider.
    /// Automatically strips unit suffixes (%, °, mm, px) on edit and clamps to [Minimum, Maximum] on Enter / LostFocus.
    /// </summary>
    public static TextBox CreateEditableSliderBox(
        Slider slider,
        Func<double, string> format,
        double displayScale = 1.0,
        double width = 54,
        double fontSize = UiTypography.Small, bool arithmetic = false)
    {
        var box = new TextBox
        {
            Text = format(slider.Value),
            Width = width,
            MinHeight = 20,
            Padding = UiMetrics.ReadoutPadding,
            FontSize = fontSize,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = UiMetrics.Field,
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

            string raw = arithmetic ? box.Text ?? "" : StripUnitSuffix(box.Text ?? "");
            if (arithmetic ? Merch.Core.ParameterInput.TryEvaluate(raw, out double num) :
                double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out num) && double.IsFinite(num))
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
        if (arithmetic) box.TextChanging += (_, _) => { if (!syncing) dirty = true; };
        else box.TextChanged += (_, _) => { if (!syncing) dirty = true; };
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
        box.CornerRadius = theme.IsIndustrial ? new CornerRadius(2) : UiMetrics.Field;
        box.Background = theme.InputBg;
        box.Foreground = theme.Text;
        box.BorderBrush = theme.Border;
    }
}
