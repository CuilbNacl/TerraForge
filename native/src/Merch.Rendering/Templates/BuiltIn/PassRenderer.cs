using System.Text.RegularExpressions;
using Merch.Core;
using SkiaSharp;
using static Merch.Rendering.Templates.BuiltIn.TemplateArtwork;

namespace Merch.Rendering.Templates.BuiltIn;

internal static partial class PassRenderer
{
    private static readonly object DecoCacheGate = new();
    private static (string Key, long Ticks, long Length, string Color, string White)? _decoCache;

    internal static RenderResult? Render(TemplateArtwork art, bool pass2)
    {
        var doc = art.Document;
        float px = art.Px, py = art.Py;
        float split = MathF.Floor(1417 * py + 0.5f);
        string english = Default(doc.EnglishName, "KESTREL").ToUpperInvariant();
        string code = Default(doc.CodeText, "ARKNIGHTS - SG12");
        string faction = Default(doc.FactionText, "RHODES ISLAND");
        string barcode = doc.BarcodeSyncEnglish ? english : Default(doc.BarcodeText, english);
        var ink = pass2 ? SKColors.Black : Color(doc.Pass1BarcodeSyncTheme ? art.Top : Default(doc.Pass1BarcodeColor ?? "", art.Top));
        var (colorSvg, whiteSvg, decoKey) = LoadSplitFrontDeco(art.Asset("pass1-front-deco.svg"));
        var panel = new SKRect(0, split, art.Width, art.Height);

        using var character = art.Surface(canvas =>
        {
            if (pass2)
                art.DrawPortraitImage(canvas, doc.BackgroundAsset);
            art.DrawPortrait(canvas);
            if (!pass2)
                art.DrawFrontForeground(canvas, DrawCharacterPanel);
        });
        void DrawCharacterPanel(SKCanvas canvas)
        {
            Fill(canvas, panel, art.Theme);
            canvas.Save();
            canvas.ClipRect(panel);
            art.DrawFactionLogo(canvas, 715 * px, 1945 * py, 880 * py, elite: false);
            canvas.Restore();
        }

        using var color = art.Surface(canvas =>
        {
            DrawDeco(canvas, art, colorSvg, $"{decoKey}|color");
            art.DrawNoiseBar(canvas, SKRect.Create(225 * px, 1419 * py, 26 * px, 1038 * py));
            DrawBarcode(canvas, 0, 195 * px);
        });
        using var white = art.Surface(canvas =>
        {
            DrawDeco(canvas, art, whiteSvg, $"{decoKey}|white");
            art.InlineName(canvas, english, doc.AlterSubName.Trim().ToUpperInvariant(),
                171 * py * doc.TextScale, 104.17f * py * doc.TextScale, -0.031f, 910 * px, 274 * px, 1552 * py);
            art.Meta(canvas, code, Round(29 * py), 700, 274 * px, 1599 * py);
            art.Meta(canvas, "STAFF", Round(30 * py), 700, 274 * px, 1650 * py);
            art.DrawClassIcon(canvas, doc.ClassText);
            art.Meta(canvas, $"{Default(doc.ClassText, "GUARD")} / {faction}", Round(34 * py), 300, 274 * px, 2338 * py);
        });
        using var overlay = art.Surface(canvas =>
        {
            DrawGradient(canvas, art, split, false);
            art.DrawSurface(canvas, color);
            art.DrawSurface(canvas, white);
        });
        if (art.IsDragPreview) return art.CompletePreview([character], overlay);
        using var back = art.Surface(canvas =>
        {
            if (doc.HasPortrait)
                art.DrawAlphaTinted(canvas, surface => art.DrawPortrait(surface, mirrored: true),
                    surface => Fill(surface, art.Bounds, art.Theme, SKBlendMode.SrcIn));

            if (!pass2)
            {
                Fill(canvas, new SKRect(0, split, 1024 * px, art.Height), art.Theme);
                DrawGradient(canvas, art, split, true);
            }
            Fill(canvas, new SKRect(1050 * px, split, art.Width, art.Height), SKColors.White);
            art.DrawNoiseBar(canvas, SKRect.Create(1024 * px, 1419 * py, 26 * px, 1038 * py));
            SvgTemplateRenderer.DrawCached(canvas, art.Asset(pass2 ? "pass2-back-deco.svg" : "pass1-back-deco.svg"),
                art.SurfaceWidth, art.SurfaceHeight, art.Top, art.Top, "#ffffff", (c, bmp) => art.DrawMirrored(c, bmp));

            string meta = $"{Default(doc.ClassText, "VANGUARD")} / {faction}";
            if (pass2)
            {
                canvas.Save();
                canvas.Translate((593.5f + doc.BackTextX) * px, (1257.5f + doc.BackTextY) * py);
                canvas.Scale(doc.BackTextScale);
                canvas.Translate(-301.5f * px, -48.5f * py);
                using var block = art.Svg("pass2-back-text.svg", bottom: art.Top, width: 639, height: 97);
                art.DrawTransformedLogo(canvas, 301.5f * px, 48.5f * py, InkRect(block, SKRect.Create(639 * px, 97 * py)), true,
                    () => Raster.PaintBitmap(canvas, block, SKRect.Create(639 * px, 97 * py)));
                art.Meta(canvas, meta, Round(34 * py), 300, 0, 61.5f * py);
                canvas.Restore();
            }
            else
                art.Meta(canvas, meta, Round(34 * py), 300, 80.3f * px, 1720 * py);
            DrawBarcode(canvas, art.Width - 165 * px, 1080 * px);
        });
        return art.Complete(character, color, white, back, overlay);

        void DrawBarcode(SKCanvas canvas, float x, float textX)
        {
            float bottom = 2386 * py;
            art.Barcode39(canvas, barcode, x, bottom, 165 * px, 6.8f * py, 968 * py, ink, vertical: true);
            canvas.Save();
            canvas.Translate(textX, bottom);
            canvas.RotateDegrees(90);
            var run = art.Shape(code, Round(29 * px), 700);
            art.Fonts.DrawShapedText(canvas, run, -run.Width, art.Fonts.MiddleBaseline(run), ink);
            canvas.Restore();
        }
    }

