using Merch.Core;
using SkiaSharp;
using Svg.Skia;

namespace Merch.Rendering;

/// <summary>
/// Prepares the physical UV-printed acrylic sandwich textures matching v1.6 Three.js quality:
/// - Top text / gradient overlay layer
/// - 1/4-resolution Gaussian-blurred white text ghost (shifted dynamically by light angle &amp; thickness)
/// - Mid opaque character layer
/// - White ink backing (solid #f6f8fb mask)
/// - Readable unmirrored back face
/// - 1/2-resolution ink shadow mask for accurate cast shadows on the backdrop plane
/// - Luminance-adaptive Light &amp; fixed Dark topographic contour studio backgrounds from topo-bg.svg
/// </summary>
public static class AcrylicTexturePrep
{
    public sealed record SandwichTextures(
        RgbaBuffer Top,
        RgbaBuffer Mid,
        RgbaBuffer WhiteInk,
        RgbaBuffer Back,
        RgbaBuffer TextGhost,
        RgbaBuffer ShadowMask,
        bool BackMirrored);

    private static readonly object SvgLock = new();
    private static string? _cachedSvgPath;
    private static SKPicture? _cachedSvgPic;

    public static SandwichTextures Prepare(RenderResult result, int maxTextureEdge = 1536, float thicknessMm = 4f)
    {
        int srcW = result.Template.Width;
        int srcH = result.Template.Height;
        double scale = Math.Min(1.0, maxTextureEdge / (double)Math.Max(srcW, srcH));
        int w = Math.Max(1, (int)Math.Round(srcW * scale));
        int h = Math.Max(1, (int)Math.Round(srcH * scale));
        bool isFlippedStack = result.Template.Id is "nameplate" or "floppy";
        float tMm = Math.Clamp(thicknessMm, 0.8f, 12f);

        RenderedLayer? Find(LayerRole role) => result.Layers.FirstOrDefault(l => l.Role == role);
        var textOverlay = Find(LayerRole.TextOverlay);
        var textColor = Find(LayerRole.TextColor);
        var textWhite = Find(LayerRole.TextWhite);
        var character = Find(LayerRole.Character);
        var whiteInkBack = Find(LayerRole.WhiteInkBack);
        var backLayer = Find(LayerRole.Back);
        bool backMirrored = result.BackPreview is null && backLayer is not null;

        // 1. Top surface
        RgbaBuffer top = RenderComposite(w, h, srcW, srcH, canvas =>
        {
            if (isFlippedStack)
            {
                if (character is not null) DrawLayer(canvas, character, w, h, srcW, srcH);
            }
            else if (textOverlay is not null)
            {
                DrawLayer(canvas, textOverlay, w, h, srcW, srcH);
            }
            else
            {
                if (textColor is not null) DrawLayer(canvas, textColor, w, h, srcW, srcH);
                if (textWhite is not null) DrawLayer(canvas, textWhite, w, h, srcW, srcH);
            }
        });

        // 2. Mid opaque character (or background layer for nameplate/floppy — NEVER fall back to Preview with white text!)
        RgbaBuffer mid = RenderComposite(w, h, srcW, srcH, canvas =>
        {
            if (isFlippedStack)
            {
                if (textColor is not null) DrawLayer(canvas, textColor, w, h, srcW, srcH);
            }
            else if (character is not null)
            {
                DrawLayer(canvas, character, w, h, srcW, srcH);
            }
        });

        // 3. White ink backing (#f6f8fb opaque mask from whiteInkBack)
        RgbaBuffer whiteInk = RenderComposite(w, h, srcW, srcH, canvas =>
        {
            if (whiteInkBack is null) return;
            DrawLayer(canvas, whiteInkBack, w, h, srcW, srcH);
            using var tint = new SKPaint { BlendMode = SKBlendMode.SrcIn, Color = new SKColor(0xF6, 0xF8, 0xFB, 0xFF) };
            canvas.DrawRect(SKRect.Create(w, h), tint);
        });

        // 4. Readable back face (respect Back layer offset/size when falling back from BackPreview)
        RgbaBuffer back = result.BackPreview is not null
            ? RenderComposite(w, h, srcW, srcH, canvas => DrawBuffer(canvas, result.BackPreview, w, h))
            : backLayer is not null
                ? RenderComposite(w, h, srcW, srcH, canvas => DrawLayer(canvas, backLayer, w, h, srcW, srcH))
                : new RgbaBuffer(w, h, new byte[w * h * 4]);

        // 5. 1/2-res physics-scaled blurred text ghost (Tier B studio soft: sigma_mm = 0.10 + 0.085 * thicknessMm)
        // Includes LayerRole.TextOverlay so Hangtag / Card thin lines & white text always cast soft depth shadows!
        int gw = Math.Max(1, w / 2);
        int gh = Math.Max(1, h / 2);
        float wMm = Math.Max(1f, (float)(result.Template.ArtboardW * ContourMeshBuilder.PtToMm));
        float pxPerMm = gw / wMm;
        float sigmaMm = 0.10f + 0.085f * tMm;
        float sigmaPx = Math.Clamp(sigmaMm * pxPerMm, 0.8f, 10.0f);
        RgbaBuffer textGhost = RenderComposite(gw, gh, srcW, srcH, canvas =>
        {
            using var blurFilter = SKImageFilter.CreateBlur(sigmaPx, sigmaPx);
            using var blur = new SKPaint { ImageFilter = blurFilter };
            canvas.SaveLayer(blur);
            if (isFlippedStack)
            {
                DrawBuffer(canvas, top, gw, gh);
            }
            else if (textColor is not null || textWhite is not null)
            {
                // Prefer crisp color/white text layers over combined TextOverlay so broad diagonal gradients (pass1/pass2/elite) never smear dark ghost smudges.
                if (textColor is not null) DrawLayer(canvas, textColor, gw, gh, srcW, srcH);
                if (textWhite is not null) DrawLayer(canvas, textWhite, gw, gh, srcW, srcH);
            }
            else if (textOverlay is not null)
            {
                DrawLayer(canvas, textOverlay, gw, gh, srcW, srcH);
            }
            canvas.Restore();
            using var srcInWhite = new SKPaint { BlendMode = SKBlendMode.SrcIn, Color = new SKColor(255, 255, 255, 255) };
            canvas.DrawRect(SKRect.Create(gw, gh), srcInWhite);
            // Clear 1px safety border so texture edge clamping never smears streaks
            using var clear = new SKPaint { BlendMode = SKBlendMode.Clear };
            canvas.DrawRect(SKRect.Create(0, 0, gw, 1), clear);
            canvas.DrawRect(SKRect.Create(0, gh - 1, gw, 1), clear);
            canvas.DrawRect(SKRect.Create(0, 0, 1, gh), clear);
            canvas.DrawRect(SKRect.Create(gw - 1, 0, 1, gh), clear);
        });

        // 6. 1/2-res ink shadow mask (alpha = printed ink coverage)
        int sw = Math.Max(1, w / 2);
        int sh = Math.Max(1, h / 2);
        RgbaBuffer shadowMask = RenderComposite(sw, sh, srcW, srcH, canvas =>
        {
            DrawBuffer(canvas, top, sw, sh);
            DrawBuffer(canvas, mid, sw, sh);
            if (whiteInkBack is not null) DrawLayer(canvas, whiteInkBack, sw, sh, srcW, srcH);
            else if (backLayer is not null) DrawLayer(canvas, backLayer, sw, sh, srcW, srcH);
            using var srcInBlack = new SKPaint { BlendMode = SKBlendMode.SrcIn, Color = SKColors.Black };
            canvas.DrawRect(SKRect.Create(sw, sh), srcInBlack);
        });

        return new SandwichTextures(top, mid, whiteInk, back, textGhost, shadowMask, backMirrored);
    }

