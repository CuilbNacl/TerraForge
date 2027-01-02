using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Merch.Desktop.Avalonia;

internal sealed partial class MainWindow
{
    // Use the installed 3D linework, cached per window and only loaded for industrial themes.
    private Lazy<Geometry?>? _terrain;
    private UiTheme WindowTheme(bool light, bool industrial) => new(light, industrial)
    {
        Terrain = industrial ? (_terrain ??= new(() => InspectorTerrain.Load(_assets))).Value : null
    };
}

internal sealed partial class UiTheme
{
    public Geometry? Terrain { get; init; }

    public Control InspectorHeading(string index, Control title, string caption, int region)
    {
        var badge = new Border { Background = Signal, MinWidth = 27, Height = 26, Padding = new(4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = index, FontFamily = UiTypography.ColorValue, FontSize = 13,
                FontWeight = FontWeight.Bold, Foreground = AccentInk, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center } };
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title,
            new TextBlock { Text = caption, FontSize = 10, LetterSpacing = 1.1, Foreground = Muted,
                FontFamily = UiTypography.ColorValue, FontWeight = FontWeight.Bold } } };
        var hatch = new InspectorHatch(Muted) { VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 7,
            Margin = new(8, 6), Children = { badge, lines, hatch } };
        Grid.SetColumn(lines, 1);
        Grid.SetColumn(hatch, 2);
        return new Grid { Background = TabsBg, IsHitTestVisible = false,
            Children = { new InspectorTerrain(this, region), row } };
    }
}

// Region zero is the bottom of a panel. Positive regions are different header crops.
internal sealed class InspectorTerrain : Control
{
    private readonly UiTheme _theme;
    private readonly int _region;
    private readonly LinearGradientBrush _fade;
    private readonly Pen _ink;
    private readonly Pen _ticks;

    public InspectorTerrain(UiTheme theme, int region)
    {
        _theme = theme;
        _region = region;
        IsHitTestVisible = false;
        ClipToBounds = true;
        _fade = new LinearGradientBrush
        {
            StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(1, 0, RelativeUnit.Relative),
            GradientStops = [new(Colors.Transparent, region == 0 ? .02 : .28), new(Colors.Black, .96)]
        };
        _ink = new Pen(Brush.Parse(theme.IsLight ? "#15000000" : "#1affffff"), 1.8);
        _ticks = new Pen(Brush.Parse(theme.IsLight ? "#60000000" : "#60ffffff"));
    }

    public static Geometry? Load(string root)
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(root, "templates", "topo-bg.svg"));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 1_000_000 });
            var paths = XDocument.Load(reader).Descendants(XName.Get("path", "http://www.w3.org/2000/svg"));
            var data = string.Join(" ", paths.Select(p => (string?)p.Attribute("d")));
            return data.Length > 0 ? Geometry.Parse(data) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or FormatException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    private MainWindow? _window;
    private RenderTargetBitmap? _header;
    private Size _headerSize;
    private double _headerScale;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_region > 0 && TopLevel.GetTopLevel(this) is MainWindow window)
        {
            _window = window;
            window.ScalingChanged += OnScalingChanged;
        }
    }

    private void OnScalingChanged(object? sender, EventArgs args) => InvalidateVisual();

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.ScalingChanged -= OnScalingChanged;
        _window = null;
        _header?.Dispose();
        _header = null;
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        // Updating X/Y invalidates the inspector. Rasterize only the static contour band,
        // leaving labels, controls and the canvas itself at their native resolution.
        if (_window is { } window && _theme.Terrain is not null)
        {
            double scale = window.RenderScaling;
            var pixels = PixelSize.FromSize(Bounds.Size, scale);
            if (pixels.Width is > 0 and <= 4096 && pixels.Height is > 0 and <= 512)
            {
                if (_header is null || _headerSize != Bounds.Size || _headerScale != scale)
                {
                    var next = new RenderTargetBitmap(pixels);
                    try
                    {
                        using var dc = next.CreateDrawingContext();
                        using (dc.PushTransform(Matrix.CreateScale(scale, scale))) DrawTerrain(dc);
                    }
                    catch { next.Dispose(); throw; }
                    _header?.Dispose();
                    _header = next;
                    _headerSize = Bounds.Size;
                    _headerScale = scale;
                }
                context.DrawImage(_header, new Rect(0, 0, pixels.Width / scale, pixels.Height / scale));
                return;
            }
        }
        DrawTerrain(context);
    }

    private void DrawTerrain(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (_theme.Terrain is { } map)
        {
            using (context.PushOpacityMask(_fade, new Rect(Bounds.Size)))
            {
                if (_region == 0)
                {
                    double depth = Math.Min(h, 340);
                    var fadeUp = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative),
                        EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = [new(Colors.Transparent, 0), new(Colors.Black, .72)] };
                    var rect = new Rect(0, h - depth, w, depth);
                    using (context.PushClip(rect))
                    using (context.PushOpacityMask(fadeUp, rect)) Draw(435, 10, h - depth);
                }
                else Draw(250 + 130 * _region, 185 + 71 * _region, 0);
            }
            void Draw(double x, double y, double top)
            {
                const double scale = .56;
                using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(-x * scale, top - y * scale)))
                    context.DrawGeometry(null, _ink, map);
            }
        }
        if (_region != 0) return;
        for (int step = 0; step < 18 && step * 7 + 28 < h; step++)
        {
            double y = h - 23.5 - step * 7;
            context.DrawLine(_ticks, new(w - (step % 5 == 0 ? 8 : 4), y), new(w, y));
        }
        var cross = new Point(w - 14.5, h - 12.5);
        context.DrawLine(_ticks, cross - new Vector(4, 0), cross + new Vector(4, 0));
        context.DrawLine(_ticks, cross - new Vector(0, 4), cross + new Vector(0, 4));
    }
}

internal sealed class InspectorHatch : Control
{
    private readonly Pen _pen;
    public InspectorHatch(IBrush ink)
    {
        _pen = new Pen(ink, 2);
        IsHitTestVisible = false;
        Width = 22;
        Height = 10;
    }

    public override void Render(DrawingContext context)
    {
        for (int i = 1; i <= 16; i += 5) context.DrawLine(_pen, new(i, 10), new(i + 5, 0));
    }
}
