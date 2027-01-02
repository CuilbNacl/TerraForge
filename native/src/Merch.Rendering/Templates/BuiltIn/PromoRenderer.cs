using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering.Templates.BuiltIn;

public static class PromoRenderer
{
    public static RgbaBuffer Render(DocumentSnapshot doc, RenderResult result, string assetsRoot, AkmtTemplatePackage? externalPackage = null)
    {
        var bg = SvgTemplateRenderer.ParseColor(string.IsNullOrWhiteSpace(doc.PromoBgColor) ? "#282828" : doc.PromoBgColor);
        var layout = doc.PromoLayout;
        var spec = externalPackage?.Manifest.Promo;
        if (layout == PromoLayout.Template || !Enum.IsDefined(layout) ||
            string.Equals(spec?.Layout, "front-only", StringComparison.OrdinalIgnoreCase))
            return RenderTemplate(doc, result, assetsRoot, externalPackage, bg);

        // Split the native transparent artwork, retaining die cuts, overlays and back transmission.
        var sheet = RenderTemplate(doc, result, assetsRoot, externalPackage, SKColors.Transparent);
        bool stacked = result.Template.Id is "card" or "nameplate" ||
            string.Equals(spec?.Layout, "stacked", StringComparison.OrdinalIgnoreCase);
        int gap = Math.Clamp(spec?.GapPx ?? 0, 0, 500);
        int w = stacked ? sheet.Width : (sheet.Width - gap) / 2;
        int h = stacked ? (sheet.Height - gap) / 2 : sheet.Height;
        int bx = stacked ? 0 : sheet.Width - w;
        int by = stacked ? sheet.Height - h : 0;
        // These two native sheets have an odd dimension with the extra pixel on the second face.
        if (result.Template.Id == "ram") bx = w;
        if (result.Template.Id == "card") by = h;
        var frontRect = SKRect.Create(0, 0, w, h);
        var backRect = SKRect.Create(bx, by, sheet.Width - bx, sheet.Height - by);
        using var source = ToBitmap(sheet);
        if (layout is PromoLayout.Front or PromoLayout.Back)
        {
            var rect = layout == PromoLayout.Front ? frontRect : backRect;
            using var solo = Raster.Draw((int)rect.Width, (int)rect.Height, c =>
            {
                c.Clear(bg);
                c.DrawBitmap(source, -rect.Left, -rect.Top);
            });
            return Raster.GetBuffer(solo);
        }

        int space = Math.Max(1, (int)Math.Round(Math.Min(w, h) * 0.06));
        int offset = layout == PromoLayout.Staggered ? (int)Math.Round(h * 0.16) : 0;
        float tilt = layout == PromoLayout.Tilted ? 9 : 0;
        double rad = tilt * Math.PI / 180;
        int cellWidth = (int)Math.Ceiling(Math.Max(w, backRect.Width) * Math.Cos(rad) + Math.Max(h, backRect.Height) * Math.Sin(rad));
        int cellHeight = (int)Math.Ceiling(Math.Max(h, backRect.Height) * Math.Cos(rad) + Math.Max(w, backRect.Width) * Math.Sin(rad));
        int width = checked(cellWidth * 2 + space * 3), height = checked(cellHeight + offset + 2 * space);
        if ((long)width * height > 48_000_000) throw new InvalidOperationException("拼版尺寸过大，请使用模板原版 / Sheet too large. Use the template layout.");
        using var arranged = Raster.Draw(width, height, c =>
        {
            c.Clear(bg);
            using var edge = new SKPaint { IsAntialias = true };
            void Place(SKRect rect, int x, int y, float degrees)
            {
                // Bound linear filtering to this face, excluding the old gap and its neighbour.
                using var face = new SKBitmap();
                if (!source.ExtractSubset(face, SKRectI.Create((int)rect.Left, (int)rect.Top, (int)rect.Width, (int)rect.Height)))
                    throw new InvalidOperationException("Invalid promo face bounds.");
                using var image = SKImage.FromBitmap(face);
                c.Save();
                c.Translate(x + rect.Width / 2, y + rect.Height / 2);
                c.RotateDegrees(degrees);
                c.DrawImage(image, SKRect.Create(-rect.Width / 2, -rect.Height / 2, rect.Width, rect.Height),
                    new SKSamplingOptions(SKFilterMode.Linear), edge);
                c.Restore();
            }
            int left = space + (cellWidth - w) / 2, top = space + (cellHeight - h) / 2;
            Place(frontRect, left, top, -tilt);
            Place(backRect, left + cellWidth + space, top + offset, tilt);
        });
        return Raster.GetBuffer(arranged);
    }

