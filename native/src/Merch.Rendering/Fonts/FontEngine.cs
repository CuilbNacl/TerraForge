using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using HarfBuzzSharp;
using SkiaSharp;
using HbBuffer = HarfBuzzSharp.Buffer;
using HbFont = HarfBuzzSharp.Font;

namespace Merch.Rendering.Fonts;

public readonly record struct FontAxisValue(string Tag, float Value);
public sealed record FontAxis(string Tag, float Minimum, float Default, float Maximum);
public sealed record FontInspection(string Sha256, string FamilyName, IReadOnlyList<FontAxis> Axes);
public sealed record ShapedGlyph(uint GlyphId, uint Cluster, float XAdvance, float XOffset, float YOffset, float X, float Y);
public sealed record ShapedRun(string FontPath, float SizePx, IReadOnlyList<FontAxisValue> Axes,
    IReadOnlyList<ShapedGlyph> Glyphs, float Width);

public sealed class FontEngine : IDisposable
{
    private sealed record Entry(SKTypeface Typeface, Face Face, FontInspection Inspection) : IDisposable
    {
        public void Dispose()
        {
            Face.Dispose();
            Typeface.Dispose();
        }
    }

    private readonly Dictionary<string, Entry> _fonts = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly object _gate = new();
    private bool _disposed;

    public FontInspection InspectFont(string fontPath)
    {
        lock (_gate)
            return GetFont(fontPath).Inspection;
    }

