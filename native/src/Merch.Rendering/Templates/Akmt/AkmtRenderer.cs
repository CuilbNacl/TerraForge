using System.Security.Cryptography;
using System.Text;
using Merch.Core;
using Merch.Rendering.Fonts;
using Merch.Rendering.Templates.BuiltIn;
using SkiaSharp;

namespace Merch.Rendering.Templates.Akmt;

public static class AkmtRenderer
{
    private static readonly object AssetCacheGate = new();
    private static readonly Dictionary<string, (SKBitmap Bitmap, SKRect AlphaBounds)> PackagePngCache = new(StringComparer.Ordinal);

    public static RenderResult Render(DocumentSnapshot doc, AkmtTemplatePackage pkg, string assetsRoot, FontEngine fonts,
        BitmapDecodeCache? images = null, bool previewOnly = false, int maxPreviewEdge = 0)
    {
        var def = pkg.ToDefinition();
        int w = def.Width, h = def.Height;
        if (w <= 0 || h <= 0 || (long)w * h > 67_108_864L)
            throw new InvalidDataException($"AKMT canvas exceeds pixel safety budget: {w}x{h}.");
        var manifestLayers = (pkg.Manifest.Layers ?? []).Where(l => l is not null).ToArray();

        if (pkg.Manifest.SplitFrontLayers)
        {
            var art = new TemplateArtwork(doc, def, assetsRoot, fonts, images: images)
            {
                PreviewOnly = previewOnly,
                PreviewMaxEdge = maxPreviewEdge
            };
            var frontLayers = manifestLayers.Where(l => string.Equals(l.Side, "front", StringComparison.OrdinalIgnoreCase)).ToArray();
            var backLayers = manifestLayers.Where(l => string.Equals(l.Side, "back", StringComparison.OrdinalIgnoreCase)).ToArray();
            var charLayers = frontLayers.Where(IsCharacterRole).ToArray();
            var colorLayers = frontLayers.Where(IsTextColorRole).ToArray();
            var whiteLayers = frontLayers.Where(l => !IsCharacterRole(l) && !IsTextColorRole(l)).ToArray();

            using var character = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, charLayers));
            using var color = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, colorLayers));
            using var white = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, whiteLayers));
            using var back = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, backLayers));
            return art.Complete(character, color, white, back) with
            {
                StageLogos = art.StageLogos,
                PortraitSourceStamp = art.UsedPortraitSourceStamp
            };
        }

        // Legacy 3-layer AKMT path (100% backwards-compatible)
        var legacyArt = new TemplateArtwork(doc, def, assetsRoot, fonts, images: images)
        {
            PreviewOnly = previewOnly,
            PreviewMaxEdge = maxPreviewEdge
        };
        var bounds = SKRect.Create(w, h);
        using var front = legacyArt.Surface(c => DrawLayerList(c, legacyArt, pkg, assetsRoot, fonts,
            manifestLayers.Where(l => string.Equals(l.Side, "front", StringComparison.OrdinalIgnoreCase))));
        using var backReadable = legacyArt.Surface(c => DrawLayerList(c, legacyArt, pkg, assetsRoot, fonts,
            manifestLayers.Where(l => string.Equals(l.Side, "back", StringComparison.OrdinalIgnoreCase))));

        if (previewOnly)
        {
            return new RenderResult(def, Array.AsReadOnly(Array.Empty<RenderedLayer>()), Raster.GetBuffer(front))
            {
                BackPreview = Raster.GetBuffer(backReadable),
                StageLogos = legacyArt.StageLogos,
                PortraitSourceStamp = legacyArt.UsedPortraitSourceStamp
            };
        }

        using var backMirrored = Raster.Draw(w, h, c =>
        {
            c.Translate(w, 0);
            c.Scale(-1, 1);
            c.DrawBitmap(backReadable, 0, 0);
        });
        using var whiteInk = Raster.Draw(w, h, c =>
        {
            c.DrawBitmap(backMirrored, 0, 0);
            using var paint = new SKPaint { Color = SKColors.Black, BlendMode = SKBlendMode.SrcIn };
            c.DrawRect(bounds, paint);
        });

        var layers = new[]
        {
            new RenderedLayer(LayerRole.WhiteInkBack, "背面白墨", Raster.GetBuffer(whiteInk)),
            new RenderedLayer(LayerRole.Back, "背面", Raster.GetBuffer(backMirrored)),
            new RenderedLayer(LayerRole.Character, "正面", Raster.GetBuffer(front))
        };
        return new RenderResult(def, Array.AsReadOnly(layers), Raster.GetBuffer(front))
        {
            BackPreview = Raster.GetBuffer(backReadable),
            StageLogos = legacyArt.StageLogos,
            PortraitSourceStamp = legacyArt.UsedPortraitSourceStamp
        };
    }

    internal static PreviewSandwich RenderPreviewSandwich(DocumentSnapshot doc, AkmtTemplatePackage pkg,
        string assetsRoot, FontEngine fonts, BitmapDecodeCache? images = null)
    {
        var def = pkg.ToDefinition();
        var frontLayers = (pkg.Manifest.Layers ?? []).Where(l => l is not null
            && string.Equals(l.Side, "front", StringComparison.OrdinalIgnoreCase)).ToArray();

        if (pkg.Manifest.SplitFrontLayers)
        {
            var art = new TemplateArtwork(doc, def, assetsRoot, fonts, images: images)
            {
                IsDragPreview = true
            };
            var charLayers = frontLayers.Where(IsCharacterRole).ToArray();
            var colorLayers = frontLayers.Where(IsTextColorRole).ToArray();
            var whiteLayers = frontLayers.Where(l => !IsCharacterRole(l) && !IsTextColorRole(l)).ToArray();
            using var character = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, charLayers));
            using var color = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, colorLayers));
            using var white = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts, whiteLayers));
            art.CompletePreview([character], color, white);
            if (art.DragPreview is { } dp)
                return dp;
        }

        return RenderCutoutReference(doc, pkg, assetsRoot, fonts, images);
    }

    internal static PreviewSandwich RenderCutoutReference(DocumentSnapshot doc, AkmtTemplatePackage pkg,
        string assetsRoot, FontEngine fonts, BitmapDecodeCache? images = null)
    {
        var def = pkg.ToDefinition();
        var front = (pkg.Manifest.Layers ?? []).Where(layer => layer is not null
            && string.Equals(layer.Side, "front", StringComparison.OrdinalIgnoreCase)).ToArray();
        static bool IsPortrait(AkmtLayerSpec layer) => string.Equals(layer.Type, "portrait", StringComparison.OrdinalIgnoreCase);
        int split = Array.FindIndex(front, layer => layer.Opacity > 0 && IsPortrait(layer));
        if (split < 0) split = front.Length;

        var art = new TemplateArtwork(doc, def, assetsRoot, fonts, images: images)
        {
            PreviewOnly = true,
            PreviewMaxEdge = PreviewSandwich.MaxTextureEdge
        };
        using var underlay = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts,
            front.Take(split).Where(layer => !IsPortrait(layer))));
        using var overlay = art.Surface(c => DrawLayerList(c, art, pkg, assetsRoot, fonts,
            front.Skip(split + 1).Where(layer => !IsPortrait(layer))));
        var placement = new PreviewPortraitPlacement(def.Id, def.Width, def.Height);
        return new(Raster.GetBuffer(underlay), Raster.GetBuffer(overlay), null,
            doc.PortraitCanvasAligned ? placement.CanvasAligned() : placement);
    }

    private static bool IsCharacterRole(AkmtLayerSpec layer) =>
        string.Equals(layer.Role, "character", StringComparison.OrdinalIgnoreCase);

    private static bool IsTextColorRole(AkmtLayerSpec layer) =>
        string.Equals(layer.Role, "textColor", StringComparison.OrdinalIgnoreCase);

    private static void DrawLayerList(SKCanvas canvas, TemplateArtwork art, AkmtTemplatePackage pkg,
        string assetsRoot, FontEngine fonts, IEnumerable<AkmtLayerSpec> layers)
    {
        var doc = art.Document;
        int w = art.Width, h = art.Height;

        foreach (var layer in layers)
        {
            byte alpha = (byte)Math.Clamp(MathF.Round(layer.Opacity * 255f), 0f, 255f);
            if (alpha == 0) continue;

            switch ((layer.Type ?? "").ToLowerInvariant())
            {
                case "rect":
                {
                    var col = ResolveColorToken(layer.Color, doc, doc.ColorTop).WithAlpha(alpha);
                    using var paint = new SKPaint { Color = col, IsAntialias = true };
                    float rw = Math.Clamp(layer.W > 0 ? layer.W : w, 1, 8192);
                    float rh = Math.Clamp(layer.H > 0 ? layer.H : h, 1, 8192);
                    canvas.DrawRect(SKRect.Create(layer.X, layer.Y, rw, rh), paint);
                    break;
                }
                case "background":
                {
                    if (doc.BackgroundAsset.IsEmpty) break;
                    using var bgPaint = alpha < 255 ? new SKPaint { Color = SKColors.White.WithAlpha(alpha) } : null;
                    art.DrawPortraitImage(canvas, doc.BackgroundAsset, paint: bgPaint);
                    break;
                }
                case "portrait":
                {
                    if (!doc.HasPortrait && !art.IsDragPreview) break;
                    if (layer.TintGradient is { } tint)
                    {
                        if (!doc.HasPortrait) break;
                        var c0 = ResolveColorToken(tint.Color0, doc, doc.ColorBottom);
                        var c1 = ResolveColorToken(tint.Color1, doc, doc.ColorTop);
                        float x0 = tint.X0, y0 = tint.Y0;
                        float x1 = tint.X1 == 0 && tint.Y1 == 0 ? 0f : tint.X1;
                        float y1 = tint.X1 == 0 && tint.Y1 == 0 ? h : tint.Y1;
                        art.DrawAlphaTinted(canvas,
                            surface => art.DrawPortrait(surface, mirrored: layer.Mirrored),
                            surface => TemplateArtwork.Gradient(surface, art.Bounds, new(x0, y0), new(x1, y1), [c0, c1], [0, 1], SKBlendMode.SrcIn));
                    }
                    else if (alpha < 255 && !art.IsDragPreview)
                    {
                        using var pLayer = art.Surface(s => art.DrawPortrait(s, mirrored: layer.Mirrored));
                        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(alpha) };
                        art.DrawSurface(canvas, pLayer, paint);
                    }
                    else
                    {
                        art.DrawPortrait(canvas, mirrored: layer.Mirrored);
                    }
                    break;
                }
                case "maskgradient":
                {
                    if (string.IsNullOrWhiteSpace(layer.Src)) break;
                    string key = layer.Src.Replace('\\', '/').TrimStart('/');
                    if (!pkg.Assets.TryGetValue(key, out var bytes)) break;
                    var (maskBmp, _) = GetCachedPackagePng(pkg.Id, key, bytes);
                    if (maskBmp is null) break;

                    float rw = Math.Clamp(layer.W > 0 ? layer.W : w, 1, 8192);
                    float rh = Math.Clamp(layer.H > 0 ? layer.H : h, 1, 8192);
                    var dst = SKRect.Create(layer.X, layer.Y, rw, rh);
                    using var masked = art.Surface(surface =>
                    {
                        var regions = layer.Gradients;
                        if (regions is { Count: > 0 })
                        {
                            foreach (var reg in regions)
                            {
                                float rx = reg.X;
                                float ry = reg.Y;
                                float regW = reg.W > 0 ? reg.W : w - rx;
                                float regH = reg.H > 0 ? reg.H : h - ry;
                                var rect = SKRect.Create(rx, ry, regW, regH);
                                float gx0 = reg.X0, gy0 = reg.Y0, gx1 = reg.X1, gy1 = reg.Y1;
                                if (gx0 == 0 && gy0 == 0 && gx1 == 0 && gy1 == 0)
                                {
                                    gx0 = rect.Left; gy0 = rect.Top;
                                    gx1 = rect.Left; gy1 = rect.Bottom;
                                }
                                var c0 = ResolveColorToken(reg.Color0, doc, doc.ColorBottom);
                                var c1 = ResolveColorToken(reg.Color1, doc, doc.ColorTop);
                                TemplateArtwork.Gradient(surface, rect, new(gx0, gy0), new(gx1, gy1), [c0, c1], [0, 1]);
                            }
                        }
                        else
                        {
                            var dark = ResolveColorToken("colorBottom", doc, doc.ColorBottom);
                            var light = ResolveColorToken("colorTop", doc, doc.ColorTop);
                            art.VerticalGradient(surface, dark, light);
                        }
                        using var maskPaint = new SKPaint { BlendMode = SKBlendMode.DstIn };
                        lock (AssetCacheGate)
                            Raster.PaintBitmap(surface, maskBmp, dst, maskPaint);
                    });
                    using var alphaPaint = alpha < 255 ? new SKPaint { Color = SKColors.White.WithAlpha(alpha) } : null;
                    art.DrawSurface(canvas, masked, alphaPaint);
                    break;
                }
                case "image":
                {
                    if (string.IsNullOrWhiteSpace(layer.Src)) break;
                    string key = layer.Src.Replace('\\', '/').TrimStart('/');
                    if (!pkg.Assets.TryGetValue(key, out var bytes)) break;
                    float rw = Math.Clamp(layer.W > 0 ? layer.W : w, 1, 8192);
                    float rh = Math.Clamp(layer.H > 0 ? layer.H : h, 1, 8192);
                    var dst = SKRect.Create(layer.X, layer.Y, rw, rh);
                    using var paint = alpha < 255 ? new SKPaint { Color = SKColors.White.WithAlpha(alpha) } : null;

                    if (key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                    {
                        using var bmp = SvgTemplateRenderer.RenderXml(Encoding.UTF8.GetString(bytes),
                            (int)MathF.Round(rw), (int)MathF.Round(rh),
                            doc.ColorTop, doc.SolidColorMode ? doc.ColorTop : doc.ColorBottom, "#FFFFFF");
                        canvas.DrawBitmap(bmp, dst, paint);
                        break;
                    }

                    var (cachedBmp, alphaBounds) = GetCachedPackagePng(pkg.Id, key, bytes);
                    if (cachedBmp is null) break;

                    if (layer.BackBadgeTransform)
                    {
                        float cx = layer.PivotX > 0 ? layer.PivotX : dst.MidX;
                        float cy = layer.PivotY > 0 ? layer.PivotY : dst.MidY;
                        var ink = alphaBounds.IsEmpty
                            ? SKRect.Empty
                            : SKRect.Create(dst.Left + dst.Width * alphaBounds.Left, dst.Top + dst.Height * alphaBounds.Top,
                                dst.Width * alphaBounds.Width, dst.Height * alphaBounds.Height);
                        bool isBack = string.Equals(layer.Side, "back", StringComparison.OrdinalIgnoreCase);
                        canvas.Save();
                        canvas.Translate(cx + doc.BackTextX * art.Px, cy + doc.BackTextY * art.Py);
                        float bScale = doc.BackTextScale == 0 ? 1f : doc.BackTextScale;
                        canvas.Scale(bScale);
                        canvas.Translate(-cx, -cy);
                        art.DrawTransformedLogo(canvas, cx, cy, ink, isBack, () =>
                        {
                            lock (AssetCacheGate)
                                Raster.PaintBitmap(canvas, cachedBmp, dst, paint);
                        });
                        canvas.Restore();
                    }
                    else
                    {
                        lock (AssetCacheGate)
                            Raster.PaintBitmap(canvas, cachedBmp, dst, paint);
                    }
                    break;
                }
                case "inlinename":
                {
                    string mainVal = ResolveBindingWithDefault(layer.Bind, layer.DefaultText ?? layer.Text, doc).Trim();
                    string subVal = string.IsNullOrWhiteSpace(layer.SubBind)
                        ? ""
                        : ResolveBinding(layer.SubBind, "", doc).Trim();
                    if (layer.Uppercase)
                    {
                        mainVal = mainVal.ToUpperInvariant();
                        subVal = subVal.ToUpperInvariant();
                    }
                    if (string.IsNullOrEmpty(mainVal) && string.IsNullOrEmpty(subVal)) break;

                    float scaleMul = layer.ScaleWithTextScale ?? true ? doc.TextScale : 1f;
                    float mainSize = Math.Max(1f, layer.FontSize * scaleMul);
                    float subSize = Math.Max(1f, (layer.SubFontSize > 0 ? layer.SubFontSize : layer.FontSize * 0.588f) * scaleMul);
                    float maxW = layer.MaxWidthPx > 0 ? layer.MaxWidthPx : w - layer.X;

                    string fontPath = ResolveFontPath(string.IsNullOrWhiteSpace(layer.Font) ? TemplateArtwork.Bebas : layer.Font, pkg, assetsRoot);
                    if (fontPath.Length == 0 || !File.Exists(fontPath)) break;
                    var textColor = ResolveColorToken(layer.Color, doc, "#FFFFFF").WithAlpha(alpha);

                    ShapedRun ShapeName(string text, float size) => fonts.ShapeAndMeasure(text, fontPath, size,
                        null, MathF.Round(layer.TrackingEm * size * 100f) / 100f / size);
                    var mainRun = ShapeName(mainVal, mainSize);
                    var subRun = ShapeName(subVal, subSize);
                    float space = subVal.Length > 0 ? ShapeName(" ", mainSize).Width : 0f;
                    float total = mainRun.Width + space + subRun.Width;
                    if (total > maxW && total > 0)
                    {
                        float fit = maxW / total;
                        mainRun = ShapeName(mainVal, mainSize * fit);
                        subRun = ShapeName(subVal, subSize * fit);
                        space = subVal.Length > 0 ? ShapeName(" ", mainSize * fit).Width : 0f;
                    }
                    fonts.DrawShapedText(canvas, mainRun, layer.X, layer.Y, textColor);
                    fonts.DrawShapedText(canvas, subRun, layer.X + mainRun.Width + space, layer.Y, textColor);
                    break;
                }
                case "text":
                {
                    string boundVal = ResolveBindingWithDefault(layer.Bind, layer.DefaultText ?? layer.Text, doc);
                    if (string.IsNullOrWhiteSpace(boundVal) && string.IsNullOrEmpty(layer.Prefix)) break;
                    string value = string.IsNullOrEmpty(layer.Prefix)
                        ? boundVal
                        : layer.Prefix + boundVal.Trim();
                    if (layer.Uppercase) value = value.ToUpperInvariant();
                    if (string.IsNullOrEmpty(value)) break;

                    string fontPath = ResolveFontPath(layer.Font, pkg, assetsRoot);
                    if (fontPath.Length == 0 || !File.Exists(fontPath)) break;
                    FontAxisValue[]? axes = fontPath.Contains("Acumin", StringComparison.OrdinalIgnoreCase)
                        ? [new("wght", layer.Weight), new("wdth", layer.WidthAxis), new("slnt", 0)]
                        : fontPath.Contains("MiSans", StringComparison.OrdinalIgnoreCase)
                            ? [new("wght", Math.Clamp(layer.Weight, 150f, 700f))]
                            : null;
                    float scaleMul = (layer.ScaleWithTextScale ?? true) ? doc.TextScale : 1f;
                    float fontSize = Math.Max(1f, layer.FontSize * scaleMul);
                    var lines = value.Replace("\r\n", "\n").Split('\n');
                    if (layer.MaxWidthPx > 0)
                    {
                        float widest = lines.Max(ln => fonts.ShapeAndMeasure(ln, fontPath, fontSize, axes, layer.TrackingEm).Width);
                        if (widest > layer.MaxWidthPx && widest > 0)
                            fontSize = Math.Max(8f, fontSize * (layer.MaxWidthPx / widest));
                    }
                    var textColor = ResolveColorToken(layer.Color, doc, "#FFFFFF").WithAlpha(alpha);
                    float lineH = fontSize * 1.15f;
                    float renderedWidest = 0f;
                    canvas.Save();
                    if (MathF.Abs(layer.RotationDeg) > 0.01f)
                    {
                        canvas.Translate(layer.X, layer.Y);
                        canvas.RotateDegrees(layer.RotationDeg);
                        canvas.Translate(-layer.X, -layer.Y);
                    }
                    for (int i = 0; i < lines.Length; i++)
                    {
                        var run = fonts.ShapeAndMeasure(lines[i], fontPath, fontSize, axes, layer.TrackingEm);
                        if (run.Width > renderedWidest) renderedWidest = run.Width;
                        float drawX = (layer.Align ?? "left").ToLowerInvariant() switch
                        {
                            "center" => layer.X - run.Width / 2f,
                            "right" => layer.X - run.Width,
                            _ => layer.X
                        };
                        fonts.DrawShapedText(canvas, run, drawX, layer.Y + i * lineH, textColor);
                    }
                    if (layer.AutoRule is { Enabled: true } rule && renderedWidest > 0)
                    {
                        float gap = rule.GapPx;
                        float thick = Math.Max(1f, rule.ThicknessPx);
                        float ruleLen = renderedWidest + rule.ExtraWidthPx * 2f;
                        float ruleX = (layer.Align ?? "left").ToLowerInvariant() switch
                        {
                            "center" => layer.X - ruleLen / 2f,
                            "right" => layer.X - ruleLen + rule.ExtraWidthPx,
                            _ => layer.X - rule.ExtraWidthPx
                        };
                        float totalH = lines.Length * lineH;
                        var ruleColor = ResolveColorToken(rule.Color, doc, layer.Color ?? "#FFFFFF").WithAlpha(alpha);
                        using var rp = new SKPaint { Color = ruleColor, IsAntialias = true };
                        switch ((rule.Position ?? "bottom").ToLowerInvariant())
                        {
                            case "top":
                                canvas.DrawRect(ruleX, layer.Y - fontSize * 0.85f - gap - thick, ruleLen, thick, rp);
                                break;
                            case "left":
                                canvas.DrawRect(ruleX - gap - thick, layer.Y - fontSize * 0.85f, thick, totalH, rp);
                                break;
                            case "right":
                                canvas.DrawRect(ruleX + ruleLen + gap, layer.Y - fontSize * 0.85f, thick, totalH, rp);
                                break;
                            default:
                                canvas.DrawRect(ruleX, layer.Y + (lines.Length - 1) * lineH + gap, ruleLen, thick, rp);
                                break;
                        }
                    }
                    canvas.Restore();
                    break;
                }
                case "barcode":
                {
                    string code = doc.BarcodeSyncEnglish ? doc.EnglishName : (string.IsNullOrWhiteSpace(doc.BarcodeText) ? doc.EnglishName : doc.BarcodeText);
                    if (string.IsNullOrWhiteSpace(code)) break;
                    var col = ResolveColorToken(layer.Color, doc, "#FFFFFF").WithAlpha(alpha);
                    var runs = Code39.Encode(code);
                    float totalModules = runs.Sum(r => r.Modules);
                    if (totalModules <= 0) break;
                    float bw = Math.Max(10, layer.W), bh = Math.Max(6, layer.H);
                    float unit = bw / totalModules;
                    float bx = layer.X;
                    using var barPaint = new SKPaint { Color = col };
                    foreach (var run in runs)
                    {
                        float rw = run.Modules * unit;
                        if (run.IsBar) canvas.DrawRect(bx, layer.Y, rw, bh, barPaint);
                        bx += rw;
                    }
                    break;
                }
            }
        }
    }

    private static (SKBitmap? Bitmap, SKRect AlphaBounds) GetCachedPackagePng(string pkgId, string key, byte[] bytes)
    {
        string cacheKey = $"{pkgId}|{key}|{bytes.Length}|{Convert.ToHexString(SHA256.HashData(bytes))[..16]}";
        lock (AssetCacheGate)
        {
            if (PackagePngCache.TryGetValue(cacheKey, out var hit))
                return hit;
        }
        var decoded = SKBitmap.Decode(bytes);
        if (decoded is null) return (null, SKRect.Empty);
        var bounds = TemplateArtwork.InkRect(decoded, SKRect.Create(0, 0, 1, 1));
        lock (AssetCacheGate)
        {
            if (PackagePngCache.TryGetValue(cacheKey, out var existing))
            {
                decoded.Dispose();
                return existing;
            }
            PackagePngCache[cacheKey] = (decoded, bounds);
            while (PackagePngCache.Count > 48)
            {
                var first = PackagePngCache.First();
                first.Value.Bitmap.Dispose();
                PackagePngCache.Remove(first.Key);
            }
            return (decoded, bounds);
        }
    }

    private static SKColor ResolveColorToken(string? token, DocumentSnapshot doc, string fallbackHex)
    {
        var dark = TemplateArtwork.Color(doc.ColorBottom);
        var light = doc.SolidColorMode ? dark : TemplateArtwork.Color(doc.ColorTop);
        return (token ?? "").Trim().ToLowerInvariant() switch
        {
            "colortop" => light,
            "colorbottom" => dark,
            "colorbottomleft" => !string.IsNullOrWhiteSpace(doc.As25BottomColorLeft) ? TemplateArtwork.Color(doc.As25BottomColorLeft) : light,
            "colorbottomright" => !string.IsNullOrWhiteSpace(doc.As25BottomColorRight) ? TemplateArtwork.Color(doc.As25BottomColorRight) : dark,
            _ => ParseSafeColor(token, fallbackHex)
        };
    }

    private static string ResolveBindingWithDefault(string? bind, string? fallbackText, DocumentSnapshot doc)
    {
        string raw = ResolveBinding(bind, fallbackText ?? "", doc);
        return string.IsNullOrWhiteSpace(raw) ? (fallbackText ?? "") : raw;
    }

    private static string ResolveBinding(string? bind, string fallback, DocumentSnapshot doc) =>
        (bind?.ToLowerInvariant()) switch
        {
            "englishname" => doc.EnglishName,
            "chinesename" => doc.ChineseName,
            "altersubname" => doc.AlterSubName,
            "codetext" => doc.CodeText,
            "badgedatano" => doc.BadgeDataNo,
            "classtext" => doc.ClassText,
            "factiontext" => doc.FactionText,
            "cardsignature" => doc.CardSignature,
            _ => fallback
        };

    private static string ResolveFontPath(string? font, AkmtTemplatePackage pkg, string assetsRoot)
    {
        if (string.IsNullOrWhiteSpace(font))
            return Path.Combine(assetsRoot, "fonts", "MiSansVF.ttf");

        // Package-bundled font ALWAYS takes priority over built-in fonts with the same filename.
        // Cache by SHA-256 content hash so different packages never collide or serve stale fonts.
        string key = font.Replace('\\', '/').TrimStart('/');
        if (!pkg.Assets.TryGetValue(key, out var bytes))
            pkg.Assets.TryGetValue("fonts/" + Path.GetFileName(key), out bytes);
        if (bytes is { Length: > 0 })
        {
            string ext = Path.GetExtension(key).ToLowerInvariant();
            if (ext is not (".otf" or ".ttf")) ext = ".otf";
            string hash = Convert.ToHexString(SHA256.HashData(bytes))[..24].ToLowerInvariant();
            string cacheDir = Path.Combine(AppContext.BaseDirectory, "user-data", "font-cache");
            try
            {
                Directory.CreateDirectory(cacheDir);
            }
            catch
            {
                cacheDir = Path.Combine(Path.GetTempPath(), "akmt-native-fonts");
                Directory.CreateDirectory(cacheDir);
            }
            string cachePath = Path.Combine(cacheDir, $"{hash}{ext}");
            if (!File.Exists(cachePath))
            {
                string tmp = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, cachePath, overwrite: true);
            }
            return cachePath;
        }

        string builtin = Path.Combine(assetsRoot, "fonts", Path.GetFileName(font));
        if (File.Exists(builtin)) return builtin;
        return Path.Combine(assetsRoot, "fonts", "MiSansVF.ttf");
    }

    private static SKColor ParseSafeColor(string? hex, string fallback)
    {
        string target = !string.IsNullOrWhiteSpace(hex) && hex.Length == 7 && hex[0] == '#' ? hex : fallback;
        return SKColor.TryParse(target, out var col) ? col : SKColors.White;
    }
}
