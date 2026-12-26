using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal enum CutoutTool { Move, Pen, Select, Hand }
internal enum CutoutPreview { Overlay, Cutout, Background }
internal readonly record struct CutoutTransform(float Scale, float X, float Y);

internal sealed class CutoutCanvasControl(int docW, int docH, Func<CutoutTransform, SKRect> placement) : Control, IDisposable
{
    private sealed record State(PortraitMaskShape[] Shapes, int Base, bool Invert, float Feather, CutoutTransform Transform);
    private readonly Stack<State> _undo = new(), _redo = new();
    private readonly List<SKBitmap> _mips = [];
    private readonly List<MaskAnchor> _draft = [];
    private readonly Stack<MaskAnchor> _draftRedo = new();
    private readonly List<(bool Vertical, double Position)> _guides = [];
    private readonly List<(bool Vertical, double Position)> _snaps = [];
    private readonly List<StreamGeometry> _paths = [];
    private WriteableBitmap? _composite;
    private SKBitmap? _alpha;
    private bool _dirty = true, _maskDirty = true, _fit = true;
    private bool _space, _alt, _pan, _transformKeyDown;
    private Point? _hover;
    private Point _press;
    private Point _cameraStart;
    private IPointer? _pointer;
    private int _guideDrag = -1;
    private Point? _transformHandle;
    private CutoutTransform _transformStart;
    private CutoutTransform? _transformBackup;
    private (int Shape, int Anchor, int Part, MaskAnchor Original)? _pointDrag;
    private State? _gestureBackup;
    private PortraitMaskOperation _draftOp;
    private int _active = -1, _selectedAnchor = -1;
    private UiTheme _theme = new(false);
    private static readonly IBrush Cyan = Brush.Parse("#22d3ee");
    private static readonly IBrush Handle = Brush.Parse("#94a3b8");
    private static readonly IBrush Gold = Brush.Parse("#fbbf24");
    internal static readonly IBrush[] OpBrushes =
        [Brush.Parse("#22c55e"), Brush.Parse("#ef4444"), Brush.Parse("#38bdf8"), Brush.Parse("#f59e0b")];
    private const double Ruler = 18;

    public event Action? Changed;
    public event Action? CameraChanged;
    public event Action? HoleDetected;
    public double CamX { get; private set; }
    public double CamY { get; private set; }
    public double CamScale { get; private set; } = 1;
    public CutoutTool Tool { get; private set; } = CutoutTool.Pen;
    public CutoutPreview Preview { get; private set; }
    public PortraitMaskOperation Operation { get; private set; }
    public List<PortraitMaskShape> Shapes { get; } = [];
    public int BaseMode { get; private set; }
    public bool Invert { get; private set; }
    public float Feather { get; private set; }
    public bool ShowRulers { get; private set; }
    public bool ReferenceEnabled { get; private set; }
    public float ReferenceOpacity { get; private set; } = 0.55f;
    public SKImage? ReferenceUnderlay { get; set; }
    public SKImage? ReferenceOverlay { get; set; }
    public SKRect? DefaultFrame { get; set; }
    public float Rotation { get; set; }
    public bool FlipH { get; set; }
    public bool FlipV { get; set; }
    public CutoutTransform Transform { get; private set; } = new(1, 0, 0);
    public bool IsTransforming => _transformBackup.HasValue;
    public bool CanUndo => _draft.Count > 0 || _undo.Count > 0;
    public bool CanRedo => _draftRedo.Count > 0 || _redo.Count > 0;
    public bool HasGuides => _guides.Count > 0;
    public int ActiveShape => _active;
    public SKBitmap? Source => _mips.Count > 0 ? _mips[0] : null;
    public int NaturalWidth { get; private set; }
    public int NaturalHeight { get; private set; }
    public SKRect SourceRect => placement(Transform);
    public bool HasMask => Shapes.Any(s => s.Closed && s.Points.Count >= 3) || BaseMode != 0 || Invert;
    public PortraitMask Mask => new(Shapes.ToArray(), BaseMode == 1, Invert, Feather, BaseMode == 2);
    public bool CanClose => _draft.Count >= 3;
    public bool HasDraft => _draft.Count > 0;

    public static List<SKBitmap> BuildMipPyramid(SKBitmap source, CancellationToken ct = default)
    {
        var mips = new List<SKBitmap>();
        try
        {
            source.SetImmutable();
            mips.Add(source);
            var current = source;
            while (Math.Max(current.Width, current.Height) > 1200)
            {
                ct.ThrowIfCancellationRequested();
                var next = new SKBitmap(Math.Max(1, current.Width / 2), Math.Max(1, current.Height / 2));
                using (var canvas = new SKCanvas(next))
                {
                    CutoutRaster.DrawSource(canvas, current, SKRect.Create(next.Width, next.Height), 0, false, false);
                    canvas.Flush();
                }
                next.SetImmutable();
                mips.Add(next);
                current = next;
            }
            return mips;
        }
        catch
        {
            // Dispose only newly created mip levels (index >= 1); caller owns source if index 0 failed.
            for (int i = 1; i < mips.Count; i++) mips[i].Dispose();
            throw;
        }
    }