    public ShapedRun ShapeAndMeasure(string text, string fontPath, float sizePx,
        IReadOnlyList<FontAxisValue>? axes = null, float trackingEm = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!float.IsFinite(sizePx) || sizePx <= 0 || sizePx > 10000)
            throw new ArgumentOutOfRangeException(nameof(sizePx));
        if (!float.IsFinite(trackingEm))
            throw new ArgumentOutOfRangeException(nameof(trackingEm));
        var path = Path.GetFullPath(fontPath);
        lock (_gate)
        {
            var entry = GetFont(path);
            var coordinates = Array.AsReadOnly((axes ?? []).Select(axis =>
            {
                var limits = entry.Inspection.Axes.SingleOrDefault(a => a.Tag == axis.Tag);
                if (limits is null || !float.IsFinite(axis.Value))
                    throw new ArgumentException($"Invalid axis '{axis.Tag}' for {entry.Inspection.FamilyName}.", nameof(axes));
                return axis with { Value = Math.Clamp(axis.Value, limits.Minimum, limits.Maximum) };
            }).ToArray());
            using var font = CreateFont(entry, sizePx, coordinates);
            using var buffer = new HbBuffer();
            buffer.AddUtf16(text);
            buffer.GuessSegmentProperties();
            if (text.Length != 0)
                font.Shape(buffer);
            var info = buffer.GlyphInfos;
            var positions = buffer.GlyphPositions;
            var glyphs = new ShapedGlyph[info.Length];
            float x = 0;
            float y = 0;
            for (int i = 0; i < info.Length; i++)
            {
                var position = positions[i];
                float advance = position.XAdvance / 64f;
                float xOffset = position.XOffset / 64f;
                float yOffset = position.YOffset / 64f;
                glyphs[i] = new ShapedGlyph(info[i].Codepoint, info[i].Cluster, advance, xOffset, yOffset, x + xOffset, y - yOffset);
                x += advance;
                y -= position.YAdvance / 64f;
                if (i + 1 < info.Length && info[i].Cluster != info[i + 1].Cluster)
                    x += trackingEm * sizePx;
            }

            return new ShapedRun(path, sizePx, coordinates, Array.AsReadOnly(glyphs), x);
        }
    }

    public void DrawShapedText(SKCanvas canvas, ShapedRun run, float x, float y, SKColor color)
        => DrawShapedText(canvas, run, x, y, color, strokeWidth: 0);

    internal void DrawShapedText(SKCanvas canvas, ShapedRun run, float x, float y, SKColor color, float strokeWidth)
    {
        if (run.Glyphs.Count == 0)
            return;
        lock (_gate)
        {
            var entry = GetFont(run.FontPath);
            using var paint = new SKPaint
            {
                Color = color, IsAntialias = true, StrokeWidth = strokeWidth,
                Style = strokeWidth > 0 ? SKPaintStyle.Stroke : SKPaintStyle.Fill
            };
            if (run.Axes.Count == 0)
            {
                using var font = new SKFont(entry.Typeface, run.SizePx);
                using var builder = new SKTextBlobBuilder();
                builder.AddPositionedRun(run.Glyphs.Select(g => checked((ushort)g.GlyphId)).ToArray(), font,
                    run.Glyphs.Select(g => new SKPoint(g.X, g.Y)).ToArray());
                using var blob = builder.Build();
                canvas.DrawText(blob, x, y, paint);
                return;
            }

            using var variableFont = CreateFont(entry, run.SizePx, run.Axes);
            using var outlines = new HarfBuzzOutlines();
            foreach (var glyph in run.Glyphs)
            {
                using var path = outlines.Extract(variableFont, glyph.GlyphId);
                path.Offset(x + glyph.X, y + glyph.Y);
                canvas.DrawPath(path, paint);
            }
        }
    }

    internal SKRect InkBounds(ShapedRun run)
    {
        lock (_gate)
        {
            using var font = CreateFont(GetFont(run.FontPath), run.SizePx, run.Axes);
            using var outlines = new HarfBuzzOutlines();
            var bounds = SKRect.Empty;
            foreach (var glyph in run.Glyphs)
            {
                using var path = outlines.Extract(font, glyph.GlyphId);
                if (path.IsEmpty)
                    continue;
                path.Offset(glyph.X, glyph.Y);
                bounds.Union(path.Bounds);
            }
            return bounds;
        }
    }

    internal SKRect TightGlyphBounds(ShapedRun run)
    {
        if (run.Glyphs.Count == 0)
            return SKRect.Empty;
        lock (_gate)
        {
            using var font = new SKFont(GetFont(run.FontPath).Typeface, run.SizePx);
            var bounds = SKRect.Empty;
            foreach (var glyph in run.Glyphs)
            {
                using var path = font.GetGlyphPath(checked((ushort)glyph.GlyphId));
                if (path is null || path.IsEmpty)
                    continue;
                var rect = path.TightBounds;
                rect.Offset(glyph.X, glyph.Y);
                bounds = bounds.IsEmpty ? rect : SKRect.Union(bounds, rect);
            }
            return bounds;
        }
    }

    internal float MiddleBaseline(ShapedRun run)
    {
        lock (_gate)
        {
            using var font = new SKFont(GetFont(run.FontPath).Typeface, run.SizePx);
            var metrics = font.Metrics;
            return -(metrics.Ascent + metrics.Descent) / 2;
        }
    }

    private Entry GetFont(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        path = Path.GetFullPath(path);
        if (_fonts.TryGetValue(path, out var cached))
            return cached;

        byte[] bytes = File.ReadAllBytes(path);
        using var data = SKData.CreateCopy(bytes);
        var typeface = SKTypeface.FromData(data) ?? throw new InvalidDataException($"Invalid typeface: {path}");
        try
        {
            const uint fvarTag = 0x66766172;
            byte[]? fvar = typeface.GetTableSize(fvarTag) > 0 ? typeface.GetTableData(fvarTag) : null;
            var inspection = new FontInspection(Convert.ToHexString(SHA256.HashData(bytes)), typeface.FamilyName,
                ReadAxes(fvar));
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using var blob = new Blob(pin.AddrOfPinnedObject(), bytes.Length, MemoryMode.Duplicate);
                var entry = new Entry(typeface, new Face(blob, 0), inspection);
                _fonts.Add(path, entry);
                return entry;
            }
            finally
            {
                pin.Free();
            }
        }
        catch
        {
            typeface.Dispose();
            throw;
        }
    }

    private static HbFont CreateFont(Entry entry, float size, IReadOnlyList<FontAxisValue> axes)
    {
        foreach (var axis in axes)
            if (!float.IsFinite(axis.Value) || !entry.Inspection.Axes.Any(a => a.Tag == axis.Tag))
                throw new ArgumentException($"Invalid axis '{axis.Tag}' for {entry.Inspection.FamilyName}.", nameof(axes));
        var font = new HbFont(entry.Face);
        try
        {
            int scale = Math.Max(1, (int)MathF.Round(size * 64));
            font.SetFunctionsOpenType();
            font.SetScale(scale, scale);
            if (axes.Count != 0)
                HarfBuzzOutlines.SetAxes(font, axes);
            return font;
        }
        catch
        {
            font.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<FontAxis> ReadAxes(byte[]? table)
    {
        if (table is null || table.Length == 0)
            return [];
        if (table.Length < 16)
            throw new InvalidDataException("Truncated fvar header.");
        int offset = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(8));
        int size = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(10));
        if (offset < 16 || size < 20 || offset + (long)size * count > table.Length)
            throw new InvalidDataException("Truncated fvar axis records.");
        var axes = new FontAxis[count];
        for (int i = 0; i < count; i++)
        {
            var record = table.AsSpan(offset + i * size, size);
            axes[i] = new FontAxis(Encoding.ASCII.GetString(record[..4]),
                Fixed(record[4..]), Fixed(record[8..]), Fixed(record[12..]));
        }
        return Array.AsReadOnly(axes);
    }

    private static float Fixed(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32BigEndian(bytes) / 65536f;

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var entry in _fonts.Values)
                entry.Dispose();
            _fonts.Clear();
        }
    }
}