    private static RgbaBuffer RenderTemplate(DocumentSnapshot doc, RenderResult result, string assetsRoot,
        AkmtTemplatePackage? externalPackage, SKColor bg)
    {
        var front = result.Preview;
        var back = result.BackPreview ?? front;
        string id = result.Template.Id.ToLowerInvariant();
        string tplDir = Path.Combine(assetsRoot, "templates");

        using var frontBmp = ToBitmap(front);
        using var backBmp = ToBitmap(back);

        if (id == "card")
            return RenderMaskedPromo(tplDir, "card-promo-mask.png", "card-promo-overlay.png",
                1983, 2551, bg, frontBmp, backBmp, backX: 0, backY: 1275);

        if (id == "badge")
            return RenderMaskedPromo(tplDir, "badge-promo-mask.png", "badge-promo-overlay.png",
                2740, 2150, bg, frontBmp, backBmp, backX: 1370, backY: 0);

        if (id == "nameplate")
            return RenderNameplatePromo(bg, frontBmp, backBmp, doc.NameplateHasHole);

        if (id == "floppy")
            return RenderContourSideBySide(TemplateContours.Floppy, 2220, 2315, 4441, 2315, 2221,
                bg, frontBmp, backBmp, fillRecessedBase: true);

        if (id == "hangtag")
            return RenderContourSideBySide(TemplateContours.Hangtag, 2102, 2457, 4205, 2457, 2103,
                bg, frontBmp, backBmp, fillRecessedBase: false);

        if (id is "pass1" or "pass2" or "endfield" or "elite" or "as25" or "skinpass")
        {
            using var bgSrc = (id is "pass2" or "endfield" or "as25") && !doc.BackgroundAsset.IsEmpty
                ? DecodePromoBackground(doc.BackgroundAsset)
                : null;
            return RenderPassPromo(tplDir, bg, frontBmp, backBmp, bgSrc, doc);
        }

        if (id == "ram")
            return RenderRamPromo(tplDir, bg, frontBmp, backBmp);

        // External .akmt promo honoring v1.6/v2 layout (side-by-side / stacked / front-only), gapPx,
        // maskAsset, overlayAsset, optional frosted baseAlpha, and optional backBackgroundPassThrough.
        var spec = externalPackage?.Manifest.Promo;
        string layout = (spec?.Layout ?? "side-by-side").ToLowerInvariant();
        int gap = Math.Clamp(spec?.GapPx ?? 0, 0, 500);
        int pw = layout == "front-only" ? frontBmp.Width : layout == "stacked" ? Math.Max(frontBmp.Width, backBmp.Width) : frontBmp.Width + backBmp.Width + gap;
        int ph = layout == "stacked" ? frontBmp.Height + backBmp.Height + gap : Math.Max(frontBmp.Height, backBmp.Height);
        using var extMaskBmp = externalPackage is not null && !string.IsNullOrWhiteSpace(spec?.MaskAsset)
            && externalPackage.Assets.TryGetValue(spec.MaskAsset.Replace('\\', '/').TrimStart('/'), out var mBytes)
            ? SKBitmap.Decode(mBytes)
            : null;
        using var extPassBg = spec?.BackBackgroundPassThrough == true && !doc.BackgroundAsset.IsEmpty
            ? DecodePromoBackground(doc.BackgroundAsset)
            : null;
        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            if (extMaskBmp is not null && spec is { BaseAlpha: > 0 })
            {
                using var basePaint = new SKPaint { Color = SKColors.White.WithAlpha(spec.BaseAlpha) };
                Raster.PaintBitmap(c, extMaskBmp, SKRect.Create(pw, ph), basePaint);
            }
            using var cards = Raster.Draw(pw, ph, cc =>
            {
                cc.DrawBitmap(frontBmp, 0, 0);
                int backX = layout == "stacked" ? 0 : frontBmp.Width + gap;
                int backY = layout == "stacked" ? frontBmp.Height + gap : 0;
                if (layout != "front-only")
                {
                    if (extPassBg is not null && extPassBg.Width > 0 && extPassBg.Height > 0)
                    {
                        int fw = frontBmp.Width, fh = frontBmp.Height;
                        float scale = (fh / (float)extPassBg.Height) * doc.PortraitScale;
                        float dw = extPassBg.Width * scale, dh = extPassBg.Height * scale;
                        float dx = (fw - dw) / 2f + doc.PortraitX;
                        float dy = (fh - dh) / 2f + doc.PortraitY;
                        cc.Save();
                        cc.ClipRect(SKRect.Create(backX, backY, fw, fh));
                        cc.Translate(backX + fw, backY);
                        cc.Scale(-1, 1);
                        using var p = new SKPaint { Color = SKColors.White.WithAlpha((byte)MathF.Round(Math.Clamp(doc.Pass2BgOpacity, 0.1f, 1f) * 255f)) };
                        Raster.PaintBitmap(cc, extPassBg, SKRect.Create(dx, dy, dw, dh), p);
                        cc.Restore();
                    }
                    cc.DrawBitmap(backBmp, backX, backY);
                }
                if (extMaskBmp is not null)
                {
                    using var dstIn = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    Raster.PaintBitmap(cc, extMaskBmp, SKRect.Create(pw, ph), dstIn);
                }
            });
            c.DrawBitmap(cards, 0, 0);
            if (externalPackage is not null && !string.IsNullOrWhiteSpace(spec?.OverlayAsset)
                && externalPackage.Assets.TryGetValue(spec.OverlayAsset.Replace('\\', '/').TrimStart('/'), out var oBytes))
            {
                using var oBmp = SKBitmap.Decode(oBytes);
                if (oBmp is not null) Raster.PaintBitmap(c, oBmp, SKRect.Create(pw, ph));
            }
        });
        return Raster.GetBuffer(bmp);
    }

    private static RgbaBuffer RenderRamPromo(string tplDir, SKColor bg, SKBitmap front, SKBitmap back)
    {
        using var mask = SKBitmap.Decode(Path.Combine(tplDir, "promo-mask.png"));
        using var overlay = SKBitmap.Decode(Path.Combine(tplDir, "promo-overlay.png"));
        int pw = 2409, ph = 2929;
        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            if (mask is not null) c.DrawBitmap(mask, 0, 0);
            using var cards = Raster.Draw(pw, ph, cc =>
            {
                cc.DrawBitmap(front, 0, 0);
                cc.DrawBitmap(back, 1204, 0);
                if (overlay is not null)
                {
                    using var dstIn = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    cc.DrawBitmap(overlay, 0, 0, dstIn);
                }
            });
            c.DrawBitmap(cards, 0, 0);
            if (mask is not null)
            {
                using var sheen = new SKPaint { BlendMode = SKBlendMode.Screen, Color = SKColors.White.WithAlpha(36) };
                c.DrawBitmap(mask, 0, 0, sheen);
            }
        });
        return Raster.GetBuffer(bmp);
    }

    private static RgbaBuffer RenderPassPromo(string tplDir, SKColor bg, SKBitmap front, SKBitmap back, SKBitmap? pass2Bg, DocumentSnapshot doc)
    {
        using var mask = SKBitmap.Decode(Path.Combine(tplDir, "pass1-promo-mask.png"));
        using var overlay = SKBitmap.Decode(Path.Combine(tplDir, "pass1-promo-overlay.png"));
        int pw = mask?.Width ?? 2551;
        int ph = mask?.Height ?? 2457;
        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            if (mask is not null)
            {
                using var basePaint = new SKPaint { Color = SKColors.White.WithAlpha(41) };
                c.DrawBitmap(mask, 0, 0, basePaint);
            }
            using var cards = Raster.Draw(pw, ph, cc =>
            {
                cc.DrawBitmap(front, 0, 0);
                if (pass2Bg is not null && pass2Bg.Width > 0 && pass2Bg.Height > 0)
                {
                    int w = front.Width, h = front.Height;
                    float scale = (h / (float)pass2Bg.Height) * doc.PortraitScale;
                    float dw = pass2Bg.Width * scale, dh = pass2Bg.Height * scale;
                    float dx = (w - dw) / 2f + doc.PortraitX;
                    float dy = (h - dh) / 2f + doc.PortraitY;
                    cc.Save();
                    cc.ClipRect(SKRect.Create(1276, 0, w, h));
                    cc.Translate(1276 + w, 0);
                    cc.Scale(-1, 1);
                    using var p = new SKPaint { Color = SKColors.White.WithAlpha((byte)MathF.Round(Math.Clamp(doc.Pass2BgOpacity, 0.1f, 1f) * 255f)) };
                    Raster.PaintBitmap(cc, pass2Bg, SKRect.Create(dx, dy, dw, dh), p);
                    cc.Restore();
                }
                cc.DrawBitmap(back, 1276, 0);
                if (mask is not null)
                {
                    using var dstIn = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    cc.DrawBitmap(mask, 0, 0, dstIn);
                }
            });
            c.DrawBitmap(cards, 0, 0);
            if (overlay is not null) c.DrawBitmap(overlay, 0, 0);
        });
        return Raster.GetBuffer(bmp);
    }

    private static RgbaBuffer RenderMaskedPromo(string tplDir, string maskFile, string overlayFile,
        int fallbackW, int fallbackH, SKColor bg, SKBitmap front, SKBitmap back, int backX, int backY)
    {
        using var mask = SKBitmap.Decode(Path.Combine(tplDir, maskFile));
        using var overlay = SKBitmap.Decode(Path.Combine(tplDir, overlayFile));
        int pw = mask?.Width ?? fallbackW;
        int ph = mask?.Height ?? fallbackH;
        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            using var cards = Raster.Draw(pw, ph, cc =>
            {
                cc.DrawBitmap(front, 0, 0);
                cc.DrawBitmap(back, backX, backY);
                if (mask is not null)
                {
                    using var dstIn = new SKPaint { BlendMode = SKBlendMode.DstIn };
                    cc.DrawBitmap(mask, 0, 0, dstIn);
                }
            });
            c.DrawBitmap(cards, 0, 0);
            if (overlay is not null) c.DrawBitmap(overlay, 0, 0);
        });
        return Raster.GetBuffer(bmp);
    }

    private static RgbaBuffer RenderNameplatePromo(SKColor bg, SKBitmap front, SKBitmap back, bool hasHole)
    {
        const int w = 2117, h = 1370, pw = 2117, ph = 2740;
        const float wPt = 253.984f, hPt = 164.409f;
        float sx = w / wPt, sy = h / hPt;
        var outer = TemplateContours.RoundedRect(5.67f, 5.669f, 248.315f, 158.74f, 9.014f, 8);
        var holes = hasHole ? new[] { TemplateContours.Capsule(99.2127f, 154.7717f, 148.6515f, 4.819f, 10) } : [];

        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            DrawClipped(c, front, 0, 0);
            DrawClipped(c, back, 0, h);
        });
        return Raster.GetBuffer(bmp);

        void DrawClipped(SKCanvas c, SKBitmap src, float ox, float oy)
        {
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            AddLoop(path, outer, wPt, hPt, sx, sy, ox, oy, mirror: false);
            foreach (var hole in holes) AddLoop(path, hole, wPt, hPt, sx, sy, ox, oy, mirror: false);
            c.Save();
            c.ClipPath(path, antialias: true);
            Raster.PaintBitmap(c, src, SKRect.Create(ox, oy, w, h));
            DrawSheen(c, SKRect.Create(ox, oy, w, h));
            c.Restore();
        }
    }

    private static RgbaBuffer RenderContourSideBySide(TemplateContours.CutContour contour,
        int w, int h, int pw, int ph, int backX, SKColor bg, SKBitmap front, SKBitmap back, bool fillRecessedBase)
    {
        float sx = w / contour.ArtboardW, sy = h / contour.ArtboardH;
        using var bmp = Raster.Draw(pw, ph, c =>
        {
            c.Clear(bg);
            DrawCard(c, front, 0, mirror: false);
            DrawCard(c, back, backX, mirror: true);
        });
        return Raster.GetBuffer(bmp);

        void DrawCard(SKCanvas c, SKBitmap src, float ox, bool mirror)
        {
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            AddLoop(path, contour.Outer, contour.ArtboardW, contour.ArtboardH, sx, sy, ox, 0, mirror);
            foreach (var hole in contour.Holes)
                AddLoop(path, hole, contour.ArtboardW, contour.ArtboardH, sx, sy, ox, 0, mirror);
            c.Save();
            c.ClipPath(path, antialias: true);
            if (fillRecessedBase)
                TemplateArtwork.Fill(c, SKRect.Create(ox, 0, w, h), new SKColor(0x33, 0x36, 0x38));
            Raster.PaintBitmap(c, src, SKRect.Create(ox, 0, w, h));
            DrawSheen(c, SKRect.Create(ox, 0, w, h));
            c.Restore();
        }
    }

    private static void AddLoop(SKPath path, (float X, float Y)[] loop, float wPt, float hPt,
        float sx, float sy, float ox, float oy, bool mirror)
    {
        if (loop.Length == 0) return;
        for (int i = 0; i < loop.Length; i++)
        {
            float cx = ox + (mirror ? (wPt - loop[i].X) * sx : loop[i].X * sx);
            float cy = oy + (hPt - loop[i].Y) * sy;
            if (i == 0) path.MoveTo(cx, cy);
            else path.LineTo(cx, cy);
        }
        path.Close();
    }

    private static void DrawSheen(SKCanvas c, SKRect rect)
    {
        TemplateArtwork.Gradient(c, rect,
            new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
            [new SKColor(255, 255, 255, 20), new SKColor(255, 255, 255, 0), new SKColor(255, 255, 255, 15), new SKColor(0, 0, 0, 10)],
            [0f, 0.35f, 0.55f, 1f]);
    }

    private static SKBitmap? DecodePromoBackground(ImmutableMediaBytes asset)
    {
        using var stream = asset.OpenReadStream();
        return BitmapDecodeCache.DecodeStreamBounded(stream, 0);
    }

    private static SKBitmap ToBitmap(RgbaBuffer buf)
    {
        if (buf.Width < 1 || buf.Height < 1 || buf.Pixels.LongLength != (long)buf.Width * buf.Height * 4)
            throw new ArgumentException("Invalid RGBA buffer for promo render.", nameof(buf));
        var bmp = new SKBitmap(buf.Width, buf.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        int srcStride = buf.Width * 4;
        for (int y = 0; y < buf.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(buf.Pixels, y * srcStride, bmp.GetPixels() + y * bmp.RowBytes, srcStride);
        bmp.NotifyPixelsChanged();
        return bmp;
    }
}
