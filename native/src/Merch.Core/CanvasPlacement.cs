namespace Merch.Core;

internal enum CanvasFace { Both, Front, Back }
internal enum CanvasBackdrop { Theme, Graphite, Grey, White, Black }
internal sealed record CanvasPreferences(bool QuickTools = true, bool Navigator = false,
    bool WheelZoom = false, bool ReverseWheel = false, CanvasBackdrop Background = CanvasBackdrop.Theme,
    bool LocateProperties = true);

// All distances here are document pixels. A crop moves with the image; the vector mask stays on the card.
internal readonly record struct CanvasPlacement(double X, double Y, double Width, double Height, double Angle)
{
    public static CanvasPlacement Visible(StageTransformBounds box, double angle, PortraitCrop? crop,
        bool flipX, bool flipY)
    {
        double x = box.X + box.Width * .5, y = box.Y + box.Height * .5;
        if (crop is not { IsValid: true }) return new(x, y, box.Width, box.Height, angle);
        double dx = (crop.Left + crop.Right - 1) * .5 * box.Width * (flipX ? -1 : 1);
        double dy = (crop.Top + crop.Bottom - 1) * .5 * box.Height * (flipY ? -1 : 1);
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        return new(x + cos * dx - sin * dy, y + sin * dx + cos * dy,
            box.Width * (crop.Right - crop.Left), box.Height * (crop.Bottom - crop.Top), angle);
    }

    public double FitFactor(double width, double height, bool cover)
    {
        var (s, c) = Math.SinCos(Angle * Math.PI / 180);
        double sin = Math.Abs(s), cos = Math.Abs(c);
        // Cover is measured by projecting the frame onto the image axes, not its bounding box.
        return cover
            ? Math.Max((width * cos + height * sin) / Width, (height * cos + width * sin) / Height)
            : Math.Min(width / (Width * cos + Height * sin), height / (Height * cos + Width * sin));
    }

    public (double X, double Y) CenteredOffsets(StageTransformBounds box, double x, double y, double cx, double cy) =>
        (x + (cx - X) / box.OffsetScaleX, y + (cy - Y) / box.OffsetScaleY);
}
