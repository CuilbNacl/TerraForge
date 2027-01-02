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

internal sealed partial class CutoutCanvasControl
{
    private WriteableBitmap? _originalTile, _miniature;
    private double _split = .5;
    private bool _splitting;
    internal event Action? MenuRequested;
    internal int HoverShape { get; private set; } = -1;
    internal double CropRatio { get; private set; }
    private bool SpecialPreview => !_compare && !IsCropping && Preview is CutoutPreview.Split or CutoutPreview.Mask;

    internal void SetCropRatio(double ratio)
    {
        if (!IsCropping || _pointer != null) return;
        CropRatio = ratio;
        if (ratio > 0) SetCrop(CropAspect.Constrain(Crop, NaturalWidth, NaturalHeight, ratio));
        Focus();
    }

    private void MoveDivider(Point point)
    {
        var area = new Rect(CamX, CamY, docW * CamScale, docH * CamScale).Intersect(new Rect(Bounds.Size));
        if (area.Width < 1) return;
        _split = Math.Clamp((point.X - area.X) / area.Width, 0, 1);
        InvalidateVisual();
    }

    internal void Highlight(int index)
    {
        HoverShape = index;
        InvalidateVisual();
    }

    internal Geometry ShapeGeometry(int index) => _paths[index];

    internal void Locate(int index)
    {
        if ((uint)index >= (uint)_paths.Count || EditingGesture) return;
        SelectShape(index);
        var box = _paths[index].Bounds;
        CamScale = Math.Clamp(Math.Min(Bounds.Width / Math.Max(1, box.Width),
            Bounds.Height / Math.Max(1, box.Height)) * .76, .04, 32);
        CenterOn(box.Center);
        Focus();
    }

    private void CenterOn(Point point)
    {
        _wheel.Stop();
        _autoFit = _fit = false;
        CamX = Bounds.Width / 2 - point.X * CamScale;
        CamY = Bounds.Height / 2 - point.Y * CamScale;
        CameraUpdated();
    }

    internal IImage? Miniature()
    {
        if (_miniature != null || Source == null) return _miniature;
        var image = _mips[^1];
        double scale = Math.Min(1, 256d / Math.Max(image.Width,image.Height));
        int w = Math.Max(1,(int)Math.Round(image.Width * scale)), h = Math.Max(1,(int)Math.Round(image.Height * scale));
        _miniature = new(new PixelSize(w,h), new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = _miniature.Lock();
        using var surface = SKSurface.Create(new SKImageInfo(w,h,SKColorType.Bgra8888,SKAlphaType.Premul),
            buffer.Address,buffer.RowBytes);
        surface.Canvas.Clear(SKColors.Transparent);
        CutoutRaster.DrawSource(surface.Canvas,image,SKRect.Create(w,h),0,false,false);
        surface.Canvas.Flush();
        return _miniature;
    }

    internal bool NeedsMap => Source != null && !IsCropping && Bounds.Width > 260 && Bounds.Height > 200 &&
        (docW * CamScale > Bounds.Width * 1.1 || docH * CamScale > Bounds.Height * 1.1);
    private Size DocumentSize => new(docW,docH);

    internal sealed class StudioMap : Control
    {
        private readonly CutoutCanvasControl _owner;
        private IPointer? _drag;
        private Rect _map;
        public StudioMap(CutoutCanvasControl owner)
        {
            _owner = owner;
            Width = 126;
            Height = 104;
            Cursor = new Cursor(StandardCursorType.Hand);
            PointerPressed += (_,e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _drag != null) return;
                _drag = e.Pointer;
                e.Pointer.Capture(this);
                Pan(e.GetPosition(this));
                e.Handled = true;
            };
            PointerMoved += (_,e) => { if (_drag == e.Pointer) Pan(e.GetPosition(this)); };
            PointerReleased += (_,e) => { if (_drag == e.Pointer) e.Pointer.Capture(null); };
            PointerCaptureLost += (_,_) => _drag = null;
        }

        private void Pan(Point p)
        {
            if (_map.Width <= 0 || _map.Height <= 0 || _owner.EditingGesture) return;
            var size = _owner.DocumentSize;
            _owner.CenterOn(new(Math.Clamp((p.X-_map.X)/_map.Width,0,1)*size.Width,
                Math.Clamp((p.Y-_map.Y)/_map.Height,0,1)*size.Height));
        }

        public override void Render(DrawingContext ctx)
        {
            var c = _owner;
            if (c.Miniature() is not { } image) return;
            var size = c.DocumentSize;
            double z = Math.Min((Bounds.Width-8)/size.Width,(Bounds.Height-8)/size.Height);
            if (z <= 0) return;
            _map = new((Bounds.Width-size.Width*z)/2,(Bounds.Height-size.Height*z)/2,size.Width*z,size.Height*z);
            ctx.FillRectangle(c._theme.Panel,new Rect(Bounds.Size));
            ctx.FillRectangle(c._theme.Checkerboard,_map);
            using var clip = ctx.PushClip(_map);
            var src = c.SourceRect;
            var center = _map.TopLeft + new Vector(src.MidX*z, src.MidY*z);
            using (ctx.PushTransform(Matrix.CreateScale(c.FlipH ? -1 : 1,c.FlipV ? -1 : 1)
                * Matrix.CreateRotation(c.Rotation * Math.PI / 180) * Matrix.CreateTranslation(center.X,center.Y)))
            {
                var r = new Rect(-src.Width*z/2,-src.Height*z/2,src.Width*z,src.Height*z);
                var crop = c.Crop ?? Whole;
                using var cropClip = ctx.PushClip(new Rect(r.X+r.Width*crop.Left,r.Y+r.Height*crop.Top,
                    r.Width*(crop.Right-crop.Left),r.Height*(crop.Bottom-crop.Top)));
                ctx.DrawImage(image,r);
            }
            using (ctx.PushTransform(Matrix.CreateScale(z,z)*Matrix.CreateTranslation(_map.X,_map.Y)))
                for (int i=0;i<c.Shapes.Count;i++)
                    if (!c.Shapes[i].Hidden) ctx.DrawGeometry(null,new Pen(c._theme.Editor.SnapHighlight,.8/z),c._paths[i]);
            var visible = new Rect(_map.TopLeft - new Vector(c.CamX,c.CamY)*(z/c.CamScale),
                c.Bounds.Size*(z/c.CamScale)).Intersect(_map);
            if (visible.Width > 0 && visible.Height > 0)
            {
                if (c._theme.Editor.Keyline is { } edge) ctx.DrawRectangle(null, edge, visible);
                ctx.DrawRectangle(c._theme.Editor.StudioNavigatorFill,new Pen(c._theme.Editor.StudioGuide,1.5),visible);
            }
        }
    }
}
