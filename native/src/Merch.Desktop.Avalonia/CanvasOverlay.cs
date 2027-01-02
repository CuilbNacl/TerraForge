using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

internal enum StageSelection { None, FrontPortrait, BackPortrait, Logo }

internal enum TransformHandle
{
    None,
    Body,
    TopLeft, Top, TopRight,
    Left, Right,
    BottomLeft, Bottom, BottomRight,
    Rotate,
    GuideH,
    GuideV,
    RulerTop,
    RulerLeft
}

internal sealed class GuideLine(bool horizontal, double docPos)
{
    public bool Horizontal { get; } = horizontal;
    public double DocPos { get; set; } = docPos;
}

internal static class CanvasInput
{
    public static Vector Nudge(KeyEventArgs e)
    {
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != 0) return default;
        int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        return e.Key switch
        {
            Key.Left => new(-step, 0), Key.Right => new(step, 0),
            Key.Up => new(0, -step), Key.Down => new(0, step), _ => default
        };
    }

    public static string SnapLabel(CanvasSnapSettings settings, bool english) => settings.Enabled
        ? I18n.T(english, "吸附 ▾", "Snap ▾") : I18n.T(english, "吸附关 ▾", "Snap Off ▾");

    public static void ShowSnapOptions(Button owner, CanvasSnapSettings settings, bool english, Action refresh)
    {
        var panel = new StackPanel { Spacing = 3 };
        Add("启用吸附", "Enable Snapping", settings.Enabled, v => settings.Enabled = v);
        Add("画布中心", "Canvas Center", settings.Center, v => settings.Center = v);
        Add("画布边缘", "Canvas Edges", settings.Edges, v => settings.Edges = v);
        Add("可见基准线", "Visible Guides", settings.Guides, v => settings.Guides = v);
        panel.Children.Add(new TextBlock { FontSize = UiTypography.Body, Text = I18n.T(english,
            "拖动时按 Ctrl 暂停吸附\n方向键微移 1 px，按住 Shift 移动 10 px",
            "Hold Ctrl while dragging to bypass snapping\nArrows move 1 px, Shift + arrows move 10 px") });
        new Flyout { Content = panel }.ShowMenuAt(owner);

        void Add(string zh, string en, bool value, Action<bool> set)
        {
            var option = new CheckBox { Content = I18n.T(english, zh, en), IsChecked = value };
            option.IsCheckedChanged += (_, _) => { set(option.IsChecked == true); refresh(); };
            panel.Children.Add(option);
        }
    }
}

/// <summary>
/// Viewport-space overlay drawn over the stage hosting:
/// - Toggleable document-pixel rulers on top &amp; left of both cards
/// - Drag-out guide lines (drag back to ruler or double-click to remove) with magnetic snap
/// - Photoshop-style 8-handle free transform bounding box (4 corners + 4 edge midpoints + center crosshair + rotation knob)
/// All math runs in the FIXED outer viewport (_stageOuter) coordinate space so zero transform self-feedback jitter occurs.
/// </summary>
internal sealed class CanvasOverlay : Control
{
    internal EditorPalette Palette { get; private set; } = new(false);
    private readonly Dictionary<int, FormattedText> _rulerLabels = new();

    private FormattedText RulerLabel(int coordinate)
    {
        if (_rulerLabels.TryGetValue(coordinate, out var text)) return text;
        // Both axes share integer document labels. Zoom changes spacing, not the typeface or DIP size.
        if (_rulerLabels.Count >= 256) _rulerLabels.Clear();
        return _rulerLabels[coordinate] = new FormattedText(coordinate.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiTypography.Ruler, UiTypography.RulerSize, Palette.RulerText);
    }

    public void SetTheme(UiTheme theme)
    {
        _rulerLabels.Clear();
        Palette = theme.Editor;
        InvalidateVisual();
    }

    public bool ShowRegistration { get; set; }
    public bool ShowRulers { get; set; }
    public GuideOptions GuideOptions { get; set; } = new();
    public bool ShowTransformBox { get; set; }
    public bool TransformOnBackCard { get; set; }
    public bool SupportsRotation { get; set; }
    public Rect TransformCardRect => TransformOnBackCard ? BackCardRect : FrontCardRect;
    public int DocW { get; set; } = 1205;
    public int DocH { get; set; } = 2929;

