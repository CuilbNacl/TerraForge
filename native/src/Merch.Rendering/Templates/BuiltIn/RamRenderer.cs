using Merch.Core;
using SkiaSharp;
using static Merch.Rendering.Templates.BuiltIn.TemplateArtwork;

namespace Merch.Rendering.Templates.BuiltIn;

internal static class RamRenderer
{
    private const int Split = 196;
    private const int WhiteWidth = 807;
    private const int BackBarWidth = 353;

    internal static RenderResult? Render(TemplateArtwork art)
    {
        var doc = art.Document;
        float sx = art.Sx, sy = art.Sy;
        using var color = Raster.Draw(Split, art.Height, canvas =>
        {
            art.DrawSvg(canvas, "ai1-color.svg");
            canvas.Save();
            canvas.ClipRect(SKRect.Create(Split, 1400));
            SvgTemplateRenderer.DrawCached(canvas, art.Asset("ai1-white-deco.svg"), art.Width, art.Height, art.Top, art.Bottom, doc.BarTopTextColor);
            canvas.Translate(17.5f * sx, Y(301));
            canvas.RotateDegrees(90);
            var topInk = Color(doc.BarTopTextColor);
            art.Fonts.DrawShapedText(canvas, art.Shape(doc.SideLabelBold, 4.6f * sy, 750, 1.2f), 0, 0, topInk);
            float boldWidth = doc.SideLabelBold.Length == 0 ? 0 : art.Shape(doc.SideLabelBold + " ", 4.6f * sy, 750, 1.2f).Width;
            art.Fonts.DrawShapedText(canvas, art.Shape(doc.SideLabelLight, 4.6f * sy, 350, 1.2f), boldWidth, 0, topInk);
            canvas.Restore();

            canvas.Save();
            canvas.ClipRect(new SKRect(0, 1400, Split, art.Height));
            SvgTemplateRenderer.DrawCached(canvas, art.Asset("ai1-white-deco.svg"), art.Width, art.Height, art.Top, art.Bottom, doc.BarBottomTextColor);
            var ink = Color(doc.BarBottomTextColor);
            Rotated(canvas, doc.CopyrightText, 10.2f * sx, Y(145), 4.1f, 600, 1.2f, ink);
            Rotated(canvas, doc.ClassText, 15.5f * sx, Y(64.75f), 4.8031f, 600, 0.8f, ink);
            Rotated(canvas, doc.FactionText, 10.333f * sx, Y(64.9746f), 4.8031f, 700, 0.8f, ink);
            canvas.Restore();
        });

        using var whiteArt = art.Surface(canvas =>
        {
            // ai1-white-deco diagonal slashes stop inside the left color strip (SVG renders AA through x=198 in Svg.Skia).
            // Clip white deco at x=200 (safely before the first real white arrow at x=240.7) so zero white sliver leaks.
            canvas.Save();
            canvas.ClipRect(new SKRect(Split + 4, 0, art.Width, art.Height));
            art.DrawSvg(canvas, "ai1-white-deco.svg");
            canvas.Restore();
            canvas.ClipRect(new SKRect(Split, 0, art.Width, art.Height));
            var ink = SKColors.White;
            Rotated(canvas, doc.TopLabel1, 32.5957f * sx, Y(328.3901f), 5.132f, 650, 0.8f, ink);
            Rotated(canvas, doc.TopLabel2, 28.4736f * sx, Y(328.5435f), 3.3976f, 500, 1.2f, ink);
            Rotated(canvas, $"[ {doc.CharacterName} ]", 28.4023f * sx, Y(306.8579f), 7.1252f, 650, 1.5f, ink);

            const float codeSize = 3.5426f;
            var code = art.Shape(doc.CodeText, codeSize * sy, 600, 0.8f);
            var alter = doc.AlterSubName.Trim();
            var display = alter.Length == 0 ? doc.EnglishName : $"{doc.EnglishName} {alter}";
            var name = art.Shape(display, 12 * sy * doc.TextScale, 650, 2.5f);
            float bottom = Y(157.1673f - 123.623f);
            float codeTop = bottom - code.Width;
            float top = Math.Max(580, Math.Min(Y(157.1673f), codeTop + code.Width / 3 - name.Width));
            using var rule = new SKPaint { Color = ink, StrokeWidth = 0.5f * sx, IsAntialias = true };
            canvas.DrawLine(28.4026f * sx, top, 28.4026f * sx, bottom, rule);
            canvas.DrawLine(32.5954f * sx, top, 32.5954f * sx, Math.Max(top, codeTop - 10), rule);
            DrawRun(canvas, name, 35.1426f * sx, top, ink);
            DrawRun(canvas, code, 29.8809f * sx, codeTop, ink);
        });
        using var white = art.PreviewOnly ? null : Raster.Crop(whiteArt, Split, WhiteWidth);

        using var character = art.Surface(canvas =>
        {
            art.DrawSvg(canvas, "ai2.svg", doc.LogoColor);
            DrawBarcode(canvas, 102.277f * sx, Y(328.471f));
            DrawLogo(canvas, false);
            art.DrawPortrait(canvas);
        });

        if (art.IsDragPreview) return art.CompletePreview([character], color, whiteArt);
        bool hasBackImage = !doc.BackImageBytes.IsEmpty && doc.BackImageOpacity > 0;
        using var back = art.Surface(canvas =>
        {
            if (doc.HasPortrait)
            {
                using var mask = art.Surface(surface => art.DrawPortrait(surface, mirrored: true));
                using var silhouette = art.Surface(surface =>
                {
                    surface.DrawBitmap(mask, 0, 0);
                    art.VerticalGradient(surface, Color(art.Top), Color(art.Bottom), SKBlendMode.SrcIn);
                    if (!hasBackImage)
                        return;

                    using var secondary = art.Surface(DrawBackImage);
                    using var luminosity = new SKPaint { BlendMode = SKBlendMode.Luminosity };
                    surface.DrawBitmap(secondary, 0, 0, luminosity);
                    using var clip = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    surface.DrawBitmap(mask, 0, 0, clip);
                });
                using var opacity = new SKPaint { Color = SKColors.White.WithAlpha(AlphaByte(doc.BackSilhouetteOpacity)) };
                canvas.DrawBitmap(silhouette, 0, 0, opacity);
            }
            else if (hasBackImage)
                DrawBackImage(canvas);

            canvas.Save();
            canvas.ClipRect(SKRect.Create(BackBarWidth, art.Height));
            SvgTemplateRenderer.DrawCached(canvas, art.Asset("ai3.svg"), art.Width, art.Height, art.Top, art.Bottom, doc.LogoColor,
                (c, bmp) => art.DrawMirrored(c, bmp));
            canvas.Restore();
            DrawWatermark(canvas, art);
            DrawBarcode(canvas, art.Width - 120.217f * sx, Y(328.439f));
            DrawLogo(canvas, true);
        });

        return art.Complete(character, color, white ?? whiteArt, back, whiteX: Split, previewWhite: whiteArt);

        void DrawBackImage(SKCanvas canvas)
        {
            using var opacity = new SKPaint { Color = SKColors.White.WithAlpha(AlphaByte(doc.BackImageOpacity)) };
            art.DrawPortraitImage(canvas, doc.BackImageBytes,
                transform: (doc.BackImageScale, doc.BackImageX, doc.BackImageY), paint: opacity);
        }

        float Y(float point) => art.Height - point * sy;

        void DrawRun(SKCanvas canvas, Fonts.ShapedRun run, float x, float y, SKColor ink)
        {
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(90);
            art.Fonts.DrawShapedText(canvas, run, 0, 0, ink);
            canvas.Restore();
        }

        void Rotated(SKCanvas canvas, string text, float x, float y, float size, float weight, float tracking, SKColor ink)
            => DrawRun(canvas, art.Shape(text, size * sy, weight, tracking), x, y, ink);

        void DrawBarcode(SKCanvas canvas, float x, float y)
        {
            var modules = Code128.Encode(doc.BarcodeSyncEnglish ? doc.EnglishName : doc.BarcodeText);
            using var paint = new SKPaint { Color = Color(doc.BarcodeColor), IsAntialias = true };
            for (int i = 0; i < modules.Count; i++)
            {
                float h = modules[i] * 6;
                if (i % 2 == 0)
                    canvas.DrawRect(x, y, 17.916f * sx, h, paint);
                y += h;
            }
        }

        void DrawLogo(SKCanvas canvas, bool backSide)
        {
            float cx = backSide ? 176 : 1029;
            const float cy = 2630;
            canvas.Save();
            canvas.Translate(cx + doc.LogoX, cy + doc.LogoY);
            canvas.RotateDegrees(doc.LogoRotation);
            switch (doc.LogoMode)
            {
                case LogoMode.Default:
                    canvas.Scale(doc.LogoScale);
                    if (backSide)
                        canvas.Scale(-1, 1);
                    canvas.Translate(-1029, -cy);
                    using (var logo = art.Svg("logo-arknights.svg", doc.LogoColor))
                    {
                        var ink = InkRect(logo, art.Bounds, art.Asset("logo-arknights.svg"));
                        float left = backSide ? 1029 - ink.Right : ink.Left - 1029;
                        TrackRam(SKRect.Create(left, ink.Top - cy, ink.Width, ink.Height), doc.LogoScale);
                        canvas.DrawBitmap(logo, 0, 0);
                    }
                    break;
                case LogoMode.Image when !doc.CustomLogoBytes.IsEmpty:
                {
                    var customBytes = doc.CustomLogoBytes.ToArray();
                    using var image = IsSvgBytes(customBytes)
                        ? SvgTemplateRenderer.RenderXml(System.Text.Encoding.UTF8.GetString(customBytes), 380, 380, art.Top, art.Bottom, "#FFFFFF")
                        : SKBitmap.Decode(customBytes) ?? throw new InvalidDataException("Invalid custom logo image.");
                    float fit = Math.Min(220f / image.Width, 380f / image.Height) * doc.LogoScale;
                    float w = fit * image.Width, h = fit * image.Height;
                    using var tint = doc.LogoTintImage ? SKColorFilter.CreateBlendMode(Color(doc.LogoColor), SKBlendMode.SrcIn) : null;
                    using var paint = new SKPaint { ColorFilter = tint };
                    var target = SKRect.Create(-w / 2, -h / 2, w, h);
                    TrackRam(InkRect(image, target), 1);
                    Raster.PaintBitmap(canvas, image, target, paint);
                    break;
                }
                case LogoMode.Text when !string.IsNullOrWhiteSpace(doc.LogoText):
                    canvas.RotateDegrees(90);
                    var run = art.Shape(doc.LogoText, 72 * doc.LogoScale, 700);
                    float baseline = art.Fonts.MiddleBaseline(run);
                    if (!art.IsDragPreview)
                    {
                        var bounds = art.Fonts.InkBounds(run);
                        bounds.Offset(-run.Width / 2, baseline);
                        TrackRam(bounds, 1);
                    }
                    art.Fonts.DrawShapedText(canvas, run, -run.Width / 2, baseline, Color(doc.LogoColor));
                    break;
            }
            canvas.Restore();

            void TrackRam(SKRect local, float scale)
            {
                float x = cx + doc.LogoX, y = cy + doc.LogoY;
                art.TrackLogo(SKRect.Create(x + local.Left * scale, y + local.Top * scale,
                    local.Width * scale, local.Height * scale), x, y, 1, 1, backSide, rotation: true);
            }
        }
    }