    public void SetSource(SKBitmap source, CutoutTransform transform, PortraitMask? mask, int baseMode)
    {
        var mips = BuildMipPyramid(source);
        SetSourceWithMips(mips, source.Width, source.Height, transform, mask, baseMode);
    }

    public void SetSourceWithMips(IReadOnlyList<SKBitmap> mips, int naturalWidth, int naturalHeight,
        CutoutTransform transform, PortraitMask? mask, int baseMode)
    {
        EndInput();
        _transformBackup = null;
        foreach (var mip in _mips) mip.Dispose();
        _mips.Clear();
        _mips.AddRange(mips);
        NaturalWidth = naturalWidth > 0 ? naturalWidth : (Source?.Width ?? 0);
        NaturalHeight = naturalHeight > 0 ? naturalHeight : (Source?.Height ?? 0);
        _undo.Clear();
        _redo.Clear();
        _draft.Clear();
        _draftRedo.Clear();
        Restore(new(mask?.Shapes.ToArray() ?? [], baseMode, mask?.Invert ?? false, mask?.FeatherPx ?? 0, transform));
        SetTool(CutoutTool.Pen);
        FitViewport();
    }

    public void ApplyTheme(UiTheme theme) { _theme = theme; InvalidateVisual(); }
    public void SetOperation(PortraitMaskOperation operation)
    {
        Operation = _draftOp = operation;
        Changed?.Invoke();
        InvalidateVisual();
    }
    public void SetPreview(CutoutPreview preview) { Preview = preview; Repaint(); Changed?.Invoke(); }
    public void SetReference(bool enabled, float opacity)
    {
        ReferenceEnabled = enabled;
        ReferenceOpacity = opacity;
        Repaint();
        Changed?.Invoke();
    }
    public void ToggleRulers() { ShowRulers = !ShowRulers; InvalidateVisual(); Changed?.Invoke(); }
    public void ClearGuides() { _guides.Clear(); InvalidateVisual(); Changed?.Invoke(); }
    public void SetTool(CutoutTool tool)
    {
        if (IsTransforming && tool is CutoutTool.Pen or CutoutTool.Select) FinishTransform(true);
        Tool = tool;
        UpdateCursor();
        InvalidateVisual();
        Changed?.Invoke();
    }
    public void SetTransform(CutoutTransform transform)
    {
        if (Transform == transform) return;
        if (!IsTransforming) Push();
        Transform = transform;
        Repaint();
        Changed?.Invoke();
    }
    public void SetMaskOptions(int baseMode, bool invert, float feather)
    {
        if (BaseMode == baseMode && Invert == invert && Feather == feather) return;
        Push();
        BaseMode = baseMode;
        Invert = invert;
        Feather = feather;
        MaskChanged();
    }
    public void SelectShape(int index)
    {
        _active = index;
        _selectedAnchor = -1;
        SetTool(CutoutTool.Select);
    }
    public void SetShapeOperation(int index, PortraitMaskOperation op)
    {
        if (Shapes[index].Operation == op) return;
        Push();
        Shapes[index] = Shapes[index] with { Operation = op };
        MaskChanged();
    }
    public void RemoveShape(int index)
    {
        Push();
        Shapes.RemoveAt(index);
        _active = _selectedAnchor = -1;
        MaskChanged();
    }
    public void ClearShapes()
    {
        if (Shapes.Count > 0) Push();
        Shapes.Clear();
        _draft.Clear();
        _draftRedo.Clear();
        _active = _selectedAnchor = -1;
        MaskChanged();
    }
    public void ClosePath()
    {
        if (!CanClose) return;
        var op = _draftOp;
        if (op == PortraitMaskOperation.Add && CutoutGeometry.IsShapeMostlyInsideExistingAdd(_draft, Shapes))
        {
            op = PortraitMaskOperation.Exclude;
            HoleDetected?.Invoke();
        }
        Push();
        Shapes.Add(new(op, true, _draft.ToArray()));
        _draft.Clear();
        _draftRedo.Clear();
        _active = Shapes.Count - 1;
        _selectedAnchor = -1;
        MaskChanged();
    }