    // Document-to-viewport mapping computed in fixed _stageOuter coordinates
    public PrintLines PrintLines { get; set; }
    public CanvasPrintGuides? PrintGuides { get; set; }
    private Rect FirstCard => FrontCardRect.Width > 0 ? FrontCardRect : BackCardRect;
    public Rect FrontCardRect { get; set; }
    public Rect BackCardRect { get; set; }
    public bool HasBackCard { get; set; }

    // Portrait rectangle in document coordinates (pre-rotation center = rect center)
    public double PortraitDocX { get; set; }
    public double PortraitDocY { get; set; }
    public double PortraitDocW { get; set; }
    public double PortraitDocH { get; set; }
    public double PortraitRotationDeg { get; set; }

    public List<GuideLine> Guides { get; } = [];
    public double? ActiveSnapH { get; set; }
    public double? ActiveSnapV { get; set; }

    public const double RulerThickness = 18;
    private const double HandleHalf = 4.5;
    private const double HitRadius = 9.0;
    private const double RotateOffset = 20.0;

    public CanvasOverlay()
    {
        ClipToBounds = true; // The viewport, not the gap between cards, bounds the handles.
        IsHitTestVisible = false; // MainWindow handles hit-testing in unified _stageOuter coordinates!
    }

    public Point DocToView(double dx, double dy, bool onBack = false)
    {
        var r = onBack && HasBackCard ? BackCardRect : FirstCard;
        if (DocW <= 0 || DocH <= 0 || r.Width <= 0 || r.Height <= 0) return default;
        return new Point(r.X + dx / DocW * r.Width, r.Y + dy / DocH * r.Height);
    }

    public Point ViewToDoc(Point vp, bool onBack = false)
    {
        var r = onBack && HasBackCard ? BackCardRect : FirstCard;
        if (r.Width <= 0 || r.Height <= 0) return default;
        return new Point((vp.X - r.X) / r.Width * DocW, (vp.Y - r.Y) / r.Height * DocH);
    }

    public (Point[] Corners, Point[] Midpoints, Point Center, Point RotateKnob, double ScaleX, double ScaleY) GetBoxPoints()
    {
        double sx = TransformCardRect.Width / Math.Max(1, DocW);
        double sy = TransformCardRect.Height / Math.Max(1, DocH);
        double cx = TransformCardRect.X + (PortraitDocX + PortraitDocW * 0.5) * sx;
        double cy = TransformCardRect.Y + (PortraitDocY + PortraitDocH * 0.5) * sy;
        double hw = PortraitDocW * sx * 0.5;
        double hh = PortraitDocH * sy * 0.5;
        double rad = PortraitRotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);