    private static void DrawWatermark(SKCanvas canvas, TemplateArtwork art)
    {
        var doc = art.Document;
        if (string.IsNullOrWhiteSpace(doc.WatermarkText) || doc.WatermarkOpacity <= 0)
            return;
        var ink = Color(doc.WatermarkColor);
        var run = art.Shape(doc.WatermarkText, 440 * doc.WatermarkScale, 800, doc.WatermarkLetterSpacing);
        using var watermark = Raster.Draw(BackBarWidth, art.Height, surface =>
        {
            DrawText(surface, 0);
            if (doc.WatermarkHatched)
            {
                using var stripes = Raster.Draw(BackBarWidth, art.Height, layer =>
                {
                    using var pen = new SKPaint
                    {
                        Color = ink, StrokeWidth = doc.WatermarkStripeWidth, IsAntialias = true, Style = SKPaintStyle.Stroke
                    };
                    using var lines = new SKPath();
                    float step = Math.Max(4, doc.WatermarkStripeSpacing) * MathF.Sqrt(2);
                    for (float y = -BackBarWidth; y <= art.Height + BackBarWidth; y += step)
                    {
                        lines.MoveTo(0, y);
                        lines.LineTo(BackBarWidth, y - BackBarWidth);
                    }
                    layer.DrawPath(lines, pen);
                });
                using var blend = new SKPaint { BlendMode = SKBlendMode.SrcIn };
                surface.DrawBitmap(stripes, 0, 0, blend);
                if (doc.WatermarkOutline)
                    DrawText(surface, 3.5f);
            }
            Gradient(surface, SKRect.Create(BackBarWidth, art.Height), new(), new(0, art.Height),
                [Mask(art.Top), Mask(art.Bottom)], [0, 1], SKBlendMode.DstIn);
        });
        canvas.DrawBitmap(watermark, 0, 0);

        void DrawText(SKCanvas surface, float stroke)
        {
            surface.Save();
            surface.Translate(200 + doc.WatermarkX, art.Height / 2f + doc.WatermarkY);
            if (doc.WatermarkMirrored)
                surface.Scale(-1, 1);
            surface.RotateDegrees(90);
            art.Fonts.DrawShapedText(surface, run, -run.Width / 2, art.Fonts.MiddleBaseline(run), ink, stroke);
            surface.Restore();
        }

        SKColor Mask(string hex)
        {
            var tint = Color(hex);
            float luminance = (0.299f * tint.Red + 0.587f * tint.Green + 0.114f * tint.Blue) / 255;
            return SKColors.Black.WithAlpha(AlphaByte(luminance * doc.WatermarkOpacity));
        }
    }

    private static byte AlphaByte(float value) => (byte)MathF.Floor(Math.Clamp(value, 0, 1) * 255 + 0.5f);
}
