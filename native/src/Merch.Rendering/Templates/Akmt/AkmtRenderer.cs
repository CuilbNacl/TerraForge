using System.Security.Cryptography;
using System.Text;
using Merch.Core;
using Merch.Rendering.Fonts;
using Merch.Rendering.Templates.BuiltIn;
using SkiaSharp;

namespace Merch.Rendering.Templates.Akmt;

public static class AkmtRenderer
{
    public static RenderResult Render(DocumentSnapshot doc, AkmtTemplatePackage pkg, string assetsRoot, FontEngine fonts, BitmapDecodeCache? images = null)
    {
        var def = pkg.ToDefinition();
        int w = def.Width, h = def.Height;
        if (w <= 0 || h <= 0 || (long)w * h > 67_108_864L)
            throw new InvalidDataException($"AKMT canvas exceeds pixel safety budget: {w}x{h}.");
        var bounds = SKRect.Create(w, h);
        var manifestLayers = pkg.Manifest.Layers ?? [];

        string? usedPortraitStamp = null;
        SKBitmap DrawSide(string side) => DrawLayers(doc, pkg, def, assetsRoot, fonts, images,
            manifestLayers.Where(l => l is not null && string.Equals(l.Side, side, StringComparison.OrdinalIgnoreCase)),
            onPortraitStamp: stamp =>
            {
                if (string.IsNullOrEmpty(stamp)) return;
                if (usedPortraitStamp is not null && !string.Equals(usedPortraitStamp, stamp, StringComparison.Ordinal))
                    throw new PortraitSourceException(doc.PortraitFilePath ?? "", PortraitSourceFailureReason.Modified,
                        "Portrait source file changed mid-render.");
                usedPortraitStamp = stamp;
            });
        using var front = DrawSide("front");
        using var backReadable = DrawSide("back");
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
            PortraitSourceStamp = usedPortraitStamp
        };
    }

    internal static PreviewSandwich RenderCutoutReference(DocumentSnapshot doc, AkmtTemplatePackage pkg,
        string assetsRoot, FontEngine fonts)
    {
        var def = pkg.ToDefinition();
        var front = (pkg.Manifest.Layers ?? []).Where(layer => layer is not null
            && string.Equals(layer.Side, "front", StringComparison.OrdinalIgnoreCase)).ToArray();
        static bool IsPortrait(AkmtLayerSpec layer) => string.Equals(layer.Type, "portrait", StringComparison.OrdinalIgnoreCase);
        int split = Array.FindIndex(front, layer => layer.Opacity > 0 && IsPortrait(layer));
        if (split < 0) split = front.Length;
        using var underlay = DrawLayers(doc, pkg, def, assetsRoot, fonts, null,
            front.Take(split).Where(layer => !IsPortrait(layer)), PreviewSandwich.MaxTextureEdge);
        using var overlay = DrawLayers(doc, pkg, def, assetsRoot, fonts, null,
            front.Skip(split + 1).Where(layer => !IsPortrait(layer)), PreviewSandwich.MaxTextureEdge);
        var placement = new PreviewPortraitPlacement(def.Id, def.Width, def.Height);
        return new(Raster.GetBuffer(underlay), Raster.GetBuffer(overlay), null,
            doc.PortraitCanvasAligned ? placement.CanvasAligned() : placement);
    }

    private static SKBitmap DrawLayers(DocumentSnapshot doc, AkmtTemplatePackage pkg, TemplateDefinition def,
        string assetsRoot, FontEngine fonts, BitmapDecodeCache? images, IEnumerable<AkmtLayerSpec> layers, int maxEdge = 0,
        Action<string?>? onPortraitStamp = null)
    {
        int w = def.Width, h = def.Height;
        float scale = maxEdge > 0 ? Math.Min(1f, maxEdge / (float)Math.Max(w, h)) : 1f;
        int pixelW = Math.Max(1, (int)MathF.Round(w * scale));
        int pixelH = Math.Max(1, (int)MathF.Round(h * scale));
        return Raster.Draw(pixelW, pixelH, canvas =>
        {
            canvas.Scale(pixelW / (float)w, pixelH / (float)h);
            foreach (var layer in layers)
            {
                byte alpha = (byte)Math.Clamp(MathF.Round(layer.Opacity * 255f), 0f, 255f);
                if (alpha == 0) continue;

                switch ((layer.Type ?? "").ToLowerInvariant())
                {
                    case "rect":
                    {
                        var col = ParseSafeColor(layer.Color, doc.ColorTop).WithAlpha(alpha);
                        using var paint = new SKPaint { Color = col, IsAntialias = true };
                        float rw = Math.Clamp(layer.W > 0 ? layer.W : w, 1, 8192);
                        float rh = Math.Clamp(layer.H > 0 ? layer.H : h, 1, 8192);
                        canvas.DrawRect(SKRect.Create(layer.X, layer.Y, rw, rh), paint);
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
                        }
                        else
                        {
                            using var bmp = SKBitmap.Decode(bytes);
                            if (bmp is not null)
                                Raster.PaintBitmap(canvas, bmp, dst, paint);
                        }
                        break;
                    }
                    case "portrait":
                    {
                        bool useFilePath = doc.PortraitAsset.IsEmpty && !string.IsNullOrWhiteSpace(doc.PortraitFilePath);
                        if (!useFilePath && doc.PortraitAsset.IsEmpty) break;
                        int portraitMaxEdge = doc.PortraitMaxDecodeEdge > 0 ? doc.PortraitMaxDecodeEdge : 0;
                        string? cacheKey = doc.PortraitRevision > 0 ? (useFilePath ? $"pf:{doc.PortraitRevision}" : $"pb:{doc.PortraitRevision}") : null;
                        using var lease = images is not null
                            ? (useFilePath
                                ? images.DecodeFile(doc.PortraitFilePath!, cacheKey ?? $"pf:{doc.PortraitFilePath}", portraitMaxEdge)
                                : images.Decode(doc.PortraitAsset, cacheKey: cacheKey, maxEdge: portraitMaxEdge))
                            : default;
                        SKBitmap? owned = null;
                        string? localStamp = null;
                        if (images is null)
                        {
                            if (useFilePath)
                            {
                                var (fs, st) = PortraitSourceValidator.OpenAndStampReadableFile(doc.PortraitFilePath!, requireFullContentHash: portraitMaxEdge <= 0);
                                localStamp = st.CacheToken;
                                using (fs)
                                    owned = BitmapDecodeCache.DecodeStreamBounded(fs, portraitMaxEdge);
                            }
                            else
                            {
                                using var ps = doc.PortraitAsset.OpenReadStream();
                                owned = BitmapDecodeCache.DecodeStreamBounded(ps, portraitMaxEdge);
                            }
                        }
                        if (useFilePath)
                            onPortraitStamp?.Invoke(images is not null ? lease!.SourceStampToken : localStamp);
                        using var cleanupOwned = owned;
                        var source = images is not null ? lease!.Bitmap : owned!;
                        using var adjusted = doc.PortraitAlphaLevelsEnabled ? source.Copy() : null;
                        var bmp = adjusted ?? source;
                        var art = new TemplateArtwork(doc, def, assetsRoot, fonts, images: images);
                        if (doc.PortraitAlphaLevelsEnabled)
                            art.ApplyAlphaLevels(bmp);
                        var (dx, dy, dw, dh) = PortraitPlacement.ComputeRect(
                            doc.PortraitCanvasAligned ? "" : def.Id, w, h, bmp.Width, bmp.Height,
                            doc.PortraitScale, doc.PortraitX, doc.PortraitY,
                            doc.PortraitScaleX, doc.PortraitScaleY);
                        using var portraitPaint = alpha < 255 ? new SKPaint { Color = SKColors.White.WithAlpha(alpha) } : null;
                        void DrawTransformed(SKCanvas tc)
                        {
                            if (MathF.Abs(doc.PortraitRotationDeg) > 0.01f || doc.PortraitFlipH || doc.PortraitFlipV)
                            {
                                tc.Save();
                                tc.Translate(dx + dw / 2f, dy + dh / 2f);
                                if (MathF.Abs(doc.PortraitRotationDeg) > 0.01f) tc.RotateDegrees(doc.PortraitRotationDeg);
                                if (doc.PortraitFlipH || doc.PortraitFlipV) tc.Scale(doc.PortraitFlipH ? -1f : 1f, doc.PortraitFlipV ? -1f : 1f);
                                Raster.PaintBitmap(tc, bmp, SKRect.Create(-dw / 2f, -dh / 2f, dw, dh), doc.PortraitMask is null ? portraitPaint : null);
                                tc.Restore();
                            }
                            else
                            {
                                Raster.PaintBitmap(tc, bmp, SKRect.Create(dx, dy, dw, dh), doc.PortraitMask is null ? portraitPaint : null);
                            }
                        }
                        if (doc.PortraitMask is { } mask)
                        {
                            using var layerBmp = art.Surface(lc =>
                            {
                                DrawTransformed(lc);
                                art.ApplyPortraitMask(lc, mask);
                            });
                            canvas.DrawBitmap(layerBmp, 0, 0, portraitPaint);
                        }
                        else
                        {
                            DrawTransformed(canvas);
                        }
                        break;
                    }
                    case "text":
                    {
                        string value = ResolveBinding(layer, doc);
                        if (string.IsNullOrEmpty(value)) break;
                        if (layer.Uppercase) value = value.ToUpperInvariant();
                        string fontPath = ResolveFontPath(layer.Font, pkg, assetsRoot);
                        if (fontPath.Length == 0 || !File.Exists(fontPath)) break;
                        FontAxisValue[]? axes = fontPath.Contains("Acumin", StringComparison.OrdinalIgnoreCase)
                            ? [new("wght", layer.Weight), new("wdth", layer.WidthAxis), new("slnt", 0)]
                            : fontPath.Contains("MiSans", StringComparison.OrdinalIgnoreCase)
                                ? [new("wght", Math.Clamp(layer.Weight, 150f, 700f))]
                                : null;
                        float fontSize = Math.Max(1f, layer.FontSize * doc.TextScale);
                        var lines = value.Replace("\r\n", "\n").Split('\n');
                        if (layer.MaxWidthPx > 0)
                        {
                            float widest = lines.Max(ln => fonts.ShapeAndMeasure(ln, fontPath, fontSize, axes, layer.TrackingEm).Width);
                            if (widest > layer.MaxWidthPx && widest > 0)
                                fontSize = Math.Max(8f, fontSize * (layer.MaxWidthPx / widest));
                        }
                        var textColor = ParseSafeColor(layer.Color, "#FFFFFF").WithAlpha(alpha);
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
                            var ruleColor = ParseSafeColor(rule.Color, layer.Color ?? "#FFFFFF").WithAlpha(alpha);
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
                        var col = ParseSafeColor(layer.Color, "#FFFFFF").WithAlpha(alpha);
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
        });
    }

    private static string ResolveBinding(AkmtLayerSpec layer, DocumentSnapshot doc) =>
        (layer.Bind?.ToLowerInvariant()) switch
        {
            "englishname" => doc.EnglishName,
            "chinesename" => doc.ChineseName,
            "altersubname" => doc.AlterSubName,
            "codetext" => doc.CodeText,
            "badgedatano" => doc.BadgeDataNo,
            "classtext" => doc.ClassText,
            "factiontext" => doc.FactionText,
            "cardsignature" => doc.CardSignature,
            _ => layer.Text ?? ""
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
