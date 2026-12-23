using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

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

/// <summary>
/// Unclipped viewport-space overlay drawn over the stage hosting:
/// - Toggleable document-pixel rulers on top &amp; left of both cards
/// - Drag-out cyan guide lines (drag back to ruler or double-click to remove) with magnetic snap
/// - Photoshop-style 8-handle free transform bounding box (4 corners + 4 edge midpoints + center crosshair + rotation knob)
/// All math runs in the FIXED outer viewport (_stageOuter) coordinate space so zero transform self-feedback jitter occurs.
/// </summary>
internal sealed class CanvasOverlay : Control
{
    private static readonly IBrush Cyan = Brush.Parse("#0eb1f4");
    private static readonly IBrush CyanFill = Brush.Parse("#220eb1f4");
    private static readonly IBrush SnapGold = Brush.Parse("#fbbf24");
    private static IBrush RulerBg = Brush.Parse("#dd151820");
    private static IBrush RulerBorder = Brush.Parse("#364156");
    private static IBrush RulerText = Brush.Parse("#9ba6b7");

    public void SetTheme(bool isLight)
    {
        if (isLight)
        {
            RulerBg = Brush.Parse("#e6f5f7fb");
            RulerBorder = Brush.Parse("#b8c5d8");
            RulerText = Brush.Parse("#425066");
        }
        else
        {
            RulerBg = Brush.Parse("#dd151820");
            RulerBorder = Brush.Parse("#364156");
            RulerText = Brush.Parse("#9ba6b7");
        }
        InvalidateVisual();
    }
    private static readonly Pen BoxPen = new(Cyan, 1.5);
    private static readonly Pen HandlePen = new(Cyan, 1.5);
    private static readonly Pen GuidePen = new(Cyan, 1.0, new DashStyle([4, 3], 0));
    private static readonly Pen SnapPen = new(SnapGold, 1.2);
    private static readonly Typeface RulerTypeface = new("Consolas, Microsoft YaHei, sans-serif");

    public bool ShowRulers { get; set; }
    public bool ShowTransformBox { get; set; }
    public int DocW { get; set; } = 1205;
    public int DocH { get; set; } = 2929;

    // Document-to-viewport mapping computed in fixed _stageOuter coordinates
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
    public GuideLine? ActiveSnapH { get; set; }
    public GuideLine? ActiveSnapV { get; set; }
    public bool SnapToCardCenterH { get; set; }
    public bool SnapToCardCenterV { get; set; }

    public const double RulerThickness = 18;
    private const double HandleHalf = 4.5;
    private const double HitRadius = 9.0;
    private const double RotateOffset = 26.0;

    public CanvasOverlay()
    {
        IsHitTestVisible = false; // MainWindow handles hit-testing in unified _stageOuter coordinates!
    }

    public Point DocToView(double dx, double dy, bool onBack = false)
    {
        var r = onBack && HasBackCard ? BackCardRect : FrontCardRect;
        if (DocW <= 0 || DocH <= 0 || r.Width <= 0 || r.Height <= 0) return default;
        return new Point(r.X + dx / DocW * r.Width, r.Y + dy / DocH * r.Height);
    }

    public Point ViewToDoc(Point vp, bool onBack = false)
    {
        var r = onBack && HasBackCard ? BackCardRect : FrontCardRect;
        if (r.Width <= 0 || r.Height <= 0) return default;
        return new Point((vp.X - r.X) / r.Width * DocW, (vp.Y - r.Y) / r.Height * DocH);
    }

    public (Point[] Corners, Point[] Midpoints, Point Center, Point RotateKnob, double ScaleX, double ScaleY) GetBoxPoints()
    {
        double sx = FrontCardRect.Width / Math.Max(1, DocW);
        double sy = FrontCardRect.Height / Math.Max(1, DocH);
        double cx = FrontCardRect.X + (PortraitDocX + PortraitDocW * 0.5) * sx;
        double cy = FrontCardRect.Y + (PortraitDocY + PortraitDocH * 0.5) * sy;
        double hw = Math.Max(8, PortraitDocW * sx * 0.5);
        double hh = Math.Max(8, PortraitDocH * sy * 0.5);
        double rad = PortraitRotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);

