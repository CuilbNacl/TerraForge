using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

public static class CutoutRaster
{
    public static SKBitmap BuildMask(int width, int height, float sx, float sy,
        PortraitMask mask, SKRect? frame = null, float offsetX = 0, float offsetY = 0)
    {
        using var element = new SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        using var shapeCanvas = new SKCanvas(element);
        shapeCanvas.Translate(offsetX, offsetY);
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var blend = new SKPaint();
        var alpha = Raster.Draw(width, height, canvas =>
        {
            if (mask.StartOpaque)
                canvas.Clear(SKColors.White);
            else if (mask.UseDefaultFrame && frame is { } box)
                canvas.DrawRect(new SKRect(box.Left * sx + offsetX, box.Top * sy + offsetY,
                    box.Right * sx + offsetX, box.Bottom * sy + offsetY), white);

            foreach (var shape in mask.Shapes)
            {
                if (shape.Hidden || !shape.Closed || shape.Points.Count < 3) continue;
                shapeCanvas.Clear(SKColors.Transparent);
                using var path = new SKPath();
                var first = shape.Points[0];
                path.MoveTo(first.X * sx, first.Y * sy);
                for (int i = 0; i < shape.Points.Count; i++)
                {
                    var a = shape.Points[i];
                    var b = shape.Points[(i + 1) % shape.Points.Count];
                    path.CubicTo(a.OutX * sx, a.OutY * sy, b.InX * sx, b.InY * sy, b.X * sx, b.Y * sy);
                }
                path.Close();
                shapeCanvas.DrawPath(path, white);
                shapeCanvas.Flush();
                blend.BlendMode = shape.Operation switch
                {
                    PortraitMaskOperation.Subtract => SKBlendMode.DstOut,
                    PortraitMaskOperation.Intersect => SKBlendMode.DstIn,
                    PortraitMaskOperation.Exclude => SKBlendMode.Xor,
                    _ => SKBlendMode.SrcOver
                };
                canvas.DrawBitmap(element, 0, 0, blend);
            }
            if (mask.Invert)
            {
                white.BlendMode = SKBlendMode.Xor;
                canvas.DrawRect(SKRect.Create(width, height), white);
            }
        });
        float feather = Math.Clamp(mask.FeatherPx, 0, 30);
        if (feather <= 0.1f) return alpha;
        using var unfeathered = alpha;
        using var blur = SKImageFilter.CreateBlur(feather * sx, feather * sy);
        using var paint = new SKPaint { ImageFilter = blur };
        return Raster.Draw(width, height, canvas => canvas.DrawBitmap(alpha, 0, 0, paint));
    }

    // Clip after the local transform so the crop follows the image, not the document mask.
    internal static void ClipPortrait(SKCanvas canvas, SKRect target, PortraitCrop? crop)
    {
        if (crop is not { IsValid: true }) return;
        canvas.ClipRect(new SKRect((float)(target.Left + crop.Left * target.Width),
            (float)(target.Top + crop.Top * target.Height), (float)(target.Left + crop.Right * target.Width),
            (float)(target.Top + crop.Bottom * target.Height)), SKClipOperation.Intersect, true);
    }

    public static void DrawSource(SKCanvas canvas, SKBitmap source, SKRect rect, float rotation, bool flipH, bool flipV,
        PortraitCrop? crop = null) => DrawSource(canvas, source, rect, rotation, flipH, flipV, crop, SKFilterMode.Linear);

    public static void DrawSource(SKCanvas canvas, SKBitmap source, SKRect rect, float rotation, bool flipH, bool flipV,
        PortraitCrop? crop, SKFilterMode filter)
    {
        canvas.Save();
        canvas.Translate(rect.MidX, rect.MidY);
        canvas.RotateDegrees(rotation);
        canvas.Scale(flipH ? -1 : 1, flipV ? -1 : 1);
        var target = SKRect.Create(-rect.Width / 2, -rect.Height / 2, rect.Width, rect.Height);
        ClipPortrait(canvas, target, crop);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, target, new SKSamplingOptions(filter));
        canvas.Restore();
    }

    public static (RgbaBuffer Character, RgbaBuffer? Background) Bake(SKBitmap source, int width, int height,
        SKRect placement, PortraitMask? mask, SKRect? frame = null, float rotation = 0,
        bool flipH = false, bool flipV = false, bool includeBackground = true, PortraitCrop? crop = null)
    {
        using var bitmap = Raster.Draw(width, height, canvas => DrawSource(canvas, source, placement, rotation, flipH, flipV, crop));
        var background = includeBackground ? Raster.GetBuffer(bitmap) : null;
        if (mask is not null)
        {
            using var alpha = BuildMask(width, height, 1, 1, mask, frame);
            using var clip = new SKPaint { BlendMode = SKBlendMode.DstIn };
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawBitmap(alpha, 0, 0, clip);
            canvas.Flush();
        }
        return (Raster.GetBuffer(bitmap), background);
    }

    public static SKRectI TrimBounds(SKBitmap source, int mode, bool top, bool left, bool bottom, bool right)
    {
        var corner = mode == 2 ? source.GetPixel(source.Width - 1, source.Height - 1) : source.GetPixel(0, 0);
        bool transparentOnly = mode == 0 || corner.Alpha <= 4;
        bool rgba = source.ColorType == SKColorType.Rgba8888;
        bool byteChannels = rgba || source.ColorType == SKColorType.Bgra8888;
        bool premultiplied = source.AlphaType == SKAlphaType.Premul;
        bool opaque = source.AlphaType == SKAlphaType.Opaque;
        var bounds = new SKRectI(source.Width, source.Height, 0, 0);
        var pixels = source.GetPixelSpan();
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                if (Matches(x, y, pixels)) continue;
                bounds.Left = Math.Min(bounds.Left, x);
                bounds.Top = Math.Min(bounds.Top, y);
                bounds.Right = Math.Max(bounds.Right, x + 1);
                bounds.Bottom = Math.Max(bounds.Bottom, y + 1);
            }
        }
        if (bounds.Width <= 0 || bounds.Height <= 0) return SKRectI.Empty;
        return new(left ? bounds.Left : 0, top ? bounds.Top : 0,
            right ? bounds.Right : source.Width, bottom ? bounds.Bottom : source.Height);

        bool Matches(int x, int y, ReadOnlySpan<byte> bytes)
        {
            if (!byteChannels)
            {
                var color = source.GetPixel(x, y);
                return transparentOnly ? color.Alpha <= 4 : Math.Abs(color.Alpha - corner.Alpha) <= 6
                    && Math.Abs(color.Red - corner.Red) <= 6 && Math.Abs(color.Green - corner.Green) <= 6
                    && Math.Abs(color.Blue - corner.Blue) <= 6;
            }
            int index = y * source.RowBytes + 4 * x;
            int alpha = opaque ? 255 : bytes[index + 3];
            if (transparentOnly) return alpha <= 4;
            if (Math.Abs(alpha - corner.Alpha) > 6) return false;
            return Near(bytes[index + (rgba ? 0 : 2)], corner.Red)
                && Near(bytes[index + 1], corner.Green)
                && Near(bytes[index + (rgba ? 2 : 0)], corner.Blue);

            bool Near(int channel, byte reference) => Math.Abs(
                (premultiplied && alpha > 0 ? (channel * 255 + alpha / 2) / alpha : channel) - reference) <= 6;
        }
    }
}
