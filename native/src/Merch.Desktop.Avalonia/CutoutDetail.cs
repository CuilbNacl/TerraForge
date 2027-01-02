using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Merch.Core;
using Merch.Rendering;
using SkiaSharp;

namespace Merch.Desktop.Avalonia;

internal sealed partial class CutoutCanvasControl
{
    private bool _compare, _tileDirty = true;
    private WriteableBitmap? _tile;
    private SKBitmap? _full;
    // Switching canvases must not overlap two full-size source decodes.
    private static readonly SemaphoreSlim DetailSlot = new(1, 1);
    private bool _decoding;
    private int _generation;
    private Func<SKBitmap>? _loadOriginal;
    public event Action<Exception>? DetailFailed;
    public bool HighResolution => _full != null || Source?.Width == NaturalWidth;
    public bool IsCropping { get; private set; }
    private Point? _cropHandle;
    private bool _fitBeforeCrop;
    private (double X, double Y, double Scale) _beforeCrop;
    private static readonly PortraitCrop Whole = new(0,0,1,1);
    private double ScreenScale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
    private bool WantsDetail => CamScale * ScreenScale > Math.Min(1, 1600.0 / Math.Max(docW, docH)) + .001
        || (Source != null && ShowSourcePixels(SourceRect));

    // A small image can already be magnified even when the document fits on screen.
    // Measure both axes of the placed original, never the downsampled proxy.
    private bool ShowSourcePixels(SKRect rect) => HighResolution &&
        CamScale * ScreenScale * Math.Min(rect.Width / NaturalWidth, rect.Height / NaturalHeight) >= 4;

    public void ConfigureDetail(Func<SKBitmap> loader)
    {
        ReleaseDetail();
        _loadOriginal = loader;
        RequestDetail();
    }
    internal void ReleaseDetail()
    {
        _generation++;
        _loadOriginal = null;
        ReleaseDetailPixels();
    }
    private void ReleaseDetailPixels()
    {
        _originalTile?.Dispose();
        _originalTile = null;
        _full?.Dispose();
        _full = null;
        _tile?.Dispose();
        _tile = null;
        _tileDirty = true;
    }
    private async void RequestDetail()
    {
        if (!WantsDetail) { ReleaseDetailPixels(); return; }
        if (Source == null || HighResolution || _decoding || _loadOriginal == null) return;
        int generation = _generation;
        _decoding = true;
        await DetailSlot.WaitAsync();
        try
        {
            if (_generation != generation || !WantsDetail || _loadOriginal is not { } load) return;
            var bitmap = await Task.Run(load);
            if (_generation != generation || !WantsDetail) { bitmap.Dispose(); return; }
            _full = bitmap;
            _tileDirty = true;
            InvalidateVisual();
            CameraChanged?.Invoke();
        }
        catch (Exception ex) { if (_generation == generation && WantsDetail) DetailFailed?.Invoke(ex); }
        finally
        {
            DetailSlot.Release();
            _decoding = false;
            // Only a new source needs a follow-up. Zoom changes share the in-flight result.
            if (_generation != generation && _loadOriginal != null) RequestDetail();
        }
    }

