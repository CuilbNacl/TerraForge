using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Merch.Core;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

// A single projection of the rendered faces drives both the viewport indicator and pointer navigation.
internal sealed class CanvasNavigator : Control
{
    private Rect _world;
    private double _scale;
    private Point _origin;
    private IPointer? _drag;
    public required CanvasOverlay Overlay { get; init; }
    public required Func<bool, IImage?> Source { get; init; }
    public required Action<Vector> Pan { get; init; }
    public bool Dragging => _drag != null;
    public CanvasNavigator()
    {
        Width = 148;
        Height = 106;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _drag != null) return;
            _drag = e.Pointer;
            e.Pointer.Capture(this);
            Navigate(e.GetPosition(this));
            e.Handled = true;
        };
        PointerMoved += (_, e) => { if (_drag == e.Pointer) Navigate(e.GetPosition(this)); };
        PointerReleased += (_, e) => { if (_drag == e.Pointer) e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => _drag = null;
    }

    private void Navigate(Point p)
    {
        if (!Project()) return;
        var target = _world.TopLeft + new Vector(
            Math.Clamp((p.X - _origin.X) / _scale, 0, _world.Width),
            Math.Clamp((p.Y - _origin.Y) / _scale, 0, _world.Height));
        Pan(new Rect(Overlay.Bounds.Size).Center - target);
    }

    private bool Project()
    {
        _world = Overlay.FrontCardRect;
        if (Overlay.HasBackCard)
            _world = _world.Width > 0 ? _world.Union(Overlay.BackCardRect) : Overlay.BackCardRect;
        if (_world.Width <= 1 || _world.Height <= 1) return false;
        _scale = Math.Min((Bounds.Width - 12) / _world.Width, (Bounds.Height - 12) / _world.Height);
        _origin = new((Bounds.Width - _world.Width * _scale) / 2, (Bounds.Height - _world.Height * _scale) / 2);
        return _scale > 0;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (!Project()) return;
        Rect Map(Rect r) => new(_origin + (r.TopLeft - _world.TopLeft) * _scale, r.Size * _scale);
        void Paint(Rect r, bool back)
        {
            if (r.Width <= 0 || Source(back) is not { } source) return;
            context.DrawRectangle(Brushes.DimGray, null, Map(r));
            context.DrawImage(source, Map(r));
        }
        Paint(Overlay.FrontCardRect, false);
        if (Overlay.HasBackCard) Paint(Overlay.BackCardRect, true);
        var visible = _world.Intersect(new Rect(Overlay.Bounds.Size));
        if (visible.Width <= 0 || visible.Height <= 0) return;
        if (Overlay.Palette.Keyline is { } edge) context.DrawRectangle(null, edge, Map(visible));
        context.DrawRectangle(Overlay.Palette.NavigatorFill, Overlay.Palette.NavigatorBorder, Map(visible));
    }
}

[Flags]
internal enum PrintLines { None = 0, Cut = 1, Bleed = 2, Safe = 4 }

// Use the same Illustrator points, hole loops and mirrored back UVs as the 3D preview.
// The offset distances are visual references only; no geometry is included in the rendered document.
internal sealed class CanvasPrintGuides
{
    public const float MarginMm = 2;
    private readonly TemplateContours.CutContour _die;
    private readonly Geometry _cut;
    private readonly Geometry? _bleed, _safe;

    public static bool Known(TemplateDefinition? template) => template != null &&
        (string.IsNullOrWhiteSpace(template.ContourId) ? template.Id : template.ContourId).ToLowerInvariant()
            is "ram" or "card" or "pass" or "pass1" or "pass2" or "endfield" or "elite" or "as25"
            or "skinpass" or "badge" or "nameplate" or "floppy" or "hangtag";

    public CanvasPrintGuides(TemplateDefinition template, bool hole)
    {
        _die = TemplateContours.ForTemplate(template, hole, (float)template.ThicknessMm);
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        void Loop((float X, float Y)[] points) =>
            path.AddPoly(points.Select(p => new SKPoint(p.X, _die.ArtboardH - p.Y)).ToArray(), true);
        Loop(_die.Outer);
        foreach (var loop in _die.Holes) Loop(loop);
        _cut = Geometry.Parse(path.ToSvgPathData());
        using var stroke = new SKPaint { Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round,
            StrokeWidth = 2 * MarginMm * 72 / 25.4f };
        using var band = stroke.GetFillPath(path);
        Geometry? Offset(SKPathOp op)
        {
            using var shape = path.Op(band, op);
            return shape is { IsEmpty: false } ? Geometry.Parse(shape.ToSvgPathData()) : null;
        }
        _bleed = Offset(SKPathOp.Union);
        _safe = Offset(SKPathOp.Difference);
    }

    public void Draw(DrawingContext context, Rect r, bool back, PrintLines lines, EditorPalette palette)
    {
        if (r.Width <= 1 || r.Height <= 1) return;
        double sx = r.Width / _die.ArtboardW, sy = r.Height / _die.ArtboardH;
        using var transform = context.PushTransform(new Matrix(back ? -sx : sx, 0, 0, sy, back ? r.Right : r.X, r.Y));
        void Line(PrintLines flag, Geometry? geometry, IBrush color)
        {
            if (geometry == null || !lines.HasFlag(flag)) return;
            double w = 1.35 / Math.Sqrt(sx * sy);
            var dash = flag == PrintLines.Cut ? null : new DashStyle([4, 3], 0);
            context.DrawGeometry(null, new Pen(palette.PrintOutline, w * 2, dash), geometry);
            context.DrawGeometry(null, new Pen(color, w, dash), geometry);
        }
        Line(PrintLines.Bleed, _bleed, palette.Bleed);
        Line(PrintLines.Safe, _safe, palette.Safe);
        Line(PrintLines.Cut, _cut, palette.Cut);
    }
}