    private State Capture() => new(Shapes.ToArray(), BaseMode, Invert, Feather, Transform);
    private void Push(State? state = null) { _undo.Push(state ?? Capture()); _redo.Clear(); }
    private void Restore(State state)
    {
        Shapes.Clear();
        Shapes.AddRange(state.Shapes);
        BaseMode = state.Base;
        Invert = state.Invert;
        Feather = state.Feather;
        Transform = state.Transform;
        _active = _selectedAnchor = -1;
        MaskChanged();
    }
    public void Undo()
    {
        if (_draft.Count > 0) { PopDraft(); return; }
        if (IsTransforming) { FinishTransform(false); return; }
        if (!_undo.TryPop(out var state)) return;
        _draftRedo.Clear();
        _redo.Push(Capture());
        Restore(state);
    }
    public void Redo()
    {
        if (IsTransforming) return;
        if (_draftRedo.TryPop(out var anchor))
        {
            _draft.Add(anchor);
            Changed?.Invoke();
            InvalidateVisual();
            return;
        }
        if (_draft.Count > 0 || !_redo.TryPop(out var state)) return;
        _undo.Push(Capture());
        Restore(state);
    }
    private void PopDraft()
    {
        if (_draft.Count == 0) return;
        _draftRedo.Push(_draft[^1]);
        _draft.RemoveAt(_draft.Count - 1);
        _selectedAnchor = -1;
        Changed?.Invoke();
        InvalidateVisual();
    }
    private void DeleteAnchor()
    {
        if (_selectedAnchor < 0) return;
        if (_active < 0)
        {
            if (_selectedAnchor < _draft.Count) _draft.RemoveAt(_selectedAnchor);
            _draftRedo.Clear();
            _selectedAnchor = -1;
            Changed?.Invoke();
            InvalidateVisual();
            return;
        }
        var shape = Shapes[_active];
        if (shape.Points.Count <= 3) { RemoveShape(_active); return; }
        Push();
        int index = _selectedAnchor;
        Shapes[_active] = shape with { Points = shape.Points.Where((_, i) => i != index).ToArray() };
        _selectedAnchor = -1;
        MaskChanged();
    }

    public void ToggleTransform()
    {
        if (Source is null) return;
        if (IsTransforming) { FinishTransform(true); return; }
        _transformBackup = Transform;
        SetTool(CutoutTool.Move);
    }
    public void FinishTransform(bool commit)
    {
        if (_transformBackup is not { } backup) return;
        EndInput();
        _transformBackup = null;
        if (!commit) Transform = backup;
        else if (backup != Transform) Push(Capture() with { Transform = backup });
        Repaint();
        Changed?.Invoke();
    }

