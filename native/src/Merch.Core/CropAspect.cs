namespace Merch.Core;

// Ratio is measured in original source pixels, before rotation, flip or template scaling.
internal static class CropAspect
{
    public static PortraitCrop? Constrain(PortraitCrop? initial, int width, int height, double ratio,
        int gripX = 0, int gripY = 0, double dx = 0, double dy = 0)
    {
        if (!double.IsFinite(ratio) || ratio <= 0 || width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(ratio));
        var b = initial ?? new PortraitCrop(0, 0, 1, 1);
        double left = b.Left * width, top = b.Top * height;
        double right = b.Right * width, bottom = b.Bottom * height;
        double w = right - left, h = bottom - top;
        double ax = gripX < 0 ? right : gripX > 0 ? left : (left + right) / 2;
        double ay = gripY < 0 ? bottom : gripY > 0 ? top : (top + bottom) / 2;
        double maxW = gripX < 0 ? ax : gripX > 0 ? width - ax : 2 * Math.Min(ax, width - ax);
        double maxH = gripY < 0 ? ay : gripY > 0 ? height - ay : 2 * Math.Min(ay, height - ay);
        double proposedW = w + gripX * dx * width;
        double proposedH = h + gripY * dy * height;
        // Project corner motion onto the ratio diagonal. Edge drags keep the other axis centered.
        double requested = (gripX, gripY) switch
        {
            (0, 0) => Math.Min(w / ratio, h),
            (0, _) => proposedH,
            (_, 0) => proposedW / ratio,
            _ => (proposedW * ratio + proposedH) / (ratio * ratio + 1)
        };
        double fit = Math.Min(Math.Min(maxH, maxW / ratio), Math.Max(Math.Max(1, 1 / ratio), requested));
        int rw = Math.Clamp((int)Math.Round(fit * ratio), 1, width);
        int rh = Math.Clamp((int)Math.Round(fit), 1, height);
        int x = Math.Clamp((int)Math.Round(ax - rw * ((1 - gripX) / 2.0)), 0, width - rw);
        int y = Math.Clamp((int)Math.Round(ay - rh * ((1 - gripY) / 2.0)), 0, height - rh);
        return PortraitCrop.FromPixels(x, y, x + rw, y + rh, width, height);
    }
}