    // Only rasterize visible pixels, with a feather margin at viewport edges.
    private void DrawDetail(DrawingContext ctx, Rect view, Rect stage)
    {
        var area = IsCropping ? view : stage.Intersect(view);
        if (area.Width < 1 || area.Height < 1 || Source == null) return;
        var rect = SourceRect;
        bool pixels = !(SpecialPreview && Preview == CutoutPreview.Mask) && ShowSourcePixels(rect);
        double density = Math.Min(ScreenScale, 3072 / Math.Max(area.Width, area.Height));
        float z = (float)(CamScale * density);
        int pad = IsCropping || _compare || !HasMask ? 0 : (int)Math.Min(200, Math.Ceiling(Feather * z * 3));
        int w = (int)Math.Ceiling(area.Width * density) + 2 * pad, h = (int)Math.Ceiling(area.Height * density) + 2 * pad;
        float ox = (float)((CamX - area.X) * density + pad), oy = (float)((CamY - area.Y) * density + pad);
        if (_tile?.PixelSize != new PixelSize(w,h))
        {
            _tile?.Dispose();
            _tile = new(new PixelSize(w,h), new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            _tileDirty = true;
        }
        if (_tileDirty)
        {
            using var fb = _tile.Lock();
            using var surface = SKSurface.Create(new SKImageInfo(w,h,SKColorType.Bgra8888,SKAlphaType.Premul),fb.Address,fb.RowBytes);
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            var doc = SKRect.Create(ox, oy, docW*z, docH*z);
            bool maskOnly = SpecialPreview && Preview == CutoutPreview.Mask;
            bool split = SpecialPreview && Preview == CutoutPreview.Split;
            bool refOn = ReferenceEnabled && !IsCropping && !_compare && !SpecialPreview;
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(ReferenceOpacity*255)) };
            if (refOn && ReferenceUnderlay != null) c.DrawImage(ReferenceUnderlay,doc,paint);
            bool mask = HasMask && Preview != CutoutPreview.Background && !_compare && !IsCropping;
            if (split)
            {
                if (_originalTile?.PixelSize != new PixelSize(w,h))
                {
                    _originalTile?.Dispose();
                    _originalTile = new(new PixelSize(w,h), new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                }
                using var raw = _originalTile.Lock();
                using var image = SKSurface.Create(new SKImageInfo(w,h,SKColorType.Bgra8888,SKAlphaType.Premul),raw.Address,raw.RowBytes);
                image.Canvas.Clear(SKColors.Transparent);
                DrawPortrait(image.Canvas, null);
                image.Canvas.Flush();
            }
            if (maskOnly) c.Clear(SKColors.Black);
            if (mask && Preview != CutoutPreview.Overlay) c.SaveLayer();
            if (maskOnly) c.Clear(SKColors.White);
            else DrawPortrait(c, _compare || IsCropping ? null : Crop);

            void DrawPortrait(SKCanvas destination, PortraitCrop? crop)
            {
                destination.Save();
                destination.Translate(ox,oy);
                destination.Scale(z);
                CutoutRaster.DrawSource(destination, _full ?? Source, rect, Rotation, FlipH, FlipV, crop,
                    pixels ? SKFilterMode.Nearest : SKFilterMode.Linear);
                destination.Restore();
            }
            if (mask)
            {
                using var alpha = CutoutRaster.BuildMask(w,h,z,z,Mask,DefaultFrame,ox,oy);
                if (Preview == CutoutPreview.Overlay) { c.SaveLayer(); c.Clear(new SKColor(239,68,68,92)); }
                using var clip = new SKPaint { BlendMode = Preview == CutoutPreview.Overlay ? SKBlendMode.DstOut : SKBlendMode.DstIn };
                c.DrawBitmap(alpha,0,0,clip);
                c.Restore();
            }
            if (refOn && ReferenceOverlay != null) c.DrawImage(ReferenceOverlay,doc,paint);
            c.Flush();
            _tileDirty = false;
        }
        using var clipArea = ctx.PushClip(area);
        var dest = new Rect(area.X - pad/density,area.Y - pad/density,w/density,h/density);
        // Avoid blending the tile a second time at fractional offsets or display scales.
        void DrawTile(WriteableBitmap tile)
        {
            if (!pixels) { ctx.DrawImage(tile, dest); return; }
            using var options = ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None });
            ctx.DrawImage(tile, dest);
        }
        if (SpecialPreview && Preview == CutoutPreview.Split && _originalTile != null)
        {
            double x = area.X + area.Width * _split;
            using (ctx.PushClip(new Rect(area.X,area.Y,x-area.X,area.Height))) DrawTile(_originalTile);
            using (ctx.PushClip(new Rect(x,area.Y,area.Right-x,area.Height))) DrawTile(_tile);
            var knob = new Point(x,area.Center.Y);
            ctx.DrawLine(new Pen(Brushes.Black,3),new(x,area.Y),new(x,area.Bottom));
            ctx.DrawLine(new Pen(Brushes.White,1.5),new(x,area.Y),new(x,area.Bottom));
            ctx.DrawEllipse(_theme.Signal,new Pen(Brushes.White,1.5),knob,12,12);
            foreach (int sign in new[]{-1,1})
                foreach (int up in new[]{-1,1})
                    ctx.DrawLine(new Pen(_theme.AccentInk,1.6),knob + new Vector(sign*7,0),knob + new Vector(sign*3,up*4));
        }
        else DrawTile(_tile);
    }

    public void ZoomTo(double scale)
    {
        if (!double.IsFinite(scale) || Source == null) return;
        _wheel.Stop();
        var center = new Point(Bounds.Width/2,Bounds.Height/2);
        _fit = _autoFit = false;
        var anchor = ToDoc(center);
        CamScale = Math.Clamp(scale,.04,32);
        CamX = center.X - anchor.X*CamScale;
        CamY = center.Y - anchor.Y*CamScale;
        CameraUpdated();
    }
    private void FitCrop()
    {
        var r = SourceRect;
        var corners = Handles.Select(h=>BoxPoint(r,h)).ToArray();
        CamScale = Math.Clamp(Math.Min((Bounds.Width-78)/(corners.Max(p=>p.X)-corners.Min(p=>p.X)),
            (Bounds.Height-78)/(corners.Max(p=>p.Y)-corners.Min(p=>p.Y))),.001,32);
        CamX = Bounds.Width/2 - r.MidX*CamScale;
        CamY = Bounds.Height/2 - r.MidY*CamScale;
    }

    public void ToggleCropFrame()
    {
        _wheel.Stop();
        if (_pointer != null || Source == null) return;
        if (!IsCropping)
        {
            if (Inspecting) SetPreview(_editingPreview);
            FinishTransform(true);
            _fitBeforeCrop = _autoFit;
            _fit = _autoFit = false;
            _beforeCrop = (CamX,CamY,CamScale);
            FitCrop();
        }
        else
        {
            (CamX,CamY,CamScale) = _beforeCrop;
        }
        IsCropping = !IsCropping;
        if (!IsCropping && _fitBeforeCrop) FitViewport();
        CropRatio = 0;
        UpdateCursor();
        CameraUpdated();
        Changed?.Invoke();
        Focus();
    }
    private Point CropPoint(Point handle)
    {
        var b = Crop ?? Whole;
        double x = b.Left+b.Right-1+handle.X*(b.Right-b.Left);
        double y = b.Top+b.Bottom-1+handle.Y*(b.Bottom-b.Top);
        var pt = BoxPoint(SourceRect, new(FlipH ? -x : x, FlipV ? -y : y));
        return Screen(pt.X,pt.Y);
    }
    private Point InSource(Point doc)
    {
        var r = SourceRect;
        var v = Rotate(new(doc.X-r.MidX,doc.Y-r.MidY),inverse:true);
        return new(.5 + (FlipH ? -v.X : v.X)/r.Width,.5 + (FlipV ? -v.Y : v.Y)/r.Height);
    }
    private bool BeginCrop(Point screen)
    {
        var grip = Handles.MinBy(h=>Distance(CropPoint(h),screen));
        if (Distance(CropPoint(grip),screen) > 10)
        {
            var p = InSource(_press);
            var b = Crop ?? Whole;
            if (p.X < b.Left || p.Y < b.Top || p.X > b.Right || p.Y > b.Bottom) return false;
            grip = default;
        }
        _gestureBackup = Capture();
        _cropHandle = grip;
        return true;
    }
    private void DragCrop(Point doc, Point grip)
    {
        var b = _gestureBackup!.Crop ?? Whole;
        var d = InSource(doc)-InSource(_press);
        if (grip != default && CropRatio > 0)
        {
            Crop = CropAspect.Constrain(b,NaturalWidth,NaturalHeight,CropRatio,(int)grip.X,(int)grip.Y,d.X,d.Y);
            Repaint();
            return;
        }
        var (x,r) = CropAxis(b.Left,b.Right,d.X,grip.X,NaturalWidth,grip==default);
        var (y,bottom) = CropAxis(b.Top,b.Bottom,d.Y,grip.Y,NaturalHeight,grip==default);
        Crop = PortraitCrop.FromPixels(x,y,r,bottom,NaturalWidth,NaturalHeight);
        Repaint();
    }
    internal static (int,int) CropAxis(double start, double end, double delta, double grip, int size, bool translate)
    {
        int lo = Math.Clamp((int)Math.Round(start*size),0,size-1);
        int hi = Math.Clamp((int)Math.Round(end*size),lo+1,size);
        int offset = (int)Math.Round(delta*size);
        if (translate) { offset = Math.Clamp(offset,-lo,size-hi); return (lo+offset,hi+offset); }
        if (grip < 0) lo = Math.Clamp(lo+offset,0,hi-1);
        if (grip > 0) hi = Math.Clamp(hi+offset,lo+1,size);
        return (lo,hi);
    }
    private void DrawCrop(DrawingContext ctx)
    {
        var shade = new StreamGeometry();
        using (var path = shade.Open())
        {
            path.SetFillRule(FillRule.EvenOdd);
            var outer = new Rect(Bounds.Size);
            path.BeginFigure(outer.TopLeft,true);
            path.LineTo(outer.TopRight);
            path.LineTo(outer.BottomRight);
            path.LineTo(outer.BottomLeft);
            path.EndFigure(true);
            path.BeginFigure(CropPoint(new(-1,-1)),true);
            path.LineTo(CropPoint(new(1,-1)));
            path.LineTo(CropPoint(new(1,1)));
            path.LineTo(CropPoint(new(-1,1)));
            path.EndFigure(true);
        }
        ctx.DrawGeometry(_theme.Editor.CropShade, null, shade);
        foreach (double at in new[] { -1d/3, 1d/3 })
        {
            void Guide(Point a, Point b)
            {
                ctx.DrawLine(new Pen(_theme.Editor.CropShadow,2),CropPoint(a),CropPoint(b));
                ctx.DrawLine(new Pen(_theme.Editor.CropLine),CropPoint(a),CropPoint(b));
            }
            Guide(new(at,-1),new(at,1));
            Guide(new(-1,at),new(1,at));
        }
        var pen = new Pen(_theme.Editor.SnapHighlight,1.5);
        for (int i=0; i<Handles.Length; i++)
        {
            var p = CropPoint(Handles[i]);
            ctx.DrawLine(pen,p,CropPoint(Handles[(i+1)%Handles.Length]));
            ctx.DrawRectangle(Brushes.White,pen,new Rect(p.X-4,p.Y-4,8,8));
        }
        var b = Crop ?? Whole;
        var label = new FormattedText($"{Math.Round((b.Right-b.Left)*NaturalWidth)} × {Math.Round((b.Bottom-b.Top)*NaturalHeight)} px",
            System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,UiTypography.Emphasis,Brushes.White);
        ctx.FillRectangle(_theme.Editor.CropLabel,new Rect(23,23,label.Width+18,26));
        ctx.DrawText(label,new Point(32,27));
    }
}
