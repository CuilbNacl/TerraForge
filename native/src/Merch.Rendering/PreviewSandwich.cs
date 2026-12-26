using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

public sealed record PreviewSandwich(RgbaBuffer Underlay, RgbaBuffer Overlay,
    RgbaBuffer? PortraitClipMask, PreviewPortraitPlacement Placement)
{
    public const int MaxTextureEdge = 1024;
    public RgbaBuffer? LinkedBackground { get; init; }
    public RgbaBuffer? LinkedBackgroundClip { get; init; }
}

public sealed record BackPreviewSandwich(
    RgbaBuffer Underlay,
    RgbaBuffer Overlay,
    RgbaBuffer? BackClipMask,
    float BackOpacity = 1f,
    bool UseLuminosity = false);

/// <summary>Placement and offsets in the original document coordinate system.</summary>
public sealed record PreviewPortraitPlacement(string TemplateId, int Width, int Height,
    SKRect? PortraitBox = null, bool Cover = false, bool Bottom = false,
    float OffsetScaleX = 1, float OffsetScaleY = 1)
{
    public (float X, float Y, float W, float H) ComputeRect(int width, int height,
        float scale, float x, float y, float scaleX = 1, float scaleY = 1, bool rotatedOrFlipped = false)
    {
        if (PortraitBox is not { } box)
            return PortraitPlacement.ComputeRect(TemplateId, Width, Height, width, height, scale, x, y, scaleX, scaleY);

        var rect = Place(width, height, box, scale, x * OffsetScaleX, y * OffsetScaleY, Cover, Bottom);
        if (!rotatedOrFlipped && MathF.Abs(scaleX - 1) <= 0.001f && MathF.Abs(scaleY - 1) <= 0.001f)
            return (rect.Left, rect.Top, rect.Width, rect.Height);
        float w = rect.Width * scaleX, h = rect.Height * scaleY;
        return (rect.MidX - w / 2, rect.MidY - h / 2, w, h);
    }

    public PreviewPortraitPlacement CanvasAligned() =>
        new(TemplateId, Width, Height, SKRect.Create(Width, Height));

    internal static SKRect Place(int w, int h, SKRect box, float scale, float x, float y, bool cover, bool bottom)
    {
        float fit = (cover ? Math.Max(box.Width / w, box.Height / h) : box.Height / h) * scale;
        float dw = w * fit, dh = h * fit;
        return SKRect.Create(box.MidX - dw / 2 + x, (bottom ? box.Bottom - dh : box.MidY - dh / 2) + y, dw, dh);
    }
}
