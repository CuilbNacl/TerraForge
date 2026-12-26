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
    private static readonly Pen OuterBoxPen = new(Cyan, 1.1, new DashStyle([4, 3], 0));
    private static readonly Pen HandlePen = new(Cyan, 1.5);
    private static readonly Pen GuidePen = new(Cyan, 1.0, new DashStyle([4, 3], 0));
    private static readonly Pen SnapPen = new(SnapGold, 1.2);
    private static readonly Typeface RulerTypeface = new("Consolas, Microsoft YaHei, sans-serif");

    public bool ShowRulers { get; set; }
    public bool ShowTransformBox { get; set; }
    public bool TransformOnBackCard { get; set; }
    public bool SupportsRotation { get; set; }
    public Rect TransformCardRect => TransformOnBackCard ? BackCardRect : FrontCardRect;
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
    private const double RotateOffset = 20.0;
    private const double InterCardSafeMargin = 8.0;

    public Rect? OtherCardRect => HasBackCard && BackCardRect.Width > 1
        ? (TransformOnBackCard ? FrontCardRect : BackCardRect)
        : null;

    /// <summary>
    /// Clamps a viewport point along the segment toward the active box center so handles never
    /// intrude onto the sibling card's interactive region while keeping true document geometry unchanged.
    /// </summary>
    private Point ClampHandleAwayFromSibling(Point pt, Point center)
    {
        if (OtherCardRect is not { } other) return pt;
        if (!TransformOnBackCard)
        {
            double maxX = other.Left - InterCardSafeMargin;
            if (pt.X <= maxX) return pt;
            double dx = pt.X - center.X;
            if (Math.Abs(dx) < 1e-3) return new Point(maxX, pt.Y);
            double t = Math.Clamp((maxX - center.X) / dx, 0.0, 1.0);
            return new Point(maxX, center.Y + (pt.Y - center.Y) * t);
        }
        else
        {
            double minX = other.Right + InterCardSafeMargin;
            if (pt.X >= minX) return pt;
            double dx = pt.X - center.X;
            if (Math.Abs(dx) < 1e-3) return new Point(minX, pt.Y);
            double t = Math.Clamp((minX - center.X) / dx, 0.0, 1.0);
            return new Point(minX, center.Y + (pt.Y - center.Y) * t);
        }
    }

    public (Point[] Corners, Point[] Midpoints, Point Center, Point RotateKnob, double ScaleX, double ScaleY) GetInteractiveBoxPoints()
    {
        var (corners, mids, center, rotKnob, sx, sy) = GetBoxPoints();
        if (OtherCardRect is null)
            return (corners, mids, center, rotKnob, sx, sy);

        var clampedCorners = new Point[4];
        var clampedMids = new Point[4];
        for (int i = 0; i < 4; i++)
        {
            clampedCorners[i] = ClampHandleAwayFromSibling(corners[i], center);
            clampedMids[i] = ClampHandleAwayFromSibling(mids[i], center);
        }
        var clampedRot = ClampHandleAwayFromSibling(rotKnob, center);
        return (clampedCorners, clampedMids, center, clampedRot, sx, sy);
    }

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

    public (TransformHandle Handle, GuideLine? Guide) HitTest(Point vp)
    {
        if (ShowRulers)
        {
            var ruler = HitRuler(IsOnBack(vp) ? BackCardRect : FrontCardRect);
            if (ruler != TransformHandle.None) return (ruler, null);
        }

        bool body = false;
        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0 && TransformCardRect.Width > 0)
        {
            var (trueCorners, _, center, _, _, _) = GetBoxPoints();
            var (corners, mids, _, rotKnob, _, _) = GetInteractiveBoxPoints();
            bool inSiblingCard = OtherCardRect is { } sibling && sibling.Contains(vp);
            if (!inSiblingCard)
            {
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
                    body = Math.Abs(relative.X) <= Dist(trueCorners[0], trueCorners[1]) / 2 &&
                        Math.Abs(relative.Y) <= Dist(trueCorners[1], trueCorners[2]) / 2;
                }

                void Check(Point handle, TransformHandle kind)
                {
                    double candidate = Dist(vp, handle);
                    if (candidate > distance) return;
                    distance = candidate;
                    closest = kind;
                }
            }
        }

        if (ShowRulers)
        {
            bool back = IsOnBack(vp);
            var card = back ? BackCardRect : FrontCardRect;
            foreach (var guide in Guides)
            {
                if (guide.Horizontal)
                {
                    double y = DocToView(0, guide.DocPos, back).Y;
                    if (Math.Abs(vp.Y - y) <= 5 && vp.X >= FrontCardRect.X - RulerThickness &&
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

    public bool IsOnBack(Point point) => HasBackCard &&
        new Rect(BackCardRect.X - RulerThickness, BackCardRect.Y - RulerThickness,
            BackCardRect.Width + RulerThickness, BackCardRect.Height + RulerThickness).Contains(point);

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

        }

        var card = TransformCardRect;
        if (SnapToCardCenterH)
            ctx.DrawLine(SnapPen, new Point(card.X, card.Center.Y), new Point(card.Right, card.Center.Y));
        if (SnapToCardCenterV)
            ctx.DrawLine(SnapPen, new Point(card.Center.X, card.Y), new Point(card.Center.X, card.Bottom));

        if (ShowTransformBox && PortraitDocW > 0 && PortraitDocH > 0)
        {
            var (trueCorners, _, center, _, _, _) = GetBoxPoints();
            var (corners, mids, _, rotKnob, _, _) = GetInteractiveBoxPoints();
            var trueGeo = new StreamGeometry();
            using (var gc = trueGeo.Open())
            {
                gc.BeginFigure(trueCorners[0], true);
                gc.LineTo(trueCorners[1]);
                gc.LineTo(trueCorners[2]);
                gc.LineTo(trueCorners[3]);
                gc.EndFigure(true);
            }

            // 1. Cyan fill is strictly clipped to the active card so wide/square portraits NEVER wash over the sibling card or headers.
            using (ctx.PushClip(card))
                ctx.DrawGeometry(CyanFill, null, trueGeo);

            // 2. Subtle dashed outer outline clipped to the active card's side half-plane (never crosses into sibling card).
            Rect sideClip = OtherCardRect is { } sibling
                ? (!TransformOnBackCard
                    ? new Rect(0, 0, Math.Max(0, sibling.Left - InterCardSafeMargin), Bounds.Height)
                    : new Rect(sibling.Right + InterCardSafeMargin, 0, Math.Max(0, Bounds.Width - (sibling.Right + InterCardSafeMargin)), Bounds.Height))
                : new Rect(Bounds.Size);
            using (ctx.PushClip(sideClip))
            {
                ctx.DrawGeometry(null, OuterBoxPen, trueGeo);
                using (ctx.PushClip(card))
                    ctx.DrawGeometry(null, BoxPen, trueGeo);
            }

            // Rotation stem & knob
            if (SupportsRotation)
            {
                ctx.DrawLine(BoxPen, mids[0], rotKnob);
                ctx.DrawEllipse(Brushes.White, HandlePen, rotKnob, 5.0, 5.0);
            }

            // Center crosshair (+) clipped to sideClip
            if (sideClip.Contains(center))
            {
                ctx.DrawLine(BoxPen, new Point(center.X - 6, center.Y), new Point(center.X + 6, center.Y));
                ctx.DrawLine(BoxPen, new Point(center.X, center.Y - 6), new Point(center.X, center.Y + 6));
            }

            // 8 white square handles (4 corners + 4 midpoints) — kept on active card's side so all 8 remain operable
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
