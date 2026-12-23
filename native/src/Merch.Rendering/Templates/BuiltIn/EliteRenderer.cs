using Merch.Core;
using Merch.Rendering.Fonts;
using SkiaSharp;
using static Merch.Rendering.Templates.BuiltIn.TemplateArtwork;

namespace Merch.Rendering.Templates.BuiltIn;

internal static class EliteRenderer
{
    internal static RenderResult? Render(TemplateArtwork art)
    {
        var doc = art.Document;
        float px = art.Px, py = art.Py, sx = art.Sx, sy = art.Sy;
        float split = MathF.Floor(828 * py + 0.5f);
        var panel = new SKRect(0, split, art.Width, art.Height);
        var stripColor = Color(doc.EliteTopStripColor);

        using var character = art.Surface(canvas =>
        {
            Fill(canvas, panel, art.Theme);
            art.DrawPortrait(canvas);
        });
        using var color = art.Surface(canvas =>
        {
            art.DrawSvg(canvas, "elite-front-color.svg", bottom: art.Top);
            Fill(canvas, SKRect.Create(94 * px, 874 * py), stripColor);
            art.DrawNoiseBar(canvas, SKRect.Create(70 * px, 0, 25 * px, 875 * py));
        });
        using var white = art.Surface(canvas =>
        {
            art.DrawSvg(canvas, "elite-front-white.svg", bottom: art.Top);
            string english = Default(doc.EnglishName, "MON3TR").Trim().ToUpperInvariant();
            string sub = doc.AlterSubName.Trim().ToUpperInvariant();
            float x = 62.3623f * sx;
            float y = (294.803f - 184.9438f) * sy;
            float right = (137.48f - 3.4016f) * sx;
            float max = right - x;
            const float tracking = -0.031f;
            float mainSize = 21.3941f * sy * doc.TextScale;
            ShapedRun ShapeMain(float size) => art.Fonts.ShapeAndMeasure(english, art.FontPath(Bebas), size,
                null, MathF.Round(tracking * size * 100) / 100 / size);
            var main = ShapeMain(mainSize);
            if (main.Width > max)
                main = ShapeMain(main.SizePx * max / main.Width);

            if (sub.Length == 0)
                art.Fonts.DrawShapedText(canvas, main, x, y, SKColors.White);
            else
            {
                var secondary = art.Fonts.ShapeAndMeasure(sub, art.FontPath("BebasNeue-Bold.otf"), 10 * sy);
                float maxSub = max * 0.84f;
                if (secondary.Width > maxSub)
                    secondary = art.Fonts.ShapeAndMeasure(sub, secondary.FontPath, secondary.SizePx * maxSub / secondary.Width);
                var bounds = art.Fonts.InkBounds(secondary);
                float ascent = bounds.Top == 0 ? secondary.SizePx * 0.72f : -bounds.Top;
                float descent = bounds.Bottom == 0 ? 4 * py : bounds.Bottom;
                float left = right - secondary.Width;
                using var masked = art.Surface(surface =>
                {
                    art.Fonts.DrawShapedText(surface, main, x, y, SKColors.White);
                    Fill(surface, SKRect.Create(left - 10 * px, y - ascent - 8 * py, secondary.Width + 34 * px,
                        ascent + descent + 28 * py), SKColors.Black, SKBlendMode.DstOut);
                });
                canvas.DrawBitmap(masked, 0, 0);
                art.Fonts.DrawShapedText(canvas, secondary, left, y, SKColors.White);
            }

            art.Meta(canvas, $"STAFF - {Default(doc.BadgeDataNo, "R003").Trim()}", 3.5058f * sy, 500,
                62.3623f * sx, (294.803f - 172.834f) * sy);
            string barcode = Default(doc.BarcodeSyncEnglish ? doc.EnglishName : doc.BarcodeText, "MON3TR");
            art.Barcode39(canvas, barcode, 62.49f * sx, 123.31f * sy, 3.96f * sy, 3.8f * px,
                right - 62.49f * sx, SKColors.White);
        });
        using var overlay = art.Surface(canvas =>
        {
            DrawGradient(canvas, art, panel, false);
            canvas.DrawBitmap(color, 0, 0);
            canvas.DrawBitmap(white, 0, 0);
        });
        if (art.IsDragPreview) return art.CompletePreview([character], overlay);
        using var backBase = art.Surface(canvas =>
        {
            Fill(canvas, panel, art.Theme);
            if (doc.HasPortrait)
                art.DrawAlphaTinted(canvas, surface => art.DrawPortrait(surface, mirrored: true),
                    surface => Fill(surface, art.Bounds, art.Theme, SKBlendMode.SrcIn));
        });
        using var backTop = art.Surface(canvas =>
        {
            Fill(canvas, SKRect.Create(art.Width - 94 * px, 0, 94 * px, 874 * py), stripColor);
            art.DrawNoiseBar(canvas, SKRect.Create(1180 * px, 0, 25 * px, 875 * py));
            art.DrawSvg(canvas, "elite-back-deco.svg", bottom: art.Top);
            string dubai = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "DUBAI-MEDIUM.TTF");
            var staff = Path.IsPathFullyQualified(dubai) && File.Exists(dubai)
                ? art.Fonts.ShapeAndMeasure("STAFF only", dubai, 28.4f * py)
                : art.Shape("STAFF only", 28.4f * py, 500);
            art.Fonts.DrawShapedText(canvas, staff, 270.3f * px, 1208.4f * py, SKColors.White);
            art.DrawFactionLogo(canvas, 388 * px, 1607.4f * py, 397 * py, elite: true);
        });
        using var opaque = art.PreviewOnly ? null : art.Surface(canvas =>
        {
            canvas.DrawBitmap(backBase, 0, 0);
            canvas.DrawBitmap(backTop, 0, 0);
        });
        using var back = art.Surface(canvas =>
        {
            canvas.DrawBitmap(backBase, 0, 0);
            DrawGradient(canvas, art, panel, true);
            canvas.DrawBitmap(backTop, 0, 0);
        });
        return art.Complete(character, color, white, back, overlay, opaque);
    }

    private static void DrawGradient(SKCanvas canvas, TemplateArtwork art, SKRect panel, bool mirror)
    {
        var doc = art.Document;
        if (doc.GradOpacity <= 0)
            return;
        float x1 = 13 * art.Px, x2 = 1260 * art.Px;
        var tint = Color(doc.GradColorBottom);
        var transparent = tint.WithAlpha(0);
        var opaque = tint.WithAlpha((byte)MathF.Floor(Math.Clamp(doc.GradOpacity, 0, 1) * 255 + 0.5f));
        Gradient(canvas, panel, new(mirror ? art.Width - x1 : x1, 854 * art.Py),
            new(mirror ? art.Width - x2 : x2, 2427 * art.Py),
            [transparent, transparent, opaque, opaque], [0, 0.5885f, 0.9914f, 1]);
    }
}