    private static float Round(float value) => MathF.Floor(value + 0.5f);

    private static void DrawGradient(SKCanvas canvas, TemplateArtwork art, float split, bool mirror)
    {
        var doc = art.Document;
        if (doc.GradOpacity <= 0)
            return;
        var tint = Color(doc.GradColorBottom);
        var transparent = tint.WithAlpha(0);
        float startX = 27 * art.Px;
        Gradient(canvas, new SKRect(mirror ? 0 : Round(225 * art.Px), split,
                mirror ? Round(1024 * art.Px) : art.Width, art.Height),
            new(mirror ? art.Width - startX : startX, 1416 * art.Py), new(mirror ? 0 : art.Width, art.Height),
            [transparent, transparent, tint.WithAlpha((byte)Round(Math.Clamp(doc.GradOpacity, 0, 1) * 255))],
            [0, 0.4f, 1]);
    }

    private static void DrawDeco(SKCanvas canvas, TemplateArtwork art, string svg, string cacheKey)
        => SvgTemplateRenderer.DrawXmlCached(canvas, cacheKey, svg, art.SurfaceWidth, art.SurfaceHeight, art.Top, art.Bottom, "#ffffff",
            art.IsScaledSurface ? (c, bmp) => Raster.PaintBitmap(c, bmp, art.Bounds) : null);

    private static (string Color, string White, string Key) LoadSplitFrontDeco(string path)
    {
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        string key = $"{(OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full)}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        lock (DecoCacheGate)
        {
            if (_decoCache is { } hit && hit.Key == key && hit.Ticks == info.LastWriteTimeUtc.Ticks && hit.Length == info.Length)
                return (hit.Color, hit.White, key);
        }
        var (color, white) = SplitFrontDecoSvg(File.ReadAllText(full));
        lock (DecoCacheGate)
        {
            _decoCache = (key, info.LastWriteTimeUtc.Ticks, info.Length, color, white);
        }
        return (color, white, key);
    }

    private static (string Color, string White) SplitFrontDecoSvg(string svg)
    {
        var header = new List<string>();
        var color = new List<string>();
        var white = new List<string>();
        bool inChevron = false;
        foreach (string line in svg.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("<svg", StringComparison.Ordinal) || trimmed.StartsWith("<defs", StringComparison.Ordinal))
            {
                header.Add(line);
                continue;
            }
            if (trimmed == "</svg>")
                continue;
            if (trimmed.StartsWith("<g ", StringComparison.Ordinal) && trimmed.Contains("pass1-chevron-clip"))
                inChevron = true;
            if (inChevron)
            {
                color.Add(line);
                if (trimmed == "</g>")
                    inChevron = false;
                continue;
            }
            if (trimmed.Contains("M27.213 294.803L0 294.803L0 170.079L27.213 170.079Z") || RightStripText().IsMatch(trimmed))
                color.Add(line);
            else if (trimmed.Contains("fill=\"#ffffff\"") || trimmed.Contains("stroke=\"#ffffff\""))
                white.Add(line);
            else if (trimmed.StartsWith("<path", StringComparison.Ordinal))
                color.Add(line);
        }
        return (Join(color), Join(white));

        string Join(IEnumerable<string> lines) => string.Join('\n', header.Concat(lines).Append("</svg>"));
    }

    [GeneratedRegex("^<path d=\"M1(38|39|40|41)\\.\\d+\\s+1[2-6]\\d\\.")]
    private static partial Regex RightStripText();
}
