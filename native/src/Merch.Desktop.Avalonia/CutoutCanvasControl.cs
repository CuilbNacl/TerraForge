using System.Collections.Immutable;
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
internal enum CutoutPreview { Overlay, Cutout, Background, Mask, Split }
internal sealed partial class CutoutCanvasControl(int docW, int docH, Func<CutoutTransform, SKRect> placement) : Control, IDisposable
{
    private readonly CutoutHistory _history = new();
    private readonly List<SKBitmap> _mips = [];
    private ImmutableList<MaskAnchor> _draft = [];
    private ImmutableList<MaskAnchor>? _drawnDraft;
    private StreamGeometry? _draftGeometry;
    private ImmutableList<CanvasGuide> _guides = [];
    public CanvasSnapSettings Snapping { get; set; } = new();
    private readonly List<(bool Vertical, double Position)> _snaps = [];
    private readonly List<StreamGeometry> _paths = [];
    private WriteableBitmap? _composite;
    private SKBitmap? _alpha;
    private bool _dirty = true, _maskDirty = true, _fit = true;
    private bool _space, _alt, _control, _pan, _transformKeyDown;
    private const double PenDragThreshold = 2; // Screen DIP, independent of canvas zoom.
    private bool _retractOnClick;
    private bool EditingPoints => Tool == CutoutTool.Select || Tool == CutoutTool.Pen && (_alt || _control);
    private Point? _hover;
    private Point _press;
    private Point _cameraStart;
    private IPointer? _pointer;
    private int _guideDrag = -1;
    private Point? _transformHandle;
    private CutoutTransform _transformStart;
    private CutoutTransform? _transformBackup;
    private (int Shape, int Anchor, int Part, MaskAnchor Original)? _pointDrag;
    private CutoutEditState? _gestureBackup;
    private int _active = -1, _selectedAnchor = -1;
    private UiTheme _theme = new(false);
    private const double Ruler = 18;

