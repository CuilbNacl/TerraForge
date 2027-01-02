using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Shape = Avalonia.Controls.Shapes.Shape;
using IconPath = Avalonia.Controls.Shapes.Path;

namespace Merch.Desktop.Avalonia;

internal enum WorkbenchIcon { Faces, Sheet, Cube, Layers, Pen, Export, Search, CenterX, CenterY, Fit, Fill, Move, Anchor, Hand, Expand }

internal sealed partial class UiTheme
{
    // Original 16 DIP line drawings. The glyph inherits the label's actual state ink,
    // including hover/disabled states of the existing Fluent button presenter.
    public void CommandLabel(Button button, string label, WorkbenchIcon icon)
    {
        if (!IsIndustrial)
        {
            button.Content = label;
            button.ClearValue(AutomationProperties.NameProperty);
            return;
        }
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            IsHitTestVisible = false, Children = { ToolGlyph(icon, text), text } };
        AutomationProperties.SetName(button, label);
    }

    public void StyleReadout(TextBlock label)
    {
        if (IsIndustrial) label.FontFamily = UiTypography.ColorValue;
        else label.ClearValue(TextBlock.FontFamilyProperty);
    }

    public static IconPath ToolGlyph(WorkbenchIcon icon, TextBlock text)
    {
        string path = icon switch
        {
            WorkbenchIcon.Faces => "M1,2 H7 V14 H1 Z M10,2 H15 V14 H10 Z M3,5 H5 M12,11 H13",
            WorkbenchIcon.Sheet => "M1,1 H15 V15 H1 Z M9,1 V15 M9,8 H15 M3,4 H7",
            WorkbenchIcon.Cube => "M8,1 L15,5 V12 L8,15 L1,12 V5 Z M1,5 L8,8.5 L15,5 M8,8.5 V15",
            WorkbenchIcon.Layers => "M8,1 L15,5 L8,9 L1,5 Z M1,8 L8,12 L15,8 M1,11 L8,15 L15,11",
            WorkbenchIcon.Pen => "M1,15 L4,5 L10,3 L13,6 L11,12 Z M9,2 L14,7 M1,15 L7,9 M6,8 L8,6 L10,8 L8,10 Z",
            WorkbenchIcon.Export => "M8,1 V10 M4,6 L8,10 L12,6 M1,10 V14 H15 V10",
            WorkbenchIcon.Search => "M12,6.5 A5.5,5.5 0 1 1 1,6.5 A5.5,5.5 0 1 1 12,6.5 M10.5,10.5 L15,15",
            WorkbenchIcon.CenterX => "M8,0 V16 M3,3 H13 V6 H3 Z M5,10 H11 V13 H5 Z",
            WorkbenchIcon.CenterY => "M0,8 H16 M3,3 H6 V13 H3 Z M10,5 H13 V11 H10 Z",
            WorkbenchIcon.Fit => "M1,5 V1 H5 M11,1 H15 V5 M1,11 V15 H5 M15,11 V15 H11 M4,5 H12 V11 H4 Z",
            WorkbenchIcon.Fill => "M2,6 V2 H6 M10,2 H14 V6 M2,10 V14 H6 M14,10 V14 H10 M2,2 L7,7 M14,2 L9,7 M2,14 L7,9 M14,14 L9,9",
            WorkbenchIcon.Move => "M8,1 V15 M1,8 H15 M5,4 L8,1 L11,4 M5,12 L8,15 L11,12 M4,5 L1,8 L4,11 M12,5 L15,8 L12,11",
            WorkbenchIcon.Anchor => "M1,13 C3,7 5,8 8,8 S13,9 15,3 M6,6 H10 V10 H6 Z M1,8 H5 M11,8 H15",
            WorkbenchIcon.Hand => "M5,14 L1,8 Q1,6 3,7 L5,9 V3 Q6,1 7,3 V7 M7,3 V2 Q8,0 9,2 V7 M9,3 Q10,1 11,3 V7 M11,5 Q13,3 13,5 V10 L11,14 Z",
            WorkbenchIcon.Expand => "M1,6 V1 H6 M10,1 H15 V6 M1,10 V15 H6 M15,10 V15 H10",
            _ => throw new ArgumentOutOfRangeException(nameof(icon))
        };
        var glyph = new IconPath { Data = Geometry.Parse(path), Width = 16, Height = 16, StrokeThickness = 1.4,
            VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(Shape.StrokeProperty, text.GetObservable(TextBlock.ForegroundProperty));
        glyph.IsHitTestVisible = false;
        return glyph;
    }

    public CornerRadius FrameRadius(CornerRadius classic) => IsIndustrial ? new(2) : classic;

    public void StyleCommand(Button b) => StyleButton(b, Brush.Parse("#292a2d"), Brushes.White,
        Brush.Parse("#414246"), UiTypography.Compact, padding: new(7, 5));

    public IBrush? RegistrationLine()
    {
        if (!IsIndustrial) return null;
        var fill = ((ISolidColorBrush)Signal).Color;
        var rail = Color.Parse("#3b3c3e");
        var stops = new GradientStops { new(fill, 0), new(fill, .80) };
        for (int i = 0; i < 6; i++)
        {
            double start = .80 + i * .033;
            stops.Add(new(rail, start));
            stops.Add(new(rail, start + .016));
            stops.Add(new(fill, start + .016));
            stops.Add(new(fill, start + .033));
        }
        stops.Add(new(rail, 1));
        return new LinearGradientBrush { GradientStops = stops, StartPoint = new(0, 0, RelativeUnit.Absolute),
            EndPoint = new(220, 0, RelativeUnit.Absolute) };
    }
}
