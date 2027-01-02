using Avalonia;
using Avalonia.Media;

namespace Merch.Desktop.Avalonia;

// Screen-only editor resources. Operation order follows PortraitMaskOperation, shared
// by the canvas, the path list and the studio toolbar. Never feed these into export.
internal sealed class EditorPalette
{
    public IBrush RulerBackground { get; }
    public IBrush RulerBorder { get; }
    public IBrush RulerText { get; }
    public IBrush SelectionFill { get; } = Brush.Parse("#220eb1f4");
    public Pen Selection { get; }
    public Pen OuterSelection { get; }
    public Pen Guide { get; }
    public Pen Snap { get; }
    public IBrush SnapHighlight { get; } = Brush.Parse("#fbbf24");
    public IBrush NavigatorFill { get; } = Brush.Parse("#2229CFFF");
    public Pen NavigatorBorder { get; } = new(Brushes.DeepSkyBlue, 1.6);
    public IBrush PrintOutline { get; } = Brush.Parse("#88000000");
    public IBrush Bleed { get; } = Brush.Parse("#FFB23E");
    public IBrush Safe { get; } = Brush.Parse("#52EEAA");
    public IBrush Cut { get; } = Brush.Parse("#FF5487");
    public IBrush TransformBackground { get; } = Brush.Parse("#ED101821");
    public IBrush SamplingBackground { get; } = Brush.Parse("#EB141A25");
    public IBrush StudioGuide { get; } = Brush.Parse("#22d3ee");
    public IBrush StudioNavigatorFill { get; } = Brush.Parse("#3022d3ee");
    public IBrush AnchorHandle { get; } = Brush.Parse("#94a3b8");
    public IReadOnlyList<IBrush> Operations { get; } =
        [Brush.Parse("#22c55e"), Brush.Parse("#ef4444"), Brush.Parse("#38bdf8"), Brush.Parse("#f59e0b")];
    public IBrush CropShade { get; } = Brush.Parse("#99101520");
    public IBrush CropShadow { get; } = Brush.Parse("#60000000");
    public IBrush CropLine { get; } = Brush.Parse("#BBFFFFFF");
    public IBrush CropLabel { get; } = Brush.Parse("#cf101318");
    public IBrush ViewportHintBackground { get; } = new SolidColorBrush(Color.FromArgb(190, 15, 19, 26));
    public IBrush ViewportHintText { get; } = Brush.Parse("#e2e8f0");
    public IBrush PresetBorder { get; } = Brush.Parse("#898f9c");

    public bool Industrial { get; }
    public IBrush? InstrumentGrid { get; }
    public IBrush HandleFill { get; } = Brushes.White;
    public Pen? HandleEdge { get; }
    public Pen? Keyline { get; }
    public Pen? Registration { get; }

    // Fixed in viewport coordinates. One repeating tile, independent of document
    // scale and the transparency checker. Never paint it over a user backdrop.
    private static DrawingBrush InstrumentTile(bool light)
    {
        var dot = Brush.Parse(light ? "#35000000" : "#39ffffff");
        var ink = Brush.Parse(light ? "#46000000" : "#50ffffff");
        var tile = new DrawingGroup();
        void Mark(IBrush brush, double x, double y, double w, double h) =>
            tile.Children.Add(new GeometryDrawing { Brush = brush, Geometry = new RectangleGeometry(new Rect(x, y, w, h)) });
        Mark(Brushes.Transparent, 0, 0, 96, 96);
        for (int y = 12; y < 96; y += 24)
            for (int x = 12; x < 96; x += 24)
            {
                if (x == 12 && y == 12)
                {
                    Mark(ink, x - 3, y, 7, 1);
                    Mark(ink, x, y - 3, 1, 7);
                }
                else Mark(dot, x, y, 1, 1);
            }
        var rect = new RelativeRect(0, 0, 96, 96, RelativeUnit.Absolute);
        return new DrawingBrush { Drawing = tile, TileMode = TileMode.Tile, Stretch = Stretch.None,
            SourceRect = rect, DestinationRect = rect };
    }

    public void DrawLine(DrawingContext ctx, Pen pen, Point from, Point to)
    {
        if (Keyline != null) ctx.DrawLine(Keyline, from, to);
        ctx.DrawLine(pen, from, to);
    }

    public void DrawRegistration(DrawingContext ctx, Rect face)
    {
        if (Registration == null || face.Width < 44 || face.Height < 44) return;
        Corner(face.Left - 6, face.Top - 6, 1, 1);
        Corner(face.Right + 6, face.Top - 6, -1, 1);
        Corner(face.Left - 6, face.Bottom + 6, 1, -1);
        Corner(face.Right + 6, face.Bottom + 6, -1, -1);
        void Corner(double x, double y, int dx, int dy)
        {
            var p = new Point(Math.Floor(x) + .5, Math.Floor(y) + .5);
            ctx.DrawLine(Registration, p, new(p.X + dx * 11, p.Y));
            ctx.DrawLine(Registration, p, new(p.X, p.Y + dy * 11));
        }
    }

    public EditorPalette(bool light, bool industrial = false)
    {
        RulerBackground = Brush.Parse(light ? "#e6f5f7fb" : "#dd151820");
        RulerBorder = Brush.Parse(light ? "#b8c5d8" : "#364156");
        RulerText = Brush.Parse(light ? "#425066" : "#9ba6b7");
        Industrial = industrial;
        if (industrial)
        {
            InstrumentGrid = InstrumentTile(light);
            Registration = new Pen(Brush.Parse(light ? "#595a5b" : "#aeafb1"), 1.5);
            HandleFill = SnapHighlight = StudioGuide = Brush.Parse("#f2e200");
            HandleEdge = new Pen(Brush.Parse("#161616"), 1.4);
            Keyline = new Pen(Brush.Parse("#cf151515"), 2.8);
            SelectionFill = Brushes.Transparent;
            NavigatorFill = StudioNavigatorFill = Brush.Parse("#28f2e200");
            NavigatorBorder = new Pen(HandleFill, 1.6);
            RulerBackground = Brush.Parse(light ? "#ecf5f5f5" : "#ec1a1a1a");
            RulerBorder = Brush.Parse(light ? "#ababab" : "#535459");
            RulerText = Brush.Parse(light ? "#424242" : "#c0c1c4");
            TransformBackground = Brush.Parse("#ed141414");
            SamplingBackground = Brush.Parse("#ed141414");
            ViewportHintBackground = Brush.Parse("#db171717");
            ViewportHintText = Brush.Parse("#f1f1f1");
        }
        var selection = industrial ? HandleFill : Brush.Parse("#0eb1f4");
        Selection = new Pen(selection, 1.5);
        OuterSelection = new Pen(selection, 1.1, new DashStyle([4, 3], 0));
        Guide = new Pen(industrial ? Brushes.White : selection, 1.0, new DashStyle([4, 3], 0));
        Snap = new Pen(SnapHighlight, 1.2);
    }
}
