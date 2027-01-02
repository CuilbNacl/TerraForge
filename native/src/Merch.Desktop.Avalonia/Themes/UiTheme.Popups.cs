using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Merch.Desktop.Avalonia;

internal sealed partial class UiTheme
{
    // Use Fluent's dynamic resources so detached popup roots keep their native
    // placement, keyboard navigation, dismissal and pointer handling.
    private void InstallFlyoutStyles(Styles styles)
    {
        // The Fluent 456 DIP cap clips the multi-column template and asset browsers.
        styles.Add(new Style(s => s.OfType<FlyoutPresenter>().Class("tf-browser"))
        {
            Setters = { new Setter(FlyoutPresenter.MaxWidthProperty, 820d) }
        });
        styles.Resources["FlyoutPresenterBackground"] = Panel;
        styles.Resources["FlyoutPresenterBorderBrush"] = IsIndustrial ? DropzoneBorder : Border;
    }

    private void InstallPopupResources(Styles styles, IBrush hover, IBrush pressed, IBrush focus)
    {
        var r = styles.Resources;
        r["OverlayCornerRadius"] = new CornerRadius(2);
        r["MenuFlyoutPresenterBackground"] = Panel;
        r["MenuFlyoutPresenterBorderBrush"] = DropzoneBorder;
        r["ToolTipBackground"] = Panel;
        r["ToolTipBorderBrush"] = DropzoneBorder;
        r["ToolTipForeground"] = Text;
        r["MenuFlyoutItemForeground"] = r["MenuFlyoutItemForegroundPointerOver"] = Text;
        r["MenuFlyoutItemBackgroundPointerOver"] = hover;
        r["MenuFlyoutItemBackgroundPressed"] = pressed;
        r["MenuFlyoutItemForegroundPressed"] = Text;
        r["ComboBoxDropDownBackground"] = Panel;
        r["ComboBoxDropDownBorderBrush"] = DropzoneBorder;
        r["ComboBoxItemBackgroundPointerOver"] = hover;
        r["ComboBoxItemBackgroundPressed"] = pressed;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            r["ComboBoxItemBackgroundSelected" + state] = SelectedSurface;
            r["ComboBoxItemForegroundSelected" + state] = SelectedInk;
            r["RadioButtonOuterEllipseCheckedFill" + state] = focus;
            r["RadioButtonOuterEllipseCheckedStroke" + state] = focus;
            r["RadioButtonCheckGlyphFill" + state] = IsLight ? PanelAlt : AccentInk;
        }
        r["TabItemHeaderSelectedPipeFill"] = focus;
    }

    // Fluent halves placeholder opacity even when a theme supplies a muted brush.
    // Adjust only the hint, leaving its visibility and the actual input text to Fluent.
    public TextBox PopupInput(string placeholder, double width)
    {
        var input = new TextBox { PlaceholderText = placeholder, PlaceholderForeground = Muted, Width = width };
        input.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find("PART_Placeholder") is TextBlock hint) hint.Opacity = 1;
        };
        return input;
    }

    // Keep the actual heading control alive for changing counts and path tips.
    public Control PopupHeading(TextBlock heading, string code)
    {
        if (!IsIndustrial) return heading;
        heading.Foreground = Brushes.White;
        heading.FontSize = 14;
        heading.FontWeight = FontWeight.SemiBold;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.VerticalAlignment = VerticalAlignment.Center;
        var tag = new Border { Background = Signal, Padding = new(6, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = code, Foreground = AccentInk, FontFamily = UiTypography.ColorValue,
                FontWeight = FontWeight.Bold, FontSize = 11 } };
        var hatch = new InspectorHatch(Brush.Parse("#999b9f")) { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(heading, 1);
        Grid.SetColumn(hatch, 2);
        return new Border { Background = Brush.Parse("#292a2d"), BorderBrush = Signal,
            BorderThickness = new(0, 0, 0, 2), Padding = new(9, 6),
            Child = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 9,
                Children = { tag, heading, hatch } } };
    }

    public void FrameDialog(Window window, string code)
    {
        if (!IsIndustrial || window.Content is not Control body) return;
        window.RequestedThemeVariant = Variant;
        InstallControlStyles(window);
        window.Background = Panel;
        var header = PopupHeading(new TextBlock { Text = window.Title }, code);
        window.Content = null;
        Grid.SetRow(body, 1);
        window.Content = new Grid { RowDefinitions = new("Auto,*"), Children = { header, body } };
    }
}