    public void FitViewport()
    {
        if (Bounds.Width <= 1 || Bounds.Height <= 1) { _fit = true; return; }
        _fit = false;
        double width = Bounds.Width - Ruler, height = Bounds.Height - Ruler;
        CamScale = Math.Clamp(Math.Min((width - 48) / docW, (height - 48) / docH), 0.04, 32);
        CamX = Ruler + (width - docW * CamScale) / 2;
        CamY = Ruler + (height - docH * CamScale) / 2;
        CameraUpdated();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (_fit) global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_fit) FitViewport(); });
        return result;
    }

    private Point ToDoc(Point p) => new((p.X - CamX) / CamScale, (p.Y - CamY) / CamScale);
    private Point Screen(double x, double y) => new(CamX + x * CamScale, CamY + y * CamScale);
    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private void CameraUpdated() { CameraChanged?.Invoke(); InvalidateVisual(); }
    private void Repaint() { _dirty = true; InvalidateVisual(); }
    private void MaskChanged()
    {
        _maskDirty = true;
        _paths.Clear();
        foreach (var shape in Shapes) _paths.Add(Path(shape.Points, shape.Closed));
        Repaint();
        Changed?.Invoke();
    }

    private void EnsureComposite()
    {
        if (!_dirty || Source is null) return;
        const int maxEdge = 1600;
        double scale = Math.Min(1, maxEdge / (double)Math.Max(docW, docH));
        int width = Math.Max(1, (int)Math.Round(docW * scale)), height = Math.Max(1, (int)Math.Round(docH * scale));
        float sx = (float)width / docW, sy = (float)height / docH;
        _composite ??= new(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        if (Preview != CutoutPreview.Background && HasMask && _maskDirty)
        {
            _alpha?.Dispose();
            _alpha = CutoutRaster.BuildMask(width, height, sx, sy, Mask, DefaultFrame);
            _maskDirty = false;
        }

        using var framebuffer = _composite.Lock();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul),
            framebuffer.Address, framebuffer.RowBytes);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var pixelBounds = SKRect.Create(width, height);
        using var referencePaint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(ReferenceOpacity * 255)) };
        if (ReferenceEnabled && ReferenceUnderlay is not null) canvas.DrawImage(ReferenceUnderlay, pixelBounds, referencePaint);
        if (Preview == CutoutPreview.Cutout && HasMask) canvas.SaveLayer();
        var rect = SourceRect;
        var mip = _mips[0];
        for (int i = 1; i < _mips.Count; i++)
        {
            var next = _mips[i];
            if (next.Width < rect.Width * sx || next.Height < rect.Height * sy) break;
            mip = next;
        }
        canvas.Save();
        canvas.Scale(sx, sy);
        CutoutRaster.DrawSource(canvas, mip, rect, Rotation, FlipH, FlipV);
        canvas.Restore();
        if (Preview == CutoutPreview.Cutout && HasMask)
        {
            using var clip = new SKPaint { BlendMode = SKBlendMode.DstIn };
            canvas.DrawBitmap(_alpha!, 0, 0, clip);
            canvas.Restore();
        }
        else if (Preview == CutoutPreview.Overlay && HasMask)
        {
            canvas.SaveLayer();
            canvas.Clear(new SKColor(239, 68, 68, 92));
            using var clip = new SKPaint { BlendMode = SKBlendMode.DstOut };
            canvas.DrawBitmap(_alpha!, 0, 0, clip);
            canvas.Restore();
        }
        if (ReferenceEnabled && ReferenceOverlay is not null) canvas.DrawImage(ReferenceOverlay, pixelBounds, referencePaint);
        canvas.Flush();
        _dirty = false;
    }

    public override void Render(DrawingContext ctx)
    {
        var view = new Rect(Bounds.Size);
        ctx.FillRectangle(_theme.StageBg, view);
        if (Source is null) return;
        EnsureComposite();
        using var clip = ctx.PushClip(view);
        var stage = new Rect(CamX, CamY, docW * CamScale, docH * CamScale);
        ctx.DrawRectangle(_theme.Checkerboard, null, stage, boxShadows: new BoxShadows(
            new BoxShadow { Blur = 18, OffsetY = 5, Color = _theme.ShadowColor }));
        if (_composite is not null) ctx.DrawImage(_composite, stage);
        if (DefaultFrame is { } frame)
            ctx.DrawRectangle(null, new Pen(Cyan, 1, DashStyle.Dash), new Rect(
                Screen(frame.Left, frame.Top), Screen(frame.Right, frame.Bottom)));
        using (ctx.PushTransform(Matrix.CreateScale(CamScale, CamScale) * Matrix.CreateTranslation(CamX, CamY)))
        {
            for (int i = 0; i < Shapes.Count; i++)
            {
                var brush = OpBrushes[(int)Shapes[i].Operation];
                bool active = i == _active;
                IBrush? fill = active && brush is ISolidColorBrush color ? new SolidColorBrush(color.Color, 0.1) : null;
                ctx.DrawGeometry(fill, new Pen(brush, (active ? 1.5 : 1) / CamScale, active ? null : DashStyle.Dash), _paths[i]);
            }
            if (_draft.Count > 0)
            {
                var hover = Tool == CutoutTool.Pen && !_alt && _pointDrag is null ? _hover : null;
                ctx.DrawGeometry(null, new Pen(OpBrushes[(int)_draftOp], 1.5 / CamScale), Path(_draft, false, hover));
            }
        }

        if (_draft.Count > 0)
        {
            DrawAnchors(ctx, _draft, _draftOp, _active < 0 ? _selectedAnchor : -1, Tool == CutoutTool.Select || _alt);
            var first = Screen(_draft[0].X, _draft[0].Y);
            var brush = OpBrushes[(int)_draftOp];
            ctx.DrawEllipse(brush, null, first, 3, 3);
            if (CanClose && !_alt && _hover is { } hover && Distance(first, Screen(hover.X, hover.Y)) <= 14)
                ctx.DrawEllipse(null, new Pen(brush, 2), first, 8, 8);
        }
        if (_active >= 0 && (Tool == CutoutTool.Select || Tool == CutoutTool.Pen && _alt))
            DrawAnchors(ctx, Shapes[_active].Points, Shapes[_active].Operation, _selectedAnchor, true);
        if (IsTransforming) DrawTransform(ctx);
        if (ShowRulers) DrawRulers(ctx);
        foreach (var snap in _snaps) DrawGuide(ctx, snap, Gold);
    }

    private static StreamGeometry Path(IReadOnlyList<MaskAnchor> points, bool closed, Point? hover = null)
    {
        var path = new StreamGeometry();
        if (points.Count == 0) return path;
        using var context = path.Open();
        context.BeginFigure(new(points[0].X, points[0].Y), closed);
        for (int i = 1; i < points.Count + (closed ? 1 : 0); i++)
        {
            var a = points[i - 1];
            var b = points[i % points.Count];
            context.CubicBezierTo(new(a.OutX, a.OutY), new(b.InX, b.InY), new(b.X, b.Y));
        }
        if (hover is { } cursor)
        {
            var last = points[^1];
            context.CubicBezierTo(new(last.OutX, last.OutY), cursor, cursor);
        }
        context.EndFigure(closed);
        return path;
    }

    private void DrawAnchors(DrawingContext ctx, IReadOnlyList<MaskAnchor> points, PortraitMaskOperation operation,
        int selected, bool handles)
    {
        var pen = new Pen(OpBrushes[(int)operation], 1.3);
        var handlePen = new Pen(Handle);
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var p = Screen(a.X, a.Y);
            if (handles)
            {
                DrawHandle(Screen(a.InX, a.InY));
                DrawHandle(Screen(a.OutX, a.OutY));
            }
            ctx.DrawRectangle(i == selected ? pen.Brush : _theme.Panel, pen, new Rect(p.X - 3, p.Y - 3, 6, 6));

            void DrawHandle(Point h)
            {
                if (h == p) return;
                ctx.DrawLine(handlePen, p, h);
                ctx.DrawEllipse(_theme.Panel, handlePen, h, 3.5, 3.5);
            }
        }
    }

    private static readonly Point[] Handles =
        [new(-1,-1), new(0,-1), new(1,-1), new(1,0), new(1,1), new(0,1), new(-1,1), new(-1,0)];

    private Point Rotate(Point v, bool inverse = false)
    {
        double angle = Rotation * Math.PI / 180 * (inverse ? -1 : 1);
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        return new(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private Point BoxPoint(SKRect rect, Point handle)
    {
        var delta = Rotate(new(handle.X * rect.Width / 2, handle.Y * rect.Height / 2));
        return new(rect.MidX + delta.X, rect.MidY + delta.Y);
    }

    private void DrawTransform(DrawingContext ctx)
    {
        var rect = SourceRect;
        var pen = new Pen(Cyan, 1.2);
        for (int i = 0; i < Handles.Length; i++)
        {
            var a = BoxPoint(rect, Handles[i]);
            var b = BoxPoint(rect, Handles[(i + 1) % Handles.Length]);
            ctx.DrawLine(pen, Screen(a.X, a.Y), Screen(b.X, b.Y));
        }
        foreach (var handle in Handles)
        {
            var a = BoxPoint(rect, handle);
            var p = Screen(a.X, a.Y);
            ctx.DrawRectangle(Brushes.White, pen, new Rect(p.X - 4, p.Y - 4, 8, 8));
        }
        var center = Screen(rect.MidX, rect.MidY);
        ctx.DrawLine(pen, new(center.X - 6, center.Y), new(center.X + 6, center.Y));
        ctx.DrawLine(pen, new(center.X, center.Y - 6), new(center.X, center.Y + 6));
    }

    private void DrawGuide(DrawingContext ctx, (bool Vertical, double Position) guide, IBrush brush)
    {
        var pen = new Pen(brush, 1);
        if (guide.Vertical)
        {
            double x = Screen(guide.Position, 0).X;
            ctx.DrawLine(pen, new(x, Ruler), new(x, Bounds.Height));
        }
        else
        {
            double y = Screen(0, guide.Position).Y;
            ctx.DrawLine(pen, new(Ruler, y), new(Bounds.Width, y));
        }
    }

    private void DrawRulers(DrawingContext ctx)
    {
        foreach (var guide in _guides) DrawGuide(ctx, guide, Cyan);
        ctx.FillRectangle(_theme.Panel, new Rect(0, 0, Bounds.Width, Ruler));
        ctx.FillRectangle(_theme.Panel, new Rect(0, 0, Ruler, Bounds.Height));
        double decade = Math.Pow(10, Math.Floor(Math.Log10(75 / CamScale)));
        double major = decade * (75 / CamScale / decade switch { > 5 => 10, > 2 => 5, _ => 2 });
        var pen = new Pen(_theme.Muted);
        Axis(true, CamX, Bounds.Width);
        Axis(false, CamY, Bounds.Height);
        ctx.FillRectangle(_theme.PanelAlt, new Rect(0, 0, Ruler, Ruler));

        void Axis(bool horizontal, double camera, double length)
        {
            double tick = major / 5;
            int start = (int)Math.Ceiling((Ruler - camera) / CamScale / tick);
            for (int i = start; camera + i * tick * CamScale <= length; i++)
            {
                double p = camera + i * tick * CamScale;
                bool label = i % 5 == 0;
                double size = label ? 7 : 3;
                if (horizontal) ctx.DrawLine(pen, new(p, Ruler - size), new(p, Ruler));
                else ctx.DrawLine(pen, new(Ruler - size, p), new(Ruler, p));
                if (!label) continue;
                var text = new FormattedText((i * tick).ToString("0"), System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 9, _theme.Text);
                if (horizontal) ctx.DrawText(text, new(p + 2, 0));
                else
                {
                    using var rotate = ctx.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(0, p - 2));
                    ctx.DrawText(text, new(0, 0));
                }
            }
        }
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (_pointer is not null && e.Key is Key.V or Key.P or Key.A or Key.H or Key.T
            or Key.Enter or Key.Escape or Key.Z or Key.Y or Key.Delete or Key.Back)
            EndInput();
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control)
        {
            if (e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { Undo(); return true; }
            if (e.Key is Key.Z or Key.Y) { Redo(); return true; }
            return false;
        }
        switch (e.Key)
        {
            case Key.V: SetTool(CutoutTool.Move); break;
            case Key.P: SetTool(CutoutTool.Pen); break;
            case Key.A: SetTool(CutoutTool.Select); break;
            case Key.H: SetTool(CutoutTool.Hand); break;
            case Key.T when !e.KeyModifiers.HasFlag(KeyModifiers.Meta):
                if (!_transformKeyDown) ToggleTransform();
                _transformKeyDown = true;
                break;
            case Key.Enter: if (IsTransforming) FinishTransform(true); else if (CanClose) ClosePath(); else return false; break;
            case Key.Escape:
                EndInput();
                if (IsTransforming) FinishTransform(false);
                else
                {
                    _draft.Clear();
                    _draftRedo.Clear();
                    _selectedAnchor = -1;
                    InvalidateVisual();
                    Changed?.Invoke();
                }
                break;
            case Key.Delete:
            case Key.Back: DeleteAnchor(); break;
            case Key.Space: _space = true; UpdateCursor(); break;
            case Key.LeftAlt:
            case Key.RightAlt: _alt = true; InvalidateVisual(); break;
            default: return false;
        }
        return true;
    }

    public bool HandleKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space) { _space = false; UpdateCursor(); return true; }
        if (e.Key == Key.T) { _transformKeyDown = false; return true; }
        if (e.Key is not (Key.LeftAlt or Key.RightAlt)) return false;
        _alt = false;
        InvalidateVisual();
        return true;
    }

    public void Deactivate()
    {
        _space = _alt = _transformKeyDown = false;
        EndInput();
        UpdateCursor();
        InvalidateVisual();
    }

    private void UpdateCursor() => Cursor = _space || _pan || Tool is CutoutTool.Move or CutoutTool.Hand
        ? new Cursor(StandardCursorType.Hand) : new Cursor(StandardCursorType.Cross);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Source is null) return;
        var p = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var anchor = ToDoc(p);
            CamScale = Math.Clamp(CamScale * Math.Pow(1.18, e.Delta.Y), 0.04, 32);
            CamX = p.X - anchor.X * CamScale;
            CamY = p.Y - anchor.Y * CamScale;
        }
        else if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
            CamX += (e.Delta.X == 0 ? e.Delta.Y : e.Delta.X) * 48;
        else
        {
            CamX += e.Delta.X * 48;
            CamY += e.Delta.Y * 48;
        }
        _hover = ToDoc(p);
        CameraUpdated();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Source is null || _pointer is not null) return;
        var position = e.GetPosition(this);
        var input = e.GetCurrentPoint(this).Properties;
        _alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (input.IsRightButtonPressed && _draft.Count > 0)
        {
            PopDraft();
            e.Handled = true;
            return;
        }
        if (!input.IsLeftButtonPressed && !input.IsMiddleButtonPressed) return;
        Focus();
        _press = ToDoc(position);
        _hover = _press;
        if (input.IsMiddleButtonPressed || _space)
            BeginPan(position);
        else if (ShowRulers && TryGuide(position, e.ClickCount))
        {
            if (_guideDrag < 0) { e.Handled = true; return; }
        }
        else if (Tool == CutoutTool.Hand || Tool == CutoutTool.Move && !IsTransforming)
            BeginPan(position);
        else if (IsTransforming)
        {
            if (!BeginTransformDrag(_press)) return;
        }
        else if (Tool == CutoutTool.Select || Tool == CutoutTool.Pen && _alt)
        {
            if (!BeginPointEdit(_press, e.ClickCount)) { e.Handled = true; return; }
        }
        else if (Tool == CutoutTool.Pen)
        {
            bool onStage = _press.X >= 0 && _press.Y >= 0 && _press.X <= docW && _press.Y <= docH;
            if (CanClose && (e.ClickCount > 1 || Distance(_press, new(_draft[0].X, _draft[0].Y)) <= 14 / CamScale))
            {
                ClosePath();
                e.Handled = true;
                return;
            }
            if (!onStage || e.ClickCount > 1) return;
            if (_draft.Count == 0) _draftOp = Operation;
            float x = (float)_press.X, y = (float)_press.Y;
            var anchor = new MaskAnchor(x, y, x, y, x, y);
            _draftRedo.Clear();
            _draft.Add(anchor);
            _active = -1;
            _selectedAnchor = _draft.Count - 1;
            _pointDrag = (-1, _selectedAnchor, 3, anchor);
            Changed?.Invoke();
        }
        else return;

        _pointer = e.Pointer;
        _pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    private void BeginPan(Point screen)
    {
        _pan = true;
        _press = screen;
        _cameraStart = new(CamX, CamY);
        UpdateCursor();
    }

    private bool TryGuide(Point screen, int clickCount)
    {
        int hit = _guides.FindLastIndex(g => g.Vertical
            ? Math.Abs(Screen(g.Position, 0).X - screen.X) <= 5
            : Math.Abs(Screen(0, g.Position).Y - screen.Y) <= 5);
        if (hit >= 0 && clickCount > 1)
        {
            _guides.RemoveAt(hit);
            Changed?.Invoke();
            InvalidateVisual();
            return true;
        }
        if (screen.X < Ruler || screen.Y < Ruler)
        {
            if (screen.X < Ruler && screen.Y < Ruler) return true;
            bool vertical = screen.X < Ruler;
            _guides.Add((vertical, vertical ? _press.X : _press.Y));
            hit = _guides.Count - 1;
            Changed?.Invoke();
        }
        if (hit < 0) return false;
        _guideDrag = hit;
        return true;
    }

    private bool BeginPointEdit(Point pt, int clickCount)
    {
        if (HitPoints(_draft, pt) is { } draft) return SelectPoint(-1, draft);
        if (_active >= 0 && HitPoints(Shapes[_active].Points, pt) is { } active)
            return SelectPoint(_active, active);
        if (Tool == CutoutTool.Select)
        {
            for (int i = Shapes.Count - 1; i >= 0; i--)
            {
                if (HitPoints(Shapes[i].Points, pt, false) is { } anchor) return SelectPoint(i, anchor);
                if (_paths[i].StrokeContains(new Pen(Brushes.White, 14 / CamScale), pt))
                {
                    SelectShape(i);
                    return false;
                }
            }
            SelectShape(-1);
        }
        return false;

        bool SelectPoint(int shape, (int Index, int Part) hit)
        {
            _active = shape;
            _selectedAnchor = hit.Index;
            var points = shape < 0 ? _draft : Shapes[shape].Points;
            if (clickCount > 1 && hit.Part == 0)
            {
                if (shape >= 0) Push();
                ReplacePoint(shape, hit.Index, CutoutGeometry.ToggleAnchorSmooth(points, hit.Index));
                Changed?.Invoke();
                InvalidateVisual();
                return false;
            }
            _pointDrag = (shape, hit.Index, hit.Part, points[hit.Index]);
            _gestureBackup = shape >= 0 ? Capture() : null;
            Changed?.Invoke();
            return true;
        }
    }

    private (int Index, int Part)? HitPoints(IReadOnlyList<MaskAnchor> points, Point pt, bool handles = true)
    {
        double best = 7 / CamScale;
        (int, int)? hit = null;
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            Check(i, 0, a.X, a.Y);
            if (!handles) continue;
            Check(i, 1, a.InX, a.InY);
            Check(i, 2, a.OutX, a.OutY);
        }
        return hit;

        void Check(int i, int part, float x, float y)
        {
            double distance = Distance(pt, new(x, y));
            if (distance >= best) return;
            best = distance;
            hit = (i, part);
        }
    }

    private bool BeginTransformDrag(Point pt)
    {
        var rect = SourceRect;
        var local = Rotate(new(pt.X - rect.MidX, pt.Y - rect.MidY), inverse: true);
        double tol = 8 / CamScale;
        foreach (var handle in Handles)
        {
            if (Distance(pt, BoxPoint(rect, handle)) <= tol)
            {
                _transformHandle = handle;
                break;
            }
        }
        double dx = Math.Abs(local.X) - rect.Width / 2, dy = Math.Abs(local.Y) - rect.Height / 2;
        if (_transformHandle is null)
        {
            if (Math.Abs(dx) <= tol && dy <= tol) _transformHandle = new(Math.Sign(local.X), 0);
            else if (Math.Abs(dy) <= tol && dx <= tol) _transformHandle = new(0, Math.Sign(local.Y));
            else if (dx > 0 || dy > 0) return false;
            else _transformHandle = new(0, 0);
        }
        _transformStart = Transform;
        return true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var doc = ToDoc(p);
        _hover = doc;
        _alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (_pan)
        {
            CamX = _cameraStart.X + p.X - _press.X;
            CamY = _cameraStart.Y + p.Y - _press.Y;
            _hover = ToDoc(p);
            CameraUpdated();
        }
        else if (_guideDrag >= 0)
        {
            var guide = _guides[_guideDrag];
            _guides[_guideDrag] = (guide.Vertical, guide.Vertical ? doc.X : doc.Y);
        }
        else if (_transformHandle is { } handle) DragTransform(doc, handle);
        else if (_pointDrag is { } drag)
        {
            var o = drag.Original;
            var delta = doc - _press;
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var target = drag.Part switch
            {
                0 => new Point(o.X + delta.X, o.Y + delta.Y),
                1 => new Point(o.InX + delta.X, o.InY + delta.Y),
                2 => new Point(o.OutX + delta.X, o.OutY + delta.Y),
                _ => doc
            };
            var (x, y) = shift ? CutoutGeometry.SnapAngle45(o.X, o.Y, (float)target.X, (float)target.Y)
                : ((float)target.X, (float)target.Y);
            float dx = x - o.X, dy = y - o.Y;
            var anchor = drag.Part switch
            {
                0 => new(x, y, o.InX + dx, o.InY + dy, o.OutX + dx, o.OutY + dy),
                1 when _alt => o with { InX = x, InY = y },
                2 when _alt => o with { OutX = x, OutY = y },
                1 => new(o.X, o.Y, x, y, o.X - dx, o.Y - dy),
                _ => new MaskAnchor(o.X, o.Y, o.X - dx, o.Y - dy, x, y)
            };
            ReplacePoint(drag.Shape, drag.Anchor, anchor);
        }
        InvalidateVisual();
    }

    private void ReplacePoint(int shapeIndex, int anchorIndex, MaskAnchor anchor)
    {
        if (shapeIndex < 0)
        {
            if (_draft[anchorIndex] != anchor) _draftRedo.Clear();
            _draft[anchorIndex] = anchor;
            return;
        }
        var shape = Shapes[shapeIndex];
        if (shape.Points[anchorIndex] == anchor) return;
        var points = shape.Points.ToArray();
        points[anchorIndex] = anchor;
        Shapes[shapeIndex] = shape with { Points = points };
        _paths[shapeIndex] = Path(points, shape.Closed);
        _maskDirty = true;
        Repaint();
    }

    private void DragTransform(Point pt, Point handle)
    {
        _snaps.Clear();
        var rect = placement(_transformStart);
        var delta = pt - _press;
        double cx = rect.MidX, cy = rect.MidY;
        float scale = _transformStart.Scale;
        if (handle == default)
        {
            cx += delta.X;
            cy += delta.Y;
            var corners = Handles.Select(h => BoxPoint(rect, h)).ToArray();
            cx += Snap(true, corners.Min(p => p.X) + delta.X, cx, corners.Max(p => p.X) + delta.X);
            cy += Snap(false, corners.Min(p => p.Y) + delta.Y, cy, corners.Max(p => p.Y) + delta.Y);
        }
        else
        {
            var origin = _alt ? new Point(cx, cy) : BoxPoint(rect, new(-handle.X, -handle.Y));
            var grip = BoxPoint(rect, handle);
            double vx = grip.X - origin.X, vy = grip.Y - origin.Y;
            double factor = 1 + (delta.X * vx + delta.Y * vy) / (vx * vx + vy * vy);
            double sx = Snap(true, origin.X + factor * vx);
            double sy = Snap(false, origin.Y + factor * vy);
            if (Math.Abs(vx) > 0.001 && sx != 0 && (sy == 0 || Math.Abs(vy) <= 0.001 || Math.Abs(sx / vx) <= Math.Abs(sy / vy)))
                factor += sx / vx;
            else if (Math.Abs(vy) > 0.001 && sy != 0) factor += sy / vy;
            scale = Math.Clamp((float)(scale * factor), 0.2f, 4f);
            factor = scale / _transformStart.Scale;
            _snaps.RemoveAll(s => Math.Abs(s.Position - (s.Vertical ? origin.X + factor * vx : origin.Y + factor * vy)) > 0.01);
            cx = origin.X + (cx - origin.X) * factor;
            cy = origin.Y + (cy - origin.Y) * factor;
        }

        var zero = placement(new(scale, 0, 0));
        var unit = placement(new(scale, 100, 100));
        var next = new CutoutTransform(scale, (float)((cx - zero.MidX) * 100 / (unit.MidX - zero.MidX)),
            (float)((cy - zero.MidY) * 100 / (unit.MidY - zero.MidY)));
        if (next == Transform) return;
        Transform = next;
        Repaint();
    }

    private double Snap(bool vertical, params double[] values)
    {
        double best = 7 / CamScale;
        double delta = 0;
        double? matched = null;
        Compare(vertical ? docW / 2.0 : docH / 2.0);
        foreach (var guide in _guides)
            if (guide.Vertical == vertical) Compare(guide.Position);
        if (matched is { } position) _snaps.Add((vertical, position));
        return delta;

        void Compare(double position)
        {
            foreach (double value in values)
            {
                var offset = position - value;
                if (Math.Abs(offset) >= best) continue;
                best = Math.Abs(offset);
                delta = offset;
                matched = position;
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        if (_guideDrag >= 0)
        {
            var p = e.GetPosition(this);
            if (p.X < Ruler || p.Y < Ruler || !new Rect(Bounds.Size).Contains(p))
                _guides.RemoveAt(_guideDrag);
        }
        EndInput();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer) EndInput();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_pointer is null) { _hover = null; InvalidateVisual(); }
    }

    private void EndInput()
    {
        var pointer = _pointer;
        _pointer = null;
        if (_gestureBackup is { } backup && _pointDrag is { Shape: >= 0 } drag
            && !ReferenceEquals(backup.Shapes[drag.Shape], Shapes[drag.Shape])) Push(backup);
        _gestureBackup = null;
        _pointDrag = null;
        _transformHandle = null;
        _guideDrag = -1;
        _snaps.Clear();
        _pan = false;
        pointer?.Capture(null);
        UpdateCursor();
        InvalidateVisual();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        foreach (var mip in _mips) mip.Dispose();
        _mips.Clear();
        _alpha?.Dispose();
        _composite?.Dispose();
        ReferenceUnderlay?.Dispose();
        ReferenceOverlay?.Dispose();
        _alpha = null;
        _composite = null;
        ReferenceUnderlay = ReferenceOverlay = null;
    }
}
