using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Merch.Core;

namespace Merch.Desktop.Avalonia;

/// <summary>
/// Single atomic GPU-drawn front card surface that eliminates the 1x1 Image + MatrixTransform
/// compositor quirks, layout feedback loops, and layer tearing during portrait drag/scale/rotate.
/// </summary>
internal sealed class LivePortraitStageControl : Control
{
    private Bitmap? _baseBmp;
    private Bitmap? _underlayBmp;
    private Bitmap? _overlayBmp;
    private Bitmap? _portraitProxyBmp;
    private IBrush? _maskBrush;
    private Bitmap? _linkedBackground;
    private IBrush? _linkedBackgroundMask;
    private Rect? _linkedBackgroundRect;

    private bool _liveDrag;
    private bool _layered;
    private int _docW = 1275;
    private int _docH = 2457;
    private double _portraitX;
    private double _portraitY;
    private double _portraitW;
    private double _portraitH;
    private double _portraitAngleDeg;
    private double _portraitOpacity = 1.0;
    private bool _flipH;
    private bool _flipV;
    private PortraitCrop? _crop;

    public LivePortraitStageControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public bool IsLiveDragActive => _liveDrag;

    public void SetBaseBitmap(Bitmap? bitmap)
    {
        _baseBmp = bitmap;
        InvalidateVisual();
    }

    public void SetDragLayers(Bitmap? underlay, Bitmap? overlay, IBrush? maskBrush,
        Bitmap? linkedBackground = null, IBrush? linkedBackgroundMask = null)
    {
        _underlayBmp = underlay;
        _overlayBmp = overlay;
        _maskBrush = maskBrush;
        _linkedBackground = linkedBackground;
        _linkedBackgroundMask = linkedBackgroundMask;
        if (_liveDrag) InvalidateVisual();
    }

    public void SetPortraitProxy(Bitmap? proxy)
    {
        _portraitProxyBmp = proxy;
        if (_liveDrag) InvalidateVisual();
    }

    public void ShowLiveDrag(int docW, int docH, double x, double y, double w, double h,
        double angleDeg, bool flipH, bool flipV, bool layered, Rect? linkedBackgroundRect = null, double portraitOpacity = 1.0, PortraitCrop? crop = null)
    {
        if (_portraitProxyBmp is null || docW <= 0 || docH <= 0 || !double.IsFinite(x + y + w + h) || w <= 0 || h <= 0)
            return;

        double clampedOp = Math.Clamp(portraitOpacity, 0.0, 1.0);
        bool changed = !_liveDrag || _layered != layered || _docW != docW || _docH != docH
            || Math.Abs(_portraitX - x) > 0.01 || Math.Abs(_portraitY - y) > 0.01
            || Math.Abs(_portraitW - w) > 0.01 || Math.Abs(_portraitH - h) > 0.01
            || Math.Abs(_portraitAngleDeg - angleDeg) > 0.01 || Math.Abs(_portraitOpacity - clampedOp) > 0.001
            || _flipH != flipH || _flipV != flipV
            || _linkedBackgroundRect != linkedBackgroundRect || _crop != crop;

        _liveDrag = true;
        _layered = layered && _underlayBmp is not null && _overlayBmp is not null;
        _docW = docW;
        _docH = docH;
        _portraitX = x;
        _portraitY = y;
        _portraitW = w;
        _portraitH = h;
        _portraitAngleDeg = angleDeg;
        _portraitOpacity = clampedOp;
        _flipH = flipH;
        _flipV = flipV;
        _linkedBackgroundRect = linkedBackgroundRect;
        _crop = crop;

        if (changed) InvalidateVisual();
    }

    public void HideLiveDrag()
    {
        if (!_liveDrag) return;
        _liveDrag = false;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double bw = Bounds.Width;
        double bh = Bounds.Height;
        if (bw <= 0 || bh <= 0) return;

        var dest = new Rect(0, 0, bw, bh);

        if (!_liveDrag || _portraitProxyBmp is null)
        {
            if (_baseBmp is { } baseBmp)
                DrawFull(context, baseBmp, dest);
            return;
        }

        double sx = bw / Math.Max(1, _docW);
        double sy = bh / Math.Max(1, _docH);
        if (_layered)
        {
            if (_linkedBackground is { } background && _linkedBackgroundMask is { } clip && _linkedBackgroundRect is { } box)
            {
                using (context.PushOpacityMask(clip, dest))
                    DrawFull(context, background, new Rect(box.X * sx, box.Y * sy, box.Width * sx, box.Height * sy));
            }
            else if (_underlayBmp is { } underlay)
                DrawFull(context, underlay, dest);
        }
        else if (_baseBmp is { } baseBmp)
        {
            using (context.PushOpacity(0.28))
                DrawFull(context, baseBmp, dest);
        }

        double cx = (_portraitX + _portraitW * 0.5) * sx;
        double cy = (_portraitY + _portraitH * 0.5) * sy;
        double dw = _portraitW * sx;
        double dh = _portraitH * sy;
        double rad = Math.Abs(_portraitAngleDeg) > 0.01 ? _portraitAngleDeg * Math.PI / 180.0 : 0.0;

        var matrix = Matrix.CreateScale(_flipH ? -1.0 : 1.0, _flipV ? -1.0 : 1.0)
            * Matrix.CreateRotation(rad)
            * Matrix.CreateTranslation(cx, cy);

        var proxy = _portraitProxyBmp;
        var src = new Rect(0, 0, proxy.PixelSize.Width, proxy.PixelSize.Height);
        var portraitRect = new Rect(-dw * 0.5, -dh * 0.5, dw, dh);
        if (_crop is { IsValid: true } crop)
        {
            Rect Slice(Rect box) => new(box.X + box.Width * crop.Left, box.Y + box.Height * crop.Top,
                box.Width * (crop.Right - crop.Left), box.Height * (crop.Bottom - crop.Top));
            src = Slice(src);
            portraitRect = Slice(portraitRect);
        }
        if (_portraitOpacity > 0.001)
        {
            if (_layered && _maskBrush is { } mask)
            {
                using (context.PushOpacityMask(mask, dest))
                using (context.PushOpacity(_portraitOpacity))
                using (context.PushTransform(matrix))
                    context.DrawImage(proxy, src, portraitRect);
            }
            else
            {
                using (context.PushOpacity(_portraitOpacity))
                using (context.PushTransform(matrix))
                    context.DrawImage(proxy, src, portraitRect);
            }
        }

        if (_layered && _overlayBmp is { } overlay)
            DrawFull(context, overlay, dest);
    }

    private static void DrawFull(DrawingContext context, Bitmap bitmap, Rect dest)
        => context.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height), dest);
}
