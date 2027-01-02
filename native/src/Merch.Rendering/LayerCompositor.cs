using System.Runtime.InteropServices;
using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

/// <summary>
/// Color-accurate RGBA8888 (unpremultiplied) layer compositor used by the inline Layer Inspector.
/// Avoids Skia's platform-native BGRA8888 swap when reading back from SKSurface snapshots on Windows.
/// </summary>
public static class LayerCompositor
{
    public static RgbaBuffer Composite(int width, int height, IReadOnlyList<RenderedLayer> layers, IReadOnlyList<bool> visibility)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "Canvas dimensions must be positive.");

        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            for (int i = 0; i < layers.Count; i++)
            {
                if (i >= visibility.Count || !visibility[i]) continue;
                var layer = layers[i];
                long expected = (long)layer.Width * layer.Height * 4;
                if (layer.Width < 1 || layer.Height < 1 || layer.Buffer.Pixels.LongLength != expected)
                    throw new ArgumentException($"Layer '{layer.Name}' has invalid RGBA buffer dimensions.");
                // This raster canvas consumes the pixels synchronously. Pin only for this draw.
                var pin = GCHandle.Alloc(layer.Buffer.Pixels, GCHandleType.Pinned);
                try
                {
                    using var lb = new SKBitmap();
                    var info = new SKImageInfo(layer.Width, layer.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                    if (!lb.InstallPixels(info, pin.AddrOfPinnedObject(), info.RowBytes))
                        throw new InvalidOperationException("Unable to attach layer pixels.");
                    lb.SetImmutable();
                    canvas.DrawBitmap(lb, layer.OffsetX, layer.OffsetY);
                }
                finally { pin.Free(); }
            }
            canvas.Flush();
        }
        return Raster.GetBuffer(bitmap);
    }
}