    public event Action? Changed;
    public event Action? CameraChanged;
    public event Action? HoleDetected;
    public double CamX { get; private set; }
    public double CamY { get; private set; }
    public double CamScale { get; private set; } = 1;
    public CutoutTool Tool { get; private set; } = CutoutTool.Pen;
    public CutoutPreview Preview { get; private set; }
    private CutoutPreview _editingPreview;
    internal bool Inspecting => Preview is CutoutPreview.Mask or CutoutPreview.Split;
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
    public PortraitCrop? Crop { get; private set; }
    public bool IsTransforming => _transformBackup.HasValue;
    public bool CanUndo => IsTransforming || _history.CanUndo;
    public bool CanRedo => !IsTransforming && _history.CanRedo;
    public bool HasGuides => _guides.Count > 0;
    public int ActiveShape => _active;
    public SKBitmap? Source => _mips.Count > 0 ? _mips[0] : null;
    public int NaturalWidth { get; private set; }
    public int NaturalHeight { get; private set; }
    public SKRect SourceRect => placement(Transform);
    public bool HasMask => Shapes.Any(s => s.Closed && s.Points.Count >= 3) || BaseMode != 0 || Invert;
    public PortraitMask Mask => new(Shapes.ToArray(), BaseMode == 1, Invert, Feather, BaseMode == 2);
    public int DraftCount => _draft.Count;
    public bool CanClose => DraftCount >= 3;
    public bool HasDraft => DraftCount > 0;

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
        CutoutTransform transform, PortraitMask? mask, int baseMode, PortraitCrop? crop = null)
    {
        _loadOriginal = null;
        ReleaseDetail();
        CropRatio = 0;
        _miniature?.Dispose();
        _miniature = null;
        IsCropping = false;
        EndSliderEdit();
        EndInput();
        _transformBackup = null;
        foreach (var mip in _mips) mip.Dispose();
        _mips.Clear();
        _mips.AddRange(mips);
        NaturalWidth = naturalWidth > 0 ? naturalWidth : (Source?.Width ?? 0);
        NaturalHeight = naturalHeight > 0 ? naturalHeight : (Source?.Height ?? 0);
        _history.Reset();
        Restore(new(mask?.Shapes.ToArray() ?? [], baseMode, mask?.Invert ?? false, mask?.FeatherPx ?? 0, transform,
            [], PortraitMaskOperation.Add, -1, -1, crop));
        SetTool(CutoutTool.Pen);
        FitViewport();
    }

    public void ApplyTheme(UiTheme theme) { _theme = theme; InvalidateVisual(); }
    public void SetOperation(PortraitMaskOperation operation)
    {
        if (operation == Operation) return;
        if (HasDraft) Push();
        Operation = operation;
        Changed?.Invoke();
        InvalidateVisual();
    }
    public void SetPreview(CutoutPreview preview)
    {
        if (_pointer != null) return;
        if (IsCropping) ToggleCropFrame();
        if (preview is CutoutPreview.Mask or CutoutPreview.Split)
        {
            FinishTransform(true);
            if (!Inspecting) _editingPreview = Preview;
        }
        if (preview != CutoutPreview.Split)
        {
            _originalTile?.Dispose();
            _originalTile = null;
        }
        Preview = preview;
        UpdateCursor();
        Repaint();
        Changed?.Invoke();
    }
    public void SetReference(bool enabled, float opacity)
    {
        ReferenceEnabled = enabled;
        ReferenceOpacity = opacity;
        Repaint();
        Changed?.Invoke();
    }
    public void ToggleRulers()
    {
        ShowRulers = !ShowRulers;
        _snaps.Clear();
        InvalidateVisual();
        Changed?.Invoke();
    }
    public void ClearGuides()
    {
        if (!HasGuides || _pointer is not null || GuideOptions.Locked) return;
        FinishTransform(true);
        Push();
        _guides = [];
        InvalidateVisual();
        Changed?.Invoke();
    }
    public void SetTool(CutoutTool tool)
    {
        if (IsCropping) ToggleCropFrame();
        if (IsTransforming) FinishTransform(true);
        if (Inspecting) SetPreview(_editingPreview);
        Tool = tool;
        UpdateCursor();
        InvalidateVisual();
        Changed?.Invoke();
    }
    private CutoutEditState? _sliderStart;
    public void BeginSliderEdit() => _sliderStart ??= Capture();
    public void EndSliderEdit()
    {
        if (_sliderStart is not { } start) return;
        _sliderStart = null;
        if ((!IsTransforming && start.Transform != Transform) || start.Feather != Feather ||
            start.Base != BaseMode || start.Invert != Invert)
        {
            Push(start);
            Changed?.Invoke();
        }
    }

    public void SetTransform(CutoutTransform transform)
    {
        if (Transform == transform) return;
        if (!IsTransforming && _sliderStart is null) Push();
        Transform = transform;
        Repaint();
        Changed?.Invoke();
    }
    public void SetCrop(PortraitCrop? crop)
    {
        if (crop == Crop || crop is { IsValid: false }) return;
        FinishTransform(true);
        Push();
        Crop = crop;
        Repaint();
        Changed?.Invoke();
    }
    public void SetMaskOptions(int baseMode, bool invert, float feather)
    {
        if (BaseMode == baseMode && Invert == invert && Feather == feather) return;
        if (_sliderStart is null) Push();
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
        if (Shapes[index].Locked) return;
        if (Shapes[index].Operation == op) return;
        Push();
        Shapes[index] = Shapes[index] with { Operation = op };
        MaskChanged();
    }
    public void RemoveShape(int index)
    {
        if (Shapes[index].Locked) return;
        Push();
        Shapes.RemoveAt(index);
        _active = _selectedAnchor = -1;
        MaskChanged();
    }
    public void ClearShapes()
    {
        if (Shapes.Count == 0 && !HasDraft) return;
        EndInput();
        var before = Capture();
        var keep = before.Shapes.Where(s => s.Locked).ToArray();
        if (keep.Length == Shapes.Count && !HasDraft) return;
        Push(before);
        Restore(before.ClearPaths() with { Shapes = keep });
    }
    public void ClosePath()
    {
        if (!CanClose) return;
        var op = Operation;
        if (op == PortraitMaskOperation.Add && CutoutGeometry.IsShapeMostlyInsideExistingAdd(_draft, Shapes.Where(s => !s.Hidden).ToArray()))
        {
            op = PortraitMaskOperation.Exclude;
            HoleDetected?.Invoke();
        }
        Push();
        Shapes.Add(new(op, true, _draft.ToArray()));
        _draft = [];
        _active = Shapes.Count - 1;
        _selectedAnchor = -1;
        MaskChanged();
    }

    public void DiscardDraft()
    {
        if (!HasDraft) return;
        var before = Capture();
        Push(before);
        Restore(before.DiscardOpenPath());
    }

    private CutoutEditState Capture() => new(Shapes.ToArray(), BaseMode, Invert, Feather, Transform,
        _draft, Operation, _active, _selectedAnchor, Crop) { Guides = _guides };
    private void Push(CutoutEditState? state = null) => _history.Push(state ?? Capture());
    private void Restore(CutoutEditState state)
    {
        Shapes.Clear();
        Shapes.AddRange(state.Shapes);
        BaseMode = state.Base;
        Invert = state.Invert;
        Feather = state.Feather;
        Crop = state.Crop;
        CropRatio = 0;
        Transform = state.Transform;
        _guides = state.Guides;
        _draft = state.Draft;
        Operation = state.Operation;
        _active = state.Active;
        _selectedAnchor = state.Selected;
        MaskChanged();
    }
    public void Undo()
    {
        EndSliderEdit();
        if (IsTransforming) { FinishTransform(false); return; }
        if (_history.Undo(Capture()) is { } state) Restore(state);
    }
    public void Redo()
    {
        EndSliderEdit();
        if (IsTransforming) return;
        if (_history.Redo(Capture()) is { } state) Restore(state);
    }
    private void PopDraft()
    {
        if (_draft.Count == 0) return;
        Push();
        _draft = _draft.RemoveAt(_draft.Count - 1);
        _selectedAnchor = -1;
        Changed?.Invoke();
        InvalidateVisual();
    }
    private void DeleteAnchor()
    {
        if (_selectedAnchor < 0 || !CanEditSelection) return;
        if (_active < 0)
        {
            if (_selectedAnchor >= _draft.Count) return;
            Push();
            _draft = _draft.RemoveAt(_selectedAnchor);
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
        SetTool(CutoutTool.Move);
        _transformBackup = Transform;
        Changed?.Invoke();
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

    private readonly WheelMotion _wheel = new();
    private bool _autoFit = true;
    private Size _viewport;
    public void FitViewport()
    {
        _wheel.Stop();
        if (IsCropping)
        {
            FitCrop();
            CameraUpdated();
            return;
        }
        _autoFit = true;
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
        if (finalSize.Width > 1 && finalSize.Height > 1 && finalSize != _viewport)
        {
            var previous = _viewport;
            _viewport = finalSize;
            if (previous.Width > 1 && previous.Height > 1)
            {
                double dx = (finalSize.Width - previous.Width) / 2, dy = (finalSize.Height - previous.Height) / 2;
                CamX += dx;
                CamY += dy;
                if (IsCropping) { _beforeCrop.X += dx; _beforeCrop.Y += dy; }
            }
            if (_autoFit && !IsCropping) _fit = true;
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || finalSize != _viewport) return;
                if (_fit) FitViewport();
                else CameraUpdated();
            });
        }
        return result;
    }

    private Point ToDoc(Point p) => new((p.X - CamX) / CamScale, (p.Y - CamY) / CamScale);
    private Point Screen(double x, double y) => new(CamX + x * CamScale, CamY + y * CamScale);
    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private void CameraUpdated() { _tileDirty = true; RequestDetail(); CameraChanged?.Invoke(); InvalidateVisual(); }
    private void Repaint() { _dirty = _tileDirty = true; InvalidateVisual(); }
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
        CutoutRaster.DrawSource(canvas, mip, rect, Rotation, FlipH, FlipV, Crop);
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
        if (_theme.Editor.InstrumentGrid is { } grid) ctx.FillRectangle(grid, view);
        if (Source is null) return;
        bool detail = WantsDetail || _compare || IsCropping || SpecialPreview;
        if (!detail) EnsureComposite();
        using var clip = ctx.PushClip(view);
        var stage = new Rect(CamX, CamY, docW * CamScale, docH * CamScale);
        ctx.DrawRectangle(Color.TryParse(Backdrop, out var bg) ? new SolidColorBrush(bg) : _theme.Checkerboard, null, stage, boxShadows: _theme.StudioShadow);
        if (detail) DrawDetail(ctx, view, stage);
        else if (_composite is not null) ctx.DrawImage(_composite, stage);
        if (_compare || SpecialPreview) return;
        if (IsCropping) { DrawCrop(ctx); return; }
        if (DefaultFrame is { } frame)
        {
            var bounds = new Rect(Screen(frame.Left, frame.Top), Screen(frame.Right, frame.Bottom));
            if (_theme.Editor.Keyline is { } edge) ctx.DrawRectangle(null, edge, bounds);
            ctx.DrawRectangle(null, new Pen(_theme.Editor.StudioGuide, 1, DashStyle.Dash), bounds);
        }
        using (ctx.PushTransform(Matrix.CreateScale(CamScale, CamScale) * Matrix.CreateTranslation(CamX, CamY)))
        {
            for (int i = 0; i < Shapes.Count; i++)
            {
                if (i == HoverShape)
                    ctx.DrawGeometry(null,new Pen(_theme.Editor.SnapHighlight, 3 / CamScale),_paths[i]);
                if (Shapes[i].Hidden) continue;
                var brush = _theme.Editor.Operations[(int)Shapes[i].Operation];
                bool active = i == _active;
                IBrush? fill = active && brush is ISolidColorBrush color ? new SolidColorBrush(color.Color, 0.1) : null;
                ctx.DrawGeometry(fill, new Pen(brush, (active ? 1.5 : 1) / CamScale, active ? null : DashStyle.Dash), _paths[i]);
            }
            if (_draft.Count > 0)
            {
                // Hover only highlights the closure target. The open path ends at its last anchor.
                if (!ReferenceEquals(_drawnDraft, _draft))
                {
                    _draftGeometry = Path(_draft, false);
                    _drawnDraft = _draft;
                }
                ctx.DrawGeometry(null, new Pen(_theme.Editor.Operations[(int)Operation], 1.5 / CamScale), _draftGeometry!);
            }
            else
            {
                _draftGeometry = null;
                _drawnDraft = null;
            }
        }

        if (_draft.Count > 0)
        {
            DrawAnchors(ctx, _draft, Operation, _active < 0 ? _selectedAnchor : -1,
                EditingPoints, showLast: Tool == CutoutTool.Pen);
            var first = Screen(_draft[0].X, _draft[0].Y);
            var brush = _theme.Editor.Operations[(int)Operation];
            ctx.DrawEllipse(brush, null, first, 3, 3);
            if (Tool == CutoutTool.Pen && CanClose && !EditingPoints && _pointDrag == null &&
                _hover is { } hover && Distance(first, Screen(hover.X, hover.Y)) <= 14 && LastHandleAt(hover) == null)
                ctx.DrawEllipse(null, new Pen(brush, 2), first, 8, 8);
        }
        if (EditingPoints && Editable(_active))
            DrawAnchors(ctx, Shapes[_active].Points, Shapes[_active].Operation, _selectedAnchor, true);
        if (IsTransforming) DrawTransform(ctx);
        if (ShowRulers) DrawRulers(ctx);
        foreach (var snap in _snaps) DrawGuide(ctx, snap, _theme.Editor.SnapHighlight);
    }

    private static StreamGeometry Path(IReadOnlyList<MaskAnchor> points, bool closed)
    {
        var path = new StreamGeometry();
        if (points.Count == 0) return path;
        using var context = path.Open();
        var first = points[0];
        var last = first;
        context.BeginFigure(new(first.X, first.Y), closed);
        for (int i = 1; i < points.Count; i++)
        {
            var next = points[i];
            context.CubicBezierTo(new(last.OutX, last.OutY), new(next.InX, next.InY), new(next.X, next.Y));
            last = next;
        }
        if (closed)
            context.CubicBezierTo(new(last.OutX, last.OutY), new(first.InX, first.InY), new(first.X, first.Y));
        context.EndFigure(closed);
        return path;
    }

    private void DrawAnchors(DrawingContext ctx, IReadOnlyList<MaskAnchor> points, PortraitMaskOperation operation,
        int selected, bool handles, bool showLast = false)
    {
        var pen = new Pen(_theme.Editor.Operations[(int)operation], 1.3);
        var handlePen = new Pen(_theme.Editor.AnchorHandle);
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var p = Screen(a.X, a.Y);
            if (handles || showLast && i == points.Count - 1)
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
        var pen = new Pen(_theme.Editor.StudioGuide, 1.2);
        for (int i = 0; i < Handles.Length; i++)
        {
            var a = BoxPoint(rect, Handles[i]);
            var b = BoxPoint(rect, Handles[(i + 1) % Handles.Length]);
            _theme.Editor.DrawLine(ctx, pen, Screen(a.X, a.Y), Screen(b.X, b.Y));
        }
        foreach (var handle in Handles)
        {
            var a = BoxPoint(rect, handle);
            var p = Screen(a.X, a.Y);
            ctx.DrawRectangle(_theme.Editor.HandleFill, _theme.Editor.HandleEdge ?? pen, new Rect(p.X - 4, p.Y - 4, 8, 8));
        }
        var center = Screen(rect.MidX, rect.MidY);
        _theme.Editor.DrawLine(ctx, pen, new(center.X - 6, center.Y), new(center.X + 6, center.Y));
        _theme.Editor.DrawLine(ctx, pen, new(center.X, center.Y - 6), new(center.X, center.Y + 6));
    }

    private void DrawGuide(DrawingContext ctx, (bool Vertical, double Position) guide, IBrush brush)
    {
        var pen = new Pen(brush, 1);
        if (guide.Vertical)
        {
            double x = Screen(guide.Position, 0).X;
            _theme.Editor.DrawLine(ctx, pen, new(x, Ruler), new(x, Bounds.Height));
        }
        else
        {
            double y = Screen(0, guide.Position).Y;
            _theme.Editor.DrawLine(ctx, pen, new(Ruler, y), new(Bounds.Width, y));
        }
    }

    private void DrawRulers(DrawingContext ctx)
    {
        if (!GuideOptions.Hidden)
            foreach (var guide in _guides) DrawGuide(ctx, (guide.Vertical, guide.Position), _theme.Editor.StudioGuide);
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
                    FlowDirection.LeftToRight, Typeface.Default, UiTypography.StudioRulerSize, _theme.Text);
                if (horizontal) ctx.DrawText(text, new(p + 2, 0));
                else
                {
                    using var rotate = ctx.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(0, p - 2));
                    ctx.DrawText(text, new(0, 0));
                }
            }
        }
    }

    private bool Nudge(Vector delta)
    {
        if (_pointer is not null || Source is null || Tool == CutoutTool.Hand) return false;
        if (Tool == CutoutTool.Move)
        {
            var zero = placement(new(Transform.Scale, 0, 0));
            var unit = placement(new(Transform.Scale, 100, 100));
            if (zero.MidX == unit.MidX || zero.MidY == unit.MidY) return false;
            SetTransform(Transform with
            {
                X = Transform.X + (float)(delta.X * 100 / (unit.MidX - zero.MidX)),
                Y = Transform.Y + (float)(delta.Y * 100 / (unit.MidY - zero.MidY))
            });
            return true;
        }
        if (_selectedAnchor < 0 || !CanEditSelection) return false;
        var point = _active < 0 ? _draft[_selectedAnchor] : Shapes[_active].Points[_selectedAnchor];
        float dx = (float)delta.X, dy = (float)delta.Y;
        Push();
        ReplacePoint(_active, _selectedAnchor, new(point.X + dx, point.Y + dy,
            point.InX + dx, point.InY + dy, point.OutX + dx, point.OutY + dy));
        InvalidateVisual();
        Changed?.Invoke();
        return true;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.None)
        {
            if (!_compare) { _compare = true; Repaint(); }
            return true;
        }
        if (_compare && !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return true;
        if (e.Key == Key.Escape && SpecialPreview)
        {
            EndInput(cancel: true);
            SetPreview(_editingPreview);
            return true;
        }
        if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.None) { ToggleCropFrame(); return true; }
        if (IsCropping && e.Key is Key.Enter or Key.Escape)
        {
            if (_pointer != null) EndInput(cancel: e.Key == Key.Escape);
            else ToggleCropFrame();
            return true;
        }
        if ((SpecialPreview || IsCropping) && e.Key is Key.Delete or Key.Back or Key.Enter) return true;
        var delta = CanvasInput.Nudge(e);
        if (delta != default && (SpecialPreview || IsCropping)) return true;
        if (delta != default) return Nudge(delta);
        if (e.Key == Key.Escape && (_guideDrag >= 0 || _pointDrag.HasValue || (_transformHandle.HasValue && !IsTransforming) || _pan))
        {
            EndInput(cancel: true);
            return true;
        }
        if (_pointer is not null && e.Key is Key.V or Key.P or Key.A or Key.H or Key.T
            or Key.Enter or Key.Escape or Key.Z or Key.Y or Key.Delete or Key.Back)
            EndInput();
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key is Key.LeftCtrl or Key.RightCtrl) { _control = true; InvalidateVisual(); }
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
                else DiscardDraft();
                break;
            case Key.Delete:
            case Key.Back:
                if (IsCropping || IsTransforming || !CanEditSelection) return false;
                DeleteAnchor();
                break;
            case Key.Space: _space = true; UpdateCursor(); break;
            case Key.LeftAlt:
            case Key.RightAlt: _alt = true; InvalidateVisual(); break;
            default: return false;
        }
        return true;
    }

    public bool HandleKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Q) { _compare = false; Repaint(); return true; }
        if (e.Key == Key.Space) { _space = false; UpdateCursor(); return true; }
        if (e.Key == Key.T) { _transformKeyDown = false; return true; }
        if (e.Key is Key.LeftCtrl or Key.RightCtrl) { _control = false; InvalidateVisual(); return false; }
        if (e.Key is not (Key.LeftAlt or Key.RightAlt)) return false;
        _alt = false;
        InvalidateVisual();
        return true;
    }

    public void Deactivate()
    {
        _wheel.Stop();
        EndSliderEdit();
        if (_compare) { _compare = false; Repaint(); }
        _space = _alt = _control = _transformKeyDown = false;
        EndInput(cancel: true);
        UpdateCursor();
        InvalidateVisual();
    }

    private void UpdateCursor() => Cursor = new Cursor(_space || _pan ? StandardCursorType.Hand :
        SpecialPreview && Preview == CutoutPreview.Split ? StandardCursorType.SizeWestEast :
        IsCropping ? StandardCursorType.Cross : SpecialPreview || Tool == CutoutTool.Hand ? StandardCursorType.Hand :
        Tool == CutoutTool.Move ? StandardCursorType.SizeAll : StandardCursorType.Cross);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Source is null || e.Handled || _disposed) return;
        e.Handled = true;
        if (_pointer != null || e.Delta == default) return;
        var p = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var scale = _wheel.CanvasScale(CamScale, e.Delta.Y, .04, 32, factor: 1.18);
            if (scale == CamScale) return;
            var anchor = ToDoc(p);
            CamScale = scale;
            MoveTo(new Vector(p.X - anchor.X * scale, p.Y - anchor.Y * scale));
        }
        else
        {
            var delta = e.Delta;
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
                delta = new Vector(delta.X == 0 ? delta.Y : delta.X, 0);
            _wheel.Move(this, new Vector(CamX, CamY), delta * 48, (pos, _) => MoveTo(pos), WheelMotion.Direct(e));
        }

        void MoveTo(Vector pos)
        {
            _fit = _autoFit = false;
            CamX = pos.X;
            CamY = pos.Y;
            if (IsPointerOver) _hover = ToDoc(p);
            CameraUpdated();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Source is null || _pointer is not null) return;
        var position = e.GetPosition(this);
        var input = e.GetCurrentPoint(this).Properties;
        _alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        _control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (_compare) return;
        if (input.IsRightButtonPressed)
        {
            if (!IsCropping && !SpecialPreview && Tool == CutoutTool.Pen && HasDraft && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                PopDraft();
            else MenuRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (!input.IsLeftButtonPressed && !input.IsMiddleButtonPressed) return;
        Focus();
        _press = ToDoc(position);
        _hover = _press;
        if (input.IsMiddleButtonPressed || _space || SpecialPreview && Preview == CutoutPreview.Mask)
            BeginPan(position);
        else if (SpecialPreview && Preview == CutoutPreview.Split)
        {
            _splitting = true;
            MoveDivider(position);
        }
        else if (IsCropping)
        {
            var p = InSource(_press);
            var b = Crop ?? Whole;
            if (e.ClickCount == 2 && p.X >= b.Left && p.X <= b.Right && p.Y >= b.Top && p.Y <= b.Bottom)
            {
                ToggleCropFrame();
                e.Handled = true;
                return;
            }
            if (!BeginCrop(position)) return;
        }
        else if (Tool == CutoutTool.Hand) BeginPan(position);
        else if (ShowRulers && !GuideOptions.Locked && !e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && !PriorityTarget(_press) && TryGuide(position, e.ClickCount))
        {
            if (_guideDrag < 0) { e.Handled = true; return; }
        }
        else if (IsTransforming)
        {
            if (!BeginTransformDrag(_press)) return;
        }
        else if (Tool == CutoutTool.Move)
        {
            _gestureBackup = Capture();
            _transformStart = Transform;
            _transformHandle = default(Point);
        }
        else if (EditingPoints)
        {
            if (!BeginPointEdit(_press, e.ClickCount)) { e.Handled = true; return; }
            _retractOnClick = Tool == CutoutTool.Pen && _alt && !_control &&
                _pointDrag is { Shape: -1, Part: 0 } hit && hit.Anchor == _draft.Count - 1;
        }
        else if (Tool == CutoutTool.Pen && LastHandleAt(_press) is { } handle)
        {
            BeginPointDrag(-1, handle, _draft[handle.Index]);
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
            _gestureBackup = Capture();
            float x = (float)_press.X, y = (float)_press.Y;
            var anchor = new MaskAnchor(x, y, x, y, x, y);
            _draft = _draft.Add(anchor);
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
        int hit = GuideOptions.Hidden ? -1 : _guides.FindLastIndex(g => g.Vertical
            ? Math.Abs(Screen(g.Position, 0).X - screen.X) <= 5
            : Math.Abs(Screen(0, g.Position).Y - screen.Y) <= 5);
        bool fromRuler = screen.X < Ruler || screen.Y < Ruler;
        if (!fromRuler && hit < 0) return false;
        if (screen.X < Ruler && screen.Y < Ruler) return true;
        FinishTransform(true);
        if (!fromRuler && clickCount > 1)
        {
            Push();
            _guides = _guides.RemoveAt(hit);
            Changed?.Invoke();
            InvalidateVisual();
            return true;
        }
        _gestureBackup = Capture();
        if (fromRuler)
        {
            bool vertical = screen.X < Ruler;
            _guides = _guides.Add(new(vertical, vertical ? _press.X : _press.Y));
            hit = _guides.Count - 1;
        }
        _guideDrag = hit;
        return true;
    }

    private (int Index, int Part)? LastHandleAt(Point pt)
    {
        if (!HasDraft || CanClose && Distance(pt, new(_draft[0].X, _draft[0].Y)) <= 7 / CamScale) return null;
        var hit = HitPoints(_draft, pt, start: _draft.Count - 1);
        return hit is { Part: 1 or 2 } ? hit : null;
    }

    private void BeginPointDrag(int shape, (int Index, int Part) hit, MaskAnchor original)
    {
        _active = shape;
        _selectedAnchor = hit.Index;
        _pointDrag = (shape, hit.Index, hit.Part, original);
        _gestureBackup = Capture();
        Changed?.Invoke();
    }

    private bool BeginPointEdit(Point pt, int clickCount)
    {
        if (HitPoints(_draft, pt) is { } draft) return SelectPoint(-1, draft);
        if (_active >= 0 && Editable(_active) && HitPoints(Shapes[_active].Points, pt) is { } active)
            return SelectPoint(_active, active);
        if (Tool == CutoutTool.Select || _control)
        {
            for (int i = Shapes.Count - 1; i >= 0; i--)
            {
                if (!Editable(i)) continue;
                if (HitPoints(Shapes[i].Points, pt, false) is { } anchor) return SelectPoint(i, anchor);
                if (Tool == CutoutTool.Select && _paths[i].StrokeContains(new Pen(Brushes.White, 14 / CamScale), pt))
                {
                    SelectShape(i);
                    return false;
                }
            }
            if (Tool == CutoutTool.Select) SelectShape(-1);
        }
        return false;

        bool SelectPoint(int shape, (int Index, int Part) hit)
        {
            var points = shape < 0 ? _draft : Shapes[shape].Points;
            if (clickCount > 1 && hit.Part == 0 && Tool == CutoutTool.Select)
            {
                _active = shape;
                _selectedAnchor = hit.Index;
                Push();
                ReplacePoint(shape, hit.Index, CutoutGeometry.ToggleAnchorSmooth(points, hit.Index));
                Changed?.Invoke();
                InvalidateVisual();
                return false;
            }
            BeginPointDrag(shape, hit, points[hit.Index]);
            return true;
        }
    }

    private (int Index, int Part)? HitPoints(IReadOnlyList<MaskAnchor> points, Point pt, bool handles = true, int start = 0)
    {
        double best = 7 / CamScale;
        (int, int)? hit = null;
        for (int i = start; i < points.Count; i++)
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
        _control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (_splitting) { MoveDivider(p); return; }
        if (_pan)
        {
            _fit = _autoFit = false;
            CamX = _cameraStart.X + p.X - _press.X;
            CamY = _cameraStart.Y + p.Y - _press.Y;
            _hover = ToDoc(p);
            CameraUpdated();
        }
        else if (_cropHandle is { } grip) DragCrop(doc, grip);
        else if (_guideDrag >= 0)
        {
            var guide = _guides[_guideDrag];
            _guides = _guides.SetItem(_guideDrag, new(guide.Vertical, guide.Vertical ? doc.X : doc.Y));
        }
        else if (_transformHandle is { } handle) DragTransform(doc, handle, e.KeyModifiers.HasFlag(KeyModifiers.Control));
        else if (_pointDrag is { } drag)
        {
            // Small pointer jitter must not turn an intended corner or Alt-click into a drag.
            if (_retractOnClick || drag.Part == 3 && _draft[drag.Anchor] == drag.Original)
            {
                if (Distance(doc, _press) * CamScale < PenDragThreshold) return;
                _retractOnClick = false;
            }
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
            _draft = _draft.SetItem(anchorIndex, anchor);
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

    private void DragTransform(Point pt, Point handle, bool bypass)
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
            cx += Snap(true, bypass, cx, corners.Min(p => p.X) + delta.X, corners.Max(p => p.X) + delta.X);
            cy += Snap(false, bypass, cy, corners.Min(p => p.Y) + delta.Y, corners.Max(p => p.Y) + delta.Y);
        }
        else
        {
            var origin = _alt ? new Point(cx, cy) : BoxPoint(rect, new(-handle.X, -handle.Y));
            var grip = BoxPoint(rect, handle);
            double vx = grip.X - origin.X, vy = grip.Y - origin.Y;
            double factor = 1 + (delta.X * vx + delta.Y * vy) / (vx * vx + vy * vy);
            var x = Snapping.Find(true, docW, CamScale, ShowRulers && !GuideOptions.Hidden, _guides, bypass, origin.X + factor * vx);
            var y = Snapping.Find(false, docH, CamScale, ShowRulers && !GuideOptions.Hidden, _guides, bypass, origin.Y + factor * vy);
            var snap = CanvasSnapSettings.Scale(factor, CutoutTransform.MinScale / scale, CutoutTransform.MaxScale / scale,
                vx, vy, CamScale, CamScale, x, y);
            factor = snap.Factor;
            if (snap.Vertical is { } vertical) _snaps.Add((true, vertical));
            if (snap.Horizontal is { } horizontal) _snaps.Add((false, horizontal));
            scale = Math.Clamp((float)(scale * factor), CutoutTransform.MinScale, CutoutTransform.MaxScale);
            factor = scale / _transformStart.Scale;
            _snaps.RemoveAll(s => Math.Abs(s.Position - (s.Vertical ? origin.X + factor * vx : origin.Y + factor * vy)) > 0.01);
            cx = origin.X + (cx - origin.X) * factor;
            cy = origin.Y + (cy - origin.Y) * factor;
        }

        var zero = placement(new(scale, 0, 0));
        var unit = placement(new(scale, 100, 100));
        if (unit.MidX == zero.MidX || unit.MidY == zero.MidY) return;
        var next = new CutoutTransform(scale, (float)((cx - zero.MidX) * 100 / (unit.MidX - zero.MidX)),
            (float)((cy - zero.MidY) * 100 / (unit.MidY - zero.MidY)));
        if (next == Transform) return;
        Transform = next;
        Repaint();
    }

    private double Snap(bool vertical, bool bypass, params double[] values)
    {
        var match = Snapping.Find(vertical, vertical ? docW : docH, CamScale, ShowRulers && !GuideOptions.Hidden, _guides, bypass, values);
        if (match.Target is { } position) _snaps.Add((vertical, position));
        return match.Delta;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer) return;
        if (_retractOnClick && _pointDrag is { } drag && Distance(ToDoc(e.GetPosition(this)), _press) * CamScale < PenDragThreshold)
        {
            // Only retract the outgoing tangent. The segment leading into this point stays intact.
            var a = drag.Original;
            ReplacePoint(-1, drag.Anchor, a with { OutX = a.X, OutY = a.Y });
        }
        if (_guideDrag >= 0)
        {
            var p = e.GetPosition(this);
            if (p.X < Ruler || p.Y < Ruler || !new Rect(Bounds.Size).Contains(p))
                _guides = _guides.RemoveAt(_guideDrag);
        }
        EndInput();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer) EndInput(cancel: true);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_pointer is null) { _hover = null; InvalidateVisual(); }
    }

    private void EndInput(bool cancel = false)
    {
        _splitting = false;
        var pointer = _pointer;
        _pointer = null;
        if (cancel && _pan)
        {
            CamX = _cameraStart.X;
            CamY = _cameraStart.Y;
            CameraUpdated();
        }
        if (_gestureBackup is { } backup)
        {
            if (_cropHandle.HasValue)
            {
                if (cancel) { Crop = backup.Crop; Repaint(); }
                else if (Crop != backup.Crop) Push(backup);
            }
            else if (_guideDrag >= 0)
            {
                if (cancel || backup.Guides.SequenceEqual(_guides)) _guides = backup.Guides;
                else Push(backup);
            }
            else if (_transformHandle.HasValue && backup.Transform != Transform)
            {
                if (cancel) { Transform = backup.Transform; Repaint(); }
                else Push(backup);
            }
            else if (_pointDrag is { } drag)
            {
                if (cancel) Restore(backup);
                else if (drag.Part == 3 || (drag.Shape < 0
                    ? backup.Draft[drag.Anchor] != _draft[drag.Anchor]
                    : !ReferenceEquals(backup.Shapes[drag.Shape], Shapes[drag.Shape]))) Push(backup);
            }
        }
        _gestureBackup = null;
        _pointDrag = null;
        _retractOnClick = false;
        _transformHandle = null;
        _guideDrag = -1;
        _snaps.Clear();
        _cropHandle = null;
        _pan = false;
        pointer?.Capture(null);
        UpdateCursor();
        InvalidateVisual();
        Changed?.Invoke();
    }

    private bool _disposed;
    public void Dispose()
    {
        _wheel.Stop();
        _disposed = true;
        ReleaseDetail();
        _loadOriginal = null;
        foreach (var mip in _mips) mip.Dispose();
        _mips.Clear();
        _miniature?.Dispose();
        _miniature = null;
        _alpha?.Dispose();
        _composite?.Dispose();
        ReferenceUnderlay?.Dispose();
        ReferenceOverlay?.Dispose();
        _alpha = null;
        _composite = null;
        ReferenceUnderlay = ReferenceOverlay = null;
    }
}
