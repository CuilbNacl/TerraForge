using System.Globalization;
using System.Text;
using System.Xml.Linq;
using SkiaSharp;
using Svg.Skia;

namespace Merch.Rendering.Templates.BuiltIn;

public static class SvgTemplateRenderer
{
    private const int MaxCachedRasters = 48;
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, (long Ticks, long Length, string Xml)> XmlCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (SKBitmap Bitmap, LinkedListNode<string> Node)> RasterCache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> RasterLru = new();

    public static SKBitmap Render(string path, int width, int height, string colorTop, string colorBottom, string barInk)
    {
        string rasterKey = GetOrLoadPathKey(path, width, height, colorTop, colorBottom, barInk, out string xml);
        return GetOrRenderCached(rasterKey, xml, width, height, colorTop, colorBottom, barInk).Copy();
    }

    internal static void DrawCached(SKCanvas canvas, string path, int width, int height, string colorTop, string colorBottom, string barInk,
        Action<SKCanvas, SKBitmap>? paint = null)
    {
        string rasterKey = GetOrLoadPathKey(path, width, height, colorTop, colorBottom, barInk, out string xml);
        DrawFromCache(canvas, rasterKey, xml, width, height, colorTop, colorBottom, barInk, paint);
    }

    internal static void DrawXmlCached(SKCanvas canvas, string cacheKey, string source, int width, int height, string colorTop, string colorBottom, string barInk,
        Action<SKCanvas, SKBitmap>? paint = null)
    {
        string rasterKey = $"{cacheKey}|{width}x{height}|{colorTop}|{colorBottom}|{barInk}";
        DrawFromCache(canvas, rasterKey, source, width, height, colorTop, colorBottom, barInk, paint);
    }

    internal static SKBitmap RenderXmlCached(string cacheKey, string source, int width, int height, string colorTop, string colorBottom, string barInk)
    {
        string rasterKey = $"{cacheKey}|{width}x{height}|{colorTop}|{colorBottom}|{barInk}";
        return GetOrRenderCached(rasterKey, source, width, height, colorTop, colorBottom, barInk).Copy();
    }

    private static string GetOrLoadPathKey(string path, int width, int height, string colorTop, string colorBottom, string barInk, out string xml)
    {
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists)
            throw new FileNotFoundException("Template SVG not found.", full);