        Point Rot(double lx, double ly) => new(cx + lx * cos - ly * sin, cy + lx * sin + ly * cos);
        var corners = new[] { Rot(-hw, -hh), Rot(hw, -hh), Rot(hw, hh), Rot(-hw, hh) };
        var mids = new[] { Rot(0, -hh), Rot(hw, 0), Rot(0, hh), Rot(-hw, 0) };
        var rotKnob = Rot(0, -hh - RotateOffset);
        return (corners, mids, new Point(cx, cy), rotKnob, sx, sy);
    }

    public (TransformHandle Handle, GuideLine? Guide) HitTest(Point vp)
    {
        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0 && FrontCardRect.Width > 0)
        {
            var (corners, mids, center, rotKnob, _, _) = GetBoxPoints();
            if (Dist(vp, rotKnob) <= HitRadius + 2) return (TransformHandle.Rotate, null);
            if (Dist(vp, corners[0]) <= HitRadius) return (TransformHandle.TopLeft, null);
            if (Dist(vp, corners[1]) <= HitRadius) return (TransformHandle.TopRight, null);
            if (Dist(vp, corners[2]) <= HitRadius) return (TransformHandle.BottomRight, null);
            if (Dist(vp, corners[3]) <= HitRadius) return (TransformHandle.BottomLeft, null);
            if (Dist(vp, mids[0]) <= HitRadius) return (TransformHandle.Top, null);
            if (Dist(vp, mids[1]) <= HitRadius) return (TransformHandle.Right, null);
            if (Dist(vp, mids[2]) <= HitRadius) return (TransformHandle.Bottom, null);
            if (Dist(vp, mids[3]) <= HitRadius) return (TransformHandle.Left, null);

            // Check inside rotated box
            double rad = -PortraitRotationDeg * Math.PI / 180.0;
            double lx = (vp.X - center.X) * Math.Cos(rad) - (vp.Y - center.Y) * Math.Sin(rad);
            double ly = (vp.X - center.X) * Math.Sin(rad) + (vp.Y - center.Y) * Math.Cos(rad);
            double hw = Math.Abs(corners[1].X - center.X == 0 && corners[1].Y - center.Y == 0 ? 0 : Dist(corners[0], corners[1]) * 0.5);
            double hh = Math.Abs(Dist(corners[1], corners[2]) * 0.5);
            if (Math.Abs(lx) <= hw && Math.Abs(ly) <= hh)
                return (TransformHandle.Body, null);
        }

        if (ShowRulers && FrontCardRect.Width > 0)
        {
            // Existing guides hit-test first
            foreach (var g in Guides)
            {
                if (g.Horizontal)
                {
                    double gy = DocToView(0, g.DocPos).Y;
                    if (Math.Abs(vp.Y - gy) <= 5 && vp.X >= FrontCardRect.X - RulerThickness && vp.X <= (HasBackCard ? BackCardRect.Right : FrontCardRect.Right) + 20)
                        return (TransformHandle.GuideH, g);
                }
                else
                {
                    double gx = DocToView(g.DocPos, 0).X;
                    if (Math.Abs(vp.X - gx) <= 5 && vp.Y >= FrontCardRect.Y - RulerThickness && vp.Y <= FrontCardRect.Bottom + 20)
                        return (TransformHandle.GuideV, g);
                }
            }

            // Top / left ruler strip hit-test to drag out new guides
            var topRuler = new Rect(FrontCardRect.X, FrontCardRect.Y - RulerThickness, FrontCardRect.Width, RulerThickness);
            if (topRuler.Contains(vp)) return (TransformHandle.RulerTop, null);
            var leftRuler = new Rect(FrontCardRect.X - RulerThickness, FrontCardRect.Y, RulerThickness, FrontCardRect.Height);
            if (leftRuler.Contains(vp)) return (TransformHandle.RulerLeft, null);
            if (HasBackCard)
            {
                var topRulerB = new Rect(BackCardRect.X, BackCardRect.Y - RulerThickness, BackCardRect.Width, RulerThickness);
                if (topRulerB.Contains(vp)) return (TransformHandle.RulerTop, null);
                var leftRulerB = new Rect(BackCardRect.X - RulerThickness, BackCardRect.Y, RulerThickness, BackCardRect.Height);
                if (leftRulerB.Contains(vp)) return (TransformHandle.RulerLeft, null);
            }
        }

        return (TransformHandle.None, null);
    }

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
        if (FrontCardRect.Width <= 1 || FrontCardRect.Height <= 1) return;

        if (ShowRulers)
        {
            DrawRulersForCard(ctx, FrontCardRect);
            if (HasBackCard && BackCardRect.Width > 1)
                DrawRulersForCard(ctx, BackCardRect);

            double xMin = FrontCardRect.X - RulerThickness;
            double xMax = (HasBackCard ? BackCardRect.Right : FrontCardRect.Right) + 12;
            double yMin = FrontCardRect.Y - RulerThickness;
            double yMax = FrontCardRect.Bottom + 12;

            foreach (var g in Guides)
            {
                bool active = g == ActiveSnapH || g == ActiveSnapV;
                var pen = active ? SnapPen : GuidePen;
                if (g.Horizontal)
                {
                    double y = DocToView(0, g.DocPos).Y;
                    ctx.DrawLine(pen, new Point(xMin, y), new Point(xMax, y));
                }
                else
                {
                    double x = DocToView(g.DocPos, 0).X;
                    ctx.DrawLine(pen, new Point(x, yMin), new Point(x, yMax));
                    if (HasBackCard)
                    {
                        double xb = DocToView(g.DocPos, 0, onBack: true).X;
                        ctx.DrawLine(pen, new Point(xb, yMin), new Point(xb, yMax));
                    }
                }
            }

            if (SnapToCardCenterH)
            {
                double cy = FrontCardRect.Y + FrontCardRect.Height * 0.5;
                ctx.DrawLine(SnapPen, new Point(FrontCardRect.X, cy), new Point(FrontCardRect.Right, cy));
            }
            if (SnapToCardCenterV)
            {
                double cx = FrontCardRect.X + FrontCardRect.Width * 0.5;
                ctx.DrawLine(SnapPen, new Point(cx, FrontCardRect.Y), new Point(cx, FrontCardRect.Bottom));
            }
        }

        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0)
        {
            var (corners, mids, center, rotKnob, _, _) = GetBoxPoints();
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(corners[0], true);
                gc.LineTo(corners[1]);
                gc.LineTo(corners[2]);
                gc.LineTo(corners[3]);
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(CyanFill, BoxPen, geo);

            // Rotation stem & knob
            ctx.DrawLine(BoxPen, mids[0], rotKnob);
            ctx.DrawEllipse(Brushes.White, HandlePen, rotKnob, 5.0, 5.0);

            // Center crosshair (+)
            ctx.DrawLine(BoxPen, new Point(center.X - 6, center.Y), new Point(center.X + 6, center.Y));
            ctx.DrawLine(BoxPen, new Point(center.X, center.Y - 6), new Point(center.X, center.Y + 6));

            // 8 white square handles (4 corners + 4 midpoints)
            foreach (var pt in corners)
                ctx.DrawRectangle(Brushes.White, HandlePen, new Rect(pt.X - HandleHalf, pt.Y - HandleHalf, HandleHalf * 2, HandleHalf * 2));
            foreach (var pt in mids)
                ctx.DrawRectangle(Brushes.White, HandlePen, new Rect(pt.X - HandleHalf, pt.Y - HandleHalf, HandleHalf * 2, HandleHalf * 2));
        }
    }

    private void DrawRulersForCard(DrawingContext ctx, Rect card)
    {
        var topRect = new Rect(card.X, card.Y - RulerThickness, card.Width, RulerThickness);
        var leftRect = new Rect(card.X - RulerThickness, card.Y, RulerThickness, card.Height);
        var corner = new Rect(card.X - RulerThickness, card.Y - RulerThickness, RulerThickness, RulerThickness);
        var pen = new Pen(RulerBorder, 1);
        ctx.DrawRectangle(RulerBg, pen, corner);
        ctx.DrawRectangle(RulerBg, pen, topRect);
        ctx.DrawRectangle(RulerBg, pen, leftRect);

        // Adaptive tick step so labels never collide
        double pxPerDocX = card.Width / Math.Max(1, DocW);
        int step = pxPerDocX < 0.14 ? 1000 : pxPerDocX < 0.28 ? 500 : 250;
        for (int dx = 0; dx <= DocW; dx += step)
        {
            double x = card.X + dx * pxPerDocX;
            ctx.DrawLine(pen, new Point(x, topRect.Bottom - 6), new Point(x, topRect.Bottom));
            var ft = new FormattedText(dx.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, RulerTypeface, 8.5, RulerText);
            if (x + ft.Width < topRect.Right + 6)
                ctx.DrawText(ft, new Point(x + 2, topRect.Y + 2));
        }

        double pxPerDocY = card.Height / Math.Max(1, DocH);
        int stepY = pxPerDocY < 0.14 ? 1000 : pxPerDocY < 0.28 ? 500 : 250;
        for (int dy = 0; dy <= DocH; dy += stepY)
        {
            double y = card.Y + dy * pxPerDocY;
            ctx.DrawLine(pen, new Point(leftRect.Right - 6, y), new Point(leftRect.Right, y));
            var ft = new FormattedText(dy.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, RulerTypeface, 8.5, RulerText);
            if (y + ft.Width < leftRect.Bottom + 6)
            {
                using (ctx.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(leftRect.X + 2, y + ft.Width + 2)))
                    ctx.DrawText(ft, new Point(0, 0));
            }
        }
    }

    private static double Dist(Point a, Point b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