    /// <summary>
    /// Renders the confirmed "recommended" topographic contour background using real topo-bg.svg:
    /// - Dark: fixed #606060 + fixed white contour lines at 12% alpha (never shifts with theme color)
    /// - Light: #faf9f5 + luminance-adaptive theme-colored contour lines (~18% slightly deepened for light themes, ~10-12% for vivid/dark themes)
    /// </summary>
    public static RgbaBuffer RenderContourBackground(string assetsRoot, string themeHex, bool darkTone, int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(darkTone ? SKColor.Parse("#606060") : SKColor.Parse("#faf9f5"));

        var pic = LoadTopoPicture(Path.Combine(assetsRoot, "templates", "topo-bg.svg"));
        if (pic is not null)
        {
            var src = pic.CullRect;
            float scale = Math.Max(width / src.Width, height / src.Height);
            float dw = src.Width * scale;
            float dh = src.Height * scale;
            float dx = (width - dw) * 0.5f;
            float dy = (height - dh) * 0.5f;

            SKColor lineColor;
            if (darkTone)
            {
                // Fixed velvety white 12% (recommended tier)
                lineColor = new SKColor(255, 255, 255, (byte)Math.Round(255 * 0.12));
            }
            else
            {
                // Luminance-adaptive theme tint with smooth transition (no step jump at lum=0.65).
                var baseCol = ParseColorSafe(themeHex, SKColor.Parse("#6e9d41"));
                double lum = (0.2126 * baseCol.Red + 0.7152 * baseCol.Green + 0.0722 * baseCol.Blue) / 255.0;
                double tBright = Math.Clamp((lum - 0.50) / 0.35, 0.0, 1.0);
                double smooth = tBright * tBright * (3.0 - 2.0 * tBright);
                double factor = (1.0 - smooth) * 1.0 + smooth * (0.65 + (1.0 - lum) * 0.35);
                byte r = (byte)Math.Clamp(Math.Round(baseCol.Red * factor * 0.88), 0, 255);
                byte g = (byte)Math.Clamp(Math.Round(baseCol.Green * factor * 0.88), 0, 255);
                byte b = (byte)Math.Clamp(Math.Round(baseCol.Blue * factor * 0.88), 0, 255);
                double alpha = (1.0 - smooth) * (0.10 + Math.Min(lum, 0.65) * 0.06) + smooth * 0.18;
                lineColor = new SKColor(r, g, b, (byte)Math.Round(alpha * 255));
            }

            using var colorFilter = SKColorFilter.CreateBlendMode(lineColor, SKBlendMode.SrcIn);
            using var layerPaint = new SKPaint { ColorFilter = colorFilter };
            c.SaveLayer(layerPaint);
            c.Translate(dx, dy);
            c.Scale(scale);
            c.DrawPicture(pic);
            c.Restore();
        }

        return SnapshotUnpremul(surface, width, height);
    }