        string pathKey = OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
        lock (CacheGate)
        {
            if (XmlCache.TryGetValue(pathKey, out var hit) && hit.Ticks == info.LastWriteTimeUtc.Ticks && hit.Length == info.Length)
            {
                xml = hit.Xml;
            }
            else
            {
                xml = File.ReadAllText(full);
                XmlCache[pathKey] = (info.LastWriteTimeUtc.Ticks, info.Length, xml);
            }
        }
        return $"{pathKey}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{width}x{height}|{colorTop}|{colorBottom}|{barInk}";
    }

    private static void DrawFromCache(SKCanvas canvas, string rasterKey, string source, int width, int height,
        string colorTop, string colorBottom, string barInk, Action<SKCanvas, SKBitmap>? paint)
    {
        lock (CacheGate)
        {
            if (RasterCache.TryGetValue(rasterKey, out var cached))
            {
                RasterLru.Remove(cached.Node);
                RasterLru.AddFirst(cached.Node);
                if (paint is not null) paint(canvas, cached.Bitmap);
                else canvas.DrawBitmap(cached.Bitmap, 0, 0);
                return;
            }
        }

        var rendered = RenderXml(source, width, height, colorTop, colorBottom, barInk);
        try
        {
            lock (CacheGate)
            {
                if (!RasterCache.TryGetValue(rasterKey, out var existing))
                {
                    var node = RasterLru.AddFirst(rasterKey);
                    existing = (rendered, node);
                    RasterCache[rasterKey] = existing;
                    rendered = null!;
                    while (RasterCache.Count > MaxCachedRasters && RasterLru.Last is { } tail)
                    {
                        string victim = tail.Value;
                        RasterLru.RemoveLast();
                        if (RasterCache.Remove(victim, out var entry))
                            entry.Bitmap.Dispose();
                    }
                }
                else
                {
                    RasterLru.Remove(existing.Node);
                    RasterLru.AddFirst(existing.Node);
                }
                if (paint is not null) paint(canvas, existing.Bitmap);
                else canvas.DrawBitmap(existing.Bitmap, 0, 0);
            }
        }
        finally
        {
            rendered?.Dispose();
        }
    }

    private static SKBitmap GetOrRenderCached(string rasterKey, string source, int width, int height,
        string colorTop, string colorBottom, string barInk)
    {
        lock (CacheGate)
        {
            if (RasterCache.TryGetValue(rasterKey, out var cached))
            {
                RasterLru.Remove(cached.Node);
                RasterLru.AddFirst(cached.Node);
                return cached.Bitmap;
            }
        }

        var rendered = RenderXml(source, width, height, colorTop, colorBottom, barInk);
        lock (CacheGate)
        {
            if (RasterCache.TryGetValue(rasterKey, out var existing))
            {
                rendered.Dispose();
                RasterLru.Remove(existing.Node);
                RasterLru.AddFirst(existing.Node);
                return existing.Bitmap;
            }
            var node = RasterLru.AddFirst(rasterKey);
            RasterCache[rasterKey] = (rendered, node);
            while (RasterCache.Count > MaxCachedRasters && RasterLru.Last is { } tail)
            {
                string victim = tail.Value;
                RasterLru.RemoveLast();
                if (RasterCache.Remove(victim, out var entry))
                    entry.Bitmap.Dispose();
            }
            return rendered;
        }
    }

    internal static SKBitmap RenderXml(string source, int width, int height, string colorTop, string colorBottom, string barInk)
    {
        ParseColor(colorTop);
        ParseColor(colorBottom);
        ParseColor(barInk);
        string xml = source
            .Replace("{{COLOR_TOP}}", colorTop, StringComparison.Ordinal)
            .Replace("{{COLOR_BOTTOM}}", colorBottom, StringComparison.Ordinal)
            .Replace("{{BAR_INK}}", barInk, StringComparison.Ordinal);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using var svg = new SKSvg();
        var picture = svg.Load(stream) ?? throw new InvalidDataException("Invalid template SVG.");
        // Svg.Skia 5.1.1 already applies the SVG viewBox->viewport transform when compiling the root picture.
        var bounds = TryParseViewport(xml) ?? picture.CullRect;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidDataException("Template SVG has no canvas.");
        return Raster.Draw(width, height, canvas =>
        {
            canvas.Scale(width / bounds.Width, height / bounds.Height);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
        });
    }

    private static SKRect? TryParseViewport(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null) return null;

            float? w = TryParsePx(root.Attribute("width")?.Value);
            float? h = TryParsePx(root.Attribute("height")?.Value);
            if (w is > 0 && h is > 0)
                return SKRect.Create(0, 0, w.Value, h.Value);

            var attr = root.Attribute("viewBox")?.Value;
            if (string.IsNullOrWhiteSpace(attr)) return null;
            var parts = attr.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4) return null;
            float vbW = float.Parse(parts[2], CultureInfo.InvariantCulture);
            float vbH = float.Parse(parts[3], CultureInfo.InvariantCulture);
            return vbW > 0 && vbH > 0 ? SKRect.Create(0, 0, vbW, vbH) : null;
        }
        catch
        {
            return null;
        }
    }

    private static float? TryParsePx(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim();
        if (raw.EndsWith('%')) return null;
        if (raw.EndsWith("px", StringComparison.OrdinalIgnoreCase)) raw = raw[..^2].Trim();
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) && val > 0 ? val : null;
    }

    internal static SKColor ParseColor(string color)
    {
        if (color.Length != 7 || color[0] != '#' || !color.AsSpan(1).ToArray().All(Uri.IsHexDigit))
            throw new ArgumentException("Colors must use #RRGGBB.", nameof(color));
        return SKColor.Parse(color);
    }
}