        Point Rot(double lx, double ly) => new(cx + lx * cos - ly * sin, cy + lx * sin + ly * cos);
        var corners = new[] { Rot(-hw, -hh), Rot(hw, -hh), Rot(hw, hh), Rot(-hw, hh) };
        var mids = new[] { Rot(0, -hh), Rot(hw, 0), Rot(0, hh), Rot(-hw, 0) };
        var rotKnob = Rot(0, -hh - RotateOffset);
        return (corners, mids, new Point(cx, cy), rotKnob, sx, sy);
    }

    public bool IgnoreGuideHits { get; set; }
    public (TransformHandle Handle, GuideLine? Guide) HitTest(Point vp)
    {
        var viewport = new Rect(Bounds.Size);
        if (!viewport.Contains(vp)) return (TransformHandle.None, null);

        bool body = false;
        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0 && TransformCardRect.Width > 0)
        {
            var (corners, mids, center, rotKnob, _, _) = GetBoxPoints();
            double distance = HitRadius;
            TransformHandle closest = TransformHandle.None;
            Check(corners[0], TransformHandle.TopLeft);
            Check(corners[1], TransformHandle.TopRight);
            Check(corners[2], TransformHandle.BottomRight);
            Check(corners[3], TransformHandle.BottomLeft);
            Check(mids[0], TransformHandle.Top);
            Check(mids[1], TransformHandle.Right);
            Check(mids[2], TransformHandle.Bottom);
            Check(mids[3], TransformHandle.Left);
            if (SupportsRotation) Check(rotKnob, TransformHandle.Rotate);
            if (closest != TransformHandle.None) return (closest, null);

            // Restrict body hits to the active card so off-card portrait overflow never blocks sibling selection.
            if (TransformCardRect.Contains(vp))
            {
                var relative = Matrix.CreateRotation(-PortraitRotationDeg * Math.PI / 180)
                    .Transform(new Point(vp.X - center.X, vp.Y - center.Y));
                body = Math.Abs(relative.X) <= Dist(corners[0], corners[1]) / 2 &&
                    Math.Abs(relative.Y) <= Dist(corners[1], corners[2]) / 2;
            }

            void Check(Point handle, TransformHandle kind)
            {
                if (!viewport.Contains(handle)) return;
                double candidate = Dist(vp, handle);
                if (candidate > distance) return;
                distance = candidate;
                closest = kind;
            }
        }

        if (ShowRulers && !GuideOptions.Locked && !IgnoreGuideHits)
        {
            bool back = IsOnBack(vp);
            var card = back ? BackCardRect : FirstCard;
            var ruler = HitRuler(card);
            if (ruler != TransformHandle.None) return (ruler, null);
            if (!GuideOptions.Hidden) foreach (var guide in Guides)
            {
                if (guide.Horizontal)
                {
                    double y = DocToView(0, guide.DocPos, back).Y;
                    if (Math.Abs(vp.Y - y) <= 5 && vp.X >= FirstCard.X - RulerThickness &&
                        vp.X <= (HasBackCard ? BackCardRect.Right : FrontCardRect.Right) + 20)
                        return (TransformHandle.GuideH, guide);
                }
                else
                {
                    double x = DocToView(guide.DocPos, 0, back).X;
                    if (Math.Abs(vp.X - x) <= 5 && vp.Y >= card.Y - RulerThickness && vp.Y <= card.Bottom + 20)
                        return (TransformHandle.GuideV, guide);
                }
            }
        }

        return (body ? TransformHandle.Body : TransformHandle.None, null);

        TransformHandle HitRuler(Rect card)
        {
            var top = new Rect(card.X, card.Y - RulerThickness, card.Width, RulerThickness);
            var left = new Rect(card.X - RulerThickness, card.Y, RulerThickness, card.Height);
            if (top.Contains(vp) && vp.Y < card.Y) return TransformHandle.RulerTop;
            if (left.Contains(vp) && vp.X < card.X) return TransformHandle.RulerLeft;
            return TransformHandle.None;
        }
    }

    public bool IsOnBack(Point point) => HasBackCard && (FrontCardRect.Width <= 0 ||
        new Rect(BackCardRect.X - RulerThickness, BackCardRect.Y - RulerThickness,
            BackCardRect.Width + RulerThickness, BackCardRect.Height + RulerThickness).Contains(point));

    public Cursor GetCursorFor(TransformHandle h) => h switch
    {
        TransformHandle.TopLeft or TransformHandle.BottomRight => new Cursor(StandardCursorType.TopLeftCorner),
        TransformHandle.TopRight or TransformHandle.BottomLeft => new Cursor(StandardCursorType.TopRightCorner),
        TransformHandle.Left or TransformHandle.Right => new Cursor(StandardCursorType.SizeWestEast),
        TransformHandle.Top or TransformHandle.Bottom => new Cursor(StandardCursorType.SizeNorthSouth),
        TransformHandle.Rotate => new Cursor(StandardCursorType.Hand),
        TransformHandle.Body => new Cursor(StandardCursorType.SizeAll),
        TransformHandle.GuideH or TransformHandle.RulerTop => new Cursor(StandardCursorType.SizeNorthSouth),
        TransformHandle.GuideV or TransformHandle.RulerLeft => new Cursor(StandardCursorType.SizeWestEast),
        _ => Cursor.Default
    };

    public override void Render(DrawingContext ctx)
    {
        if (FirstCard.Width <= 1 || FirstCard.Height <= 1) return;
        if (ShowRegistration && !ShowRulers)
        {
            Palette.DrawRegistration(ctx, FrontCardRect);
            if (HasBackCard) Palette.DrawRegistration(ctx, BackCardRect);
        }
        PrintGuides?.Draw(ctx, FrontCardRect, false, PrintLines, Palette);
        if (HasBackCard) PrintGuides?.Draw(ctx, BackCardRect, true, PrintLines, Palette);

        if (ShowRulers)
        {
            if (FrontCardRect.Width > 1) DrawRulersForCard(ctx, FrontCardRect);
            if (HasBackCard && BackCardRect.Width > 1)
                DrawRulersForCard(ctx, BackCardRect);

            double xMin = FirstCard.X - RulerThickness;
            double xMax = (HasBackCard ? BackCardRect.Right : FrontCardRect.Right) + 12;
            double yMin = FirstCard.Y - RulerThickness;
            double yMax = FirstCard.Bottom + 12;

            if (!GuideOptions.Hidden) foreach (var g in Guides)
            {
                bool active = g.DocPos == (g.Horizontal ? ActiveSnapH : ActiveSnapV);
                var pen = active ? Palette.Snap : Palette.Guide;
                if (g.Horizontal)
                {
                    double y = DocToView(0, g.DocPos).Y;
                    Palette.DrawLine(ctx, pen, new Point(xMin, y), new Point(xMax, y));
                }
                else
                {
                    double x = DocToView(g.DocPos, 0).X;
                    Palette.DrawLine(ctx, pen, new Point(x, yMin), new Point(x, yMax));
                    if (HasBackCard && FrontCardRect.Width > 0)
                    {
                        double xb = DocToView(g.DocPos, 0, onBack: true).X;
                        Palette.DrawLine(ctx, pen, new Point(xb, yMin), new Point(xb, yMax));
                    }
                }
            }

        }

        var card = TransformCardRect;
        if (ActiveSnapH is { } sy)
        {
            double y = card.Y + sy * card.Height / Math.Max(1, DocH);
            Palette.DrawLine(ctx, Palette.Snap, new Point(card.X, y), new Point(card.Right, y));
            ctx.DrawEllipse(Palette.SnapHighlight, Palette.HandleEdge, new Point(card.X, y), 3, 3);
            ctx.DrawEllipse(Palette.SnapHighlight, Palette.HandleEdge, new Point(card.Right, y), 3, 3);
        }
        if (ActiveSnapV is { } sx)
        {
            double x = card.X + sx * card.Width / Math.Max(1, DocW);
            Palette.DrawLine(ctx, Palette.Snap, new Point(x, card.Y), new Point(x, card.Bottom));
            ctx.DrawEllipse(Palette.SnapHighlight, Palette.HandleEdge, new Point(x, card.Y), 3, 3);
            ctx.DrawEllipse(Palette.SnapHighlight, Palette.HandleEdge, new Point(x, card.Bottom), 3, 3);
        }

        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0)
        {
            var (corners, mids, center, rotKnob, _, _) = GetBoxPoints();
            var box = new StreamGeometry();
            using (var gc = box.Open())
            {
                gc.BeginFigure(corners[0], true);
                gc.LineTo(corners[1]);
                gc.LineTo(corners[2]);
                gc.LineTo(corners[3]);
                gc.EndFigure(true);
            }

            // The outline follows the artwork across both faces. Only the active
            // face gets the tint and accepts body drags.
            if (Palette.Keyline != null) ctx.DrawGeometry(null, Palette.Keyline, box);
            ctx.DrawGeometry(null, Palette.OuterSelection, box);
            using (ctx.PushClip(card))
                ctx.DrawGeometry(Palette.SelectionFill, Palette.Selection, box);

            // Rotation stem & knob
            if (SupportsRotation)
            {
                Palette.DrawLine(ctx, Palette.Selection, mids[0], rotKnob);
                ctx.DrawEllipse(Palette.HandleFill, Palette.HandleEdge ?? Palette.Selection, rotKnob, 5.0, 5.0);
            }

            Palette.DrawLine(ctx, Palette.Selection, new Point(center.X - 6, center.Y), new Point(center.X + 6, center.Y));
            Palette.DrawLine(ctx, Palette.Selection, new Point(center.X, center.Y - 6), new Point(center.X, center.Y + 6));

            foreach (var pt in corners)
                ctx.DrawRectangle(Palette.HandleFill, Palette.HandleEdge ?? Palette.Selection, new Rect(pt.X - HandleHalf, pt.Y - HandleHalf, HandleHalf * 2, HandleHalf * 2));
            foreach (var pt in mids)
                ctx.DrawRectangle(Palette.HandleFill, Palette.HandleEdge ?? Palette.Selection, new Rect(pt.X - HandleHalf, pt.Y - HandleHalf, HandleHalf * 2, HandleHalf * 2));
        }
    }

    private void DrawRulersForCard(DrawingContext ctx, Rect card)
    {
        var topRect = new Rect(card.X, card.Y - RulerThickness, card.Width, RulerThickness);
        var leftRect = new Rect(card.X - RulerThickness, card.Y, RulerThickness, card.Height);
        var corner = new Rect(card.X - RulerThickness, card.Y - RulerThickness, RulerThickness, RulerThickness);
        var pen = new Pen(Palette.RulerBorder, 1);
        ctx.DrawRectangle(Palette.RulerBackground, pen, corner);
        ctx.DrawRectangle(Palette.RulerBackground, pen, topRect);
        ctx.DrawRectangle(Palette.RulerBackground, pen, leftRect);

        // Adaptive tick step so labels never collide
        double pxPerDocX = card.Width / Math.Max(1, DocW);
        int step = pxPerDocX < 0.14 ? 1000 : pxPerDocX < 0.28 ? 500 : 250;
        if (Palette.Industrial)
        {
            ctx.DrawRectangle(Palette.HandleFill, Palette.HandleEdge, corner.Deflate(5));
            DrawSubdivisions(ctx, pen, topRect, step * pxPerDocX, true);
        }
        for (int dx = 0; dx <= DocW; dx += step)
        {
            double x = card.X + dx * pxPerDocX;
            ctx.DrawLine(pen, new Point(x, topRect.Bottom - 6), new Point(x, topRect.Bottom));
            var ft = RulerLabel(dx);
            if (x + ft.Width < topRect.Right + 6)
                ctx.DrawText(ft, new Point(x + 2, topRect.Y + 2));
        }

        double pxPerDocY = card.Height / Math.Max(1, DocH);
        int stepY = pxPerDocY < 0.14 ? 1000 : pxPerDocY < 0.28 ? 500 : 250;
        if (Palette.Industrial) DrawSubdivisions(ctx, pen, leftRect, stepY * pxPerDocY, false);
        for (int dy = 0; dy <= DocH; dy += stepY)
        {
            double y = card.Y + dy * pxPerDocY;
            ctx.DrawLine(pen, new Point(leftRect.Right - 6, y), new Point(leftRect.Right, y));
            var ft = RulerLabel(dy);
            if (y + ft.Width < leftRect.Bottom + 6)
            {
                using (ctx.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(leftRect.X + 2, y + ft.Width + 2)))
                    ctx.DrawText(ft, new Point(0, 0));
            }
        }
    }

    private static void DrawSubdivisions(DrawingContext ctx, Pen pen, Rect strip, double major, bool horizontal)
    {
        if (major < 25) return;
        double length = horizontal ? strip.Width : strip.Height;
        for (int i = 1; i * major / 5 < length; i++)
        {
            if (i % 5 == 0) continue;
            double d = i * major / 5;
            if (horizontal) ctx.DrawLine(pen, new(strip.X + d, strip.Bottom - 3), new(strip.X + d, strip.Bottom));
            else ctx.DrawLine(pen, new(strip.Right - 3, strip.Y + d), new(strip.Right, strip.Y + d));
        }
    }

    private static double Dist(Point a, Point b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