    public static RgbaBuffer RenderSolidBackground(string hex, int width, int height)
    {
        var col = ParseColorSafe(hex, SKColor.Parse("#f1f5f9"));
        var px = new byte[width * height * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = col.Red;
            px[i + 1] = col.Green;
            px[i + 2] = col.Blue;
            px[i + 3] = 255;
        }
        return new RgbaBuffer(width, height, px);
    }

    public static RgbaBuffer RenderImageBackground(byte[] imageBytes, int width, int height)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var img = SKImage.FromEncodedData(imageBytes);
        if (img is not null)
        {
            float s = Math.Max(width / (float)img.Width, height / (float)img.Height);
            float dw = img.Width * s, dh = img.Height * s;
            c.DrawImage(img, SKRect.Create((width - dw) * 0.5f, (height - dh) * 0.5f, dw, dh),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        return SnapshotUnpremul(surface, width, height);
    }

    private static SKPicture? LoadTopoPicture(string path)
    {
        lock (SvgLock)
        {
            if (_cachedSvgPath == path && _cachedSvgPic is not null) return _cachedSvgPic;
            if (!File.Exists(path)) return null;
            var svg = new SKSvg();
            svg.Load(path);
            _cachedSvgPath = path;
            _cachedSvgPic = svg.Picture;
            return _cachedSvgPic;
        }
    }

    private static RgbaBuffer RenderComposite(int w, int h, int srcW, int srcH, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        draw(c);
        return SnapshotUnpremul(surface, w, h);
    }

    private static void DrawLayer(SKCanvas canvas, RenderedLayer layer, int dstW, int dstH, int srcW, int srcH)
    {
        using var img = FromRgbaBuffer(layer.Buffer);
        float sx = dstW / (float)Math.Max(1, srcW);
        float sy = dstH / (float)Math.Max(1, srcH);
        var rect = SKRect.Create(layer.OffsetX * sx, layer.OffsetY * sy, layer.Width * sx, layer.Height * sy);
        canvas.DrawImage(img, rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private static void DrawBuffer(SKCanvas canvas, RgbaBuffer buffer, int dstW, int dstH)
    {
        using var img = FromRgbaBuffer(buffer);
        canvas.DrawImage(img, SKRect.Create(dstW, dstH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private static SKImage FromRgbaBuffer(RgbaBuffer buf)
    {
        var info = new SKImageInfo(buf.Width, buf.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var data = SKData.CreateCopy(buf.Pixels);
        return SKImage.FromPixels(info, data, buf.Width * 4)
            ?? throw new InvalidOperationException("Failed to wrap RgbaBuffer as SKImage.");
    }

    private static RgbaBuffer SnapshotUnpremul(SKSurface surface, int w, int h)
    {
        using var snap = surface.Snapshot();
        var px = new byte[w * h * 4];
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            if (!snap.ReadPixels(info, handle.AddrOfPinnedObject(), w * 4, 0, 0))
                throw new InvalidOperationException($"Failed to read back {w}x{h} acrylic texture.");
        }
        finally { handle.Free(); }
        return new RgbaBuffer(w, h, px);
    }

    private static SKColor ParseColorSafe(string? hex, SKColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        return SKColor.TryParse(s, out var col) ? col : fallback;
    }
}
