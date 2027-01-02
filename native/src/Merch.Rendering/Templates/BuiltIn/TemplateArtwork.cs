using System.Text.Json;
using Merch.Core;
using Merch.Rendering.Fonts;
using SkiaSharp;

namespace Merch.Rendering.Templates.BuiltIn;

internal sealed class TemplateArtwork(DocumentSnapshot document, TemplateDefinition template, string assetsRoot, FontEngine fonts, CustomLibraryStore? library = null, BitmapDecodeCache? images = null)
{
    internal const string MiSans = "MiSansVF.ttf";
    internal const string Bebas = "BebasNeue-Bold.otf";
    internal static readonly FontAxisValue[] NameAxes = [];
    internal DocumentSnapshot Document { get; } = document;
    internal BitmapDecodeCache? Images => images;
    internal CustomLibraryStore? Library => library;
    internal TemplateDefinition Definition => template;
    internal int Width => template.Width;
    internal int Height => template.Height;
    internal float Px => Width / 1275f;
    internal float Py => Height / 2457f;
    internal float Sx => Width / (float)template.ArtboardW;
    internal float Sy => Height / (float)template.ArtboardH;
    internal string Top => Document.ColorTop;
    internal string Bottom => Document.SolidColorMode ? Top : Document.ColorBottom;
    internal SKColor Theme => Color(Top);
    internal SKRect Bounds => SKRect.Create(Width, Height);

    internal bool IsDragPreview { get; set; }
    internal bool IsBackDragPreview { get; set; }
    internal bool PreviewOnly { get; set; }
    internal int PreviewMaxEdge { get; set; }
    internal string? UsedPortraitSourceStamp { get; private set; }
    internal PreviewSandwich? DragPreview { get; private set; }

    internal void RecordPortraitSourceStamp(string? stampToken)
    {
        if (string.IsNullOrEmpty(stampToken)) return;
        if (UsedPortraitSourceStamp is not null && !string.Equals(UsedPortraitSourceStamp, stampToken, StringComparison.Ordinal))
        {
            throw new PortraitSourceException(Document.PortraitFilePath ?? "", PortraitSourceFailureReason.Modified,
                "Portrait source file changed mid-render; aborting to avoid mixed front/back pixels.");
        }
        UsedPortraitSourceStamp = stampToken;
    }
    internal BackPreviewSandwich? BackDragPreview { get; private set; }
    private PreviewPortraitPlacement? _dragPlacement;
    private RgbaBuffer? _dragMask;
    private Action<SKCanvas>? _dragForeground;

    internal int EffectiveMaxEdge => IsDragPreview || IsBackDragPreview
        ? PreviewSandwich.MaxTextureEdge
        : (PreviewOnly && PreviewMaxEdge > 0 ? PreviewMaxEdge : 0);

    internal int SurfaceWidth
    {
        get
        {
            int cap = EffectiveMaxEdge;
            int maxDim = Math.Max(Width, Height);
            if (cap <= 0 || maxDim <= cap) return Width;
            return Math.Max(1, (int)MathF.Round(Width * (cap / (float)maxDim)));
        }
    }

    internal int SurfaceHeight
    {
        get
        {
            int cap = EffectiveMaxEdge;
            int maxDim = Math.Max(Width, Height);
            if (cap <= 0 || maxDim <= cap) return Height;
            return Math.Max(1, (int)MathF.Round(Height * (cap / (float)maxDim)));
        }
    }

    internal float SurfaceScaleX => SurfaceWidth / (float)Width;
    internal float SurfaceScaleY => SurfaceHeight / (float)Height;
    internal bool IsScaledSurface => SurfaceWidth != Width || SurfaceHeight != Height;

    /// <summary>
    /// Preview decode cap for non-main images (backgrounds / back images) so 9600×9600 assets do not
    /// allocate 350+ MiB during interactive preview while keeping full original resolution on export.
    /// </summary>
    internal int SecondaryDecodeMaxEdge =>
        PreviewOnly || IsDragPreview || IsBackDragPreview
            ? Math.Clamp(Math.Max(SurfaceWidth, SurfaceHeight) * 2, 1600, 2560)
            : (Document.PortraitMaxDecodeEdge > 0 ? Document.PortraitMaxDecodeEdge : 0);

    internal void SetDragPortrait(PreviewPortraitPlacement placement, PortraitMask? mask, Action<SKCanvas>? clip = null)
    {
        _dragPlacement = Document.PortraitCanvasAligned ? placement.CanvasAligned() : placement;
        if (mask is null && clip is null)
            return;

        using var alpha = Surface(canvas =>
        {
            if (clip is null)
                canvas.Clear(SKColors.White);
            else
                clip(canvas);
            if (mask is not null)
                ApplyPortraitMask(canvas, mask);
        });
        _dragMask = SurfaceToDragBuffer(alpha);
    }

    // Preserve the original renderer's paint order, but route artwork above the portrait to its own texture.
    internal void DrawFrontForeground(SKCanvas canvas, Action<SKCanvas> draw)
    {
        if (IsDragPreview)
            _dragForeground = draw;
        else
            draw(canvas);
    }

    internal RenderResult? CompletePreview(SKBitmap[] underlay, params SKBitmap[] overlay)
    {
        DragPreview = new PreviewSandwich(
            DragBuffer(canvas => DrawLayers(canvas, underlay)),
            DragBuffer(canvas =>
            {
                _dragForeground?.Invoke(canvas);
                DrawLayers(canvas, overlay);
            }),
            _dragMask, _dragPlacement ?? StageElementPlacement.FrontPortrait(template));
        return null;

        void DrawLayers(SKCanvas canvas, SKBitmap[] layers)
        {
            foreach (var layer in layers)
                DrawPreviewLayer(canvas, layer);
        }
    }

    internal RenderResult? CompleteBackPreview(SKBitmap underlay, SKBitmap overlay, SKBitmap? mask, float opacity, bool useLuminosity = false)
    {
        BackDragPreview = new BackPreviewSandwich(
            SurfaceToDragBuffer(underlay),
            SurfaceToDragBuffer(overlay),
            mask is null ? null : SurfaceToDragBuffer(mask),
            Math.Clamp(opacity, 0f, 1f),
            useLuminosity);
        return null;
    }

    internal void AttachLinkedBackground(ImmutableMediaBytes source, string clip)
    {
        if (source.IsEmpty || DragPreview is null) return;
        var proxy = BitmapDecodeCache.BuildProxyRgba(null, source, PreviewSandwich.MaxTextureEdge, false, 0, 255, 1);
        DragPreview = DragPreview with
        {
            LinkedBackground = proxy,
            LinkedBackgroundClip = DragBuffer(c => Overlay(c, clip))
        };
    }

    private RgbaBuffer SurfaceToDragBuffer(SKBitmap surface)
    {
        if (Math.Max(surface.Width, surface.Height) <= PreviewSandwich.MaxTextureEdge)
            return Raster.GetBuffer(surface);
        return Raster.GetBufferScaled(surface, PreviewSandwich.MaxTextureEdge);
    }

    private RgbaBuffer DragBuffer(Action<SKCanvas> paint)
    {
        float scale = Math.Min(1f, PreviewSandwich.MaxTextureEdge / (float)Math.Max(Width, Height));
        int w = Math.Max(1, (int)MathF.Round(Width * scale));
        int h = Math.Max(1, (int)MathF.Round(Height * scale));
        using var bitmap = Raster.Draw(w, h, canvas =>
        {
            canvas.Scale(w / (float)Width, h / (float)Height);
            paint(canvas);
        });
        return Raster.GetBuffer(bitmap);
    }

    internal SKBitmap Surface(Action<SKCanvas> paint) => Raster.Draw(SurfaceWidth, SurfaceHeight, canvas =>
    {
        if (IsScaledSurface)
            canvas.Scale(SurfaceScaleX, SurfaceScaleY);
        paint(canvas);
    });

    internal SKBitmap SubSurface(int docW, int docH, Action<SKCanvas> paint)
    {
        int sw = IsScaledSurface ? Math.Max(1, (int)MathF.Round(docW * SurfaceScaleX)) : docW;
        int sh = IsScaledSurface ? Math.Max(1, (int)MathF.Round(docH * SurfaceScaleY)) : docH;
        return Raster.Draw(sw, sh, canvas =>
        {
            if (sw != docW || sh != docH)
                canvas.Scale(sw / (float)docW, sh / (float)docH);
            paint(canvas);
        });
    }

    // Layers share the document origin. A sub-surface (the RAM strip) covers
    // only its own extent, including when the preview is downsampled.
    private void DrawPreviewLayer(SKCanvas canvas, SKBitmap layer)
    {
        if (layer.Width == SurfaceWidth && layer.Height == SurfaceHeight)
            DrawSurface(canvas, layer);
        else
            Raster.PaintBitmap(canvas, layer, SKRect.Create(layer.Width / SurfaceScaleX, layer.Height / SurfaceScaleY));
    }

    internal void DrawSurface(SKCanvas canvas, SKBitmap surface, SKPaint? paint = null)
    {
        if (!IsScaledSurface && surface.Width == Width && surface.Height == Height)
            canvas.DrawBitmap(surface, 0, 0, paint);
        else
            Raster.PaintBitmap(canvas, surface, Bounds, paint);
    }

    internal string Asset(string name) => Path.Combine(assetsRoot, "templates", name);
    internal SKBitmap Svg(string name, string ink = "#ffffff", string? bottom = null, int? width = null, int? height = null)
        => SvgTemplateRenderer.Render(Asset(name), width ?? SurfaceWidth, height ?? SurfaceHeight, Top, bottom ?? Bottom, ink);
    internal void DrawSvg(SKCanvas canvas, string name, string ink = "#ffffff", string? bottom = null)
        => SvgTemplateRenderer.DrawCached(canvas, Asset(name), SurfaceWidth, SurfaceHeight, Top, bottom ?? Bottom, ink,
            IsScaledSurface ? (c, bmp) => Raster.PaintBitmap(c, bmp, Bounds) : null);

    internal static SKColor Color(string hex) => SvgTemplateRenderer.ParseColor(hex);

    internal void DrawPortrait(SKCanvas canvas, bool mirrored = false)
    {
        var transform = mirrored && !Document.BackSilhouetteSync && template.Id is "ram" or "elite"
            ? (Document.BackSilhouetteScale, template.Id == "elite" ? -Document.BackSilhouetteX : Document.BackSilhouetteX, Document.BackSilhouetteY)
            : ((float, float, float)?)null;
        var mask = Document.PortraitMask;
        if (IsDragPreview)
        {
            SetDragPortrait(StageElementPlacement.FrontPortrait(template), mask);
            return;
        }
        if (!Document.HasPortrait || mask is null || (mirrored && template.Id is "ram" or "elite"))
        {
            DrawPortraitImage(canvas, Document.PortraitAsset, mirrored, Document.PortraitAlphaLevelsEnabled, transform, isMainPortrait: true);
            return;
        }
        using var clipped = Surface(surface =>
        {
            DrawPortraitImage(surface, Document.PortraitAsset, levels: Document.PortraitAlphaLevelsEnabled, isMainPortrait: true);
            ApplyPortraitMask(surface, mask);
        });
        if (mirrored)
            DrawMirrored(canvas, clipped);
        else
            DrawSurface(canvas, clipped);
    }

    internal void ApplyPortraitMask(SKCanvas canvas, PortraitMask mask)
    {
        SKRect? frame = template.Id == "nameplate"
            ? new SKRect(Width * PortraitPlacement.NameplateFrameLeft, 0, Width * PortraitPlacement.NameplateFrameRight, Height)
            : null;
        int mw = SurfaceWidth, mh = SurfaceHeight;
        using var alpha = CutoutRaster.BuildMask(mw, mh, SurfaceScaleX, SurfaceScaleY, mask, frame);
        using var clip = new SKPaint { BlendMode = SKBlendMode.DstIn };
        DrawSurface(canvas, alpha, clip);
    }

    internal void DrawPortraitImage(SKCanvas canvas, ImmutableMediaBytes asset, bool mirrored = false,
        bool levels = false, (float Scale, float X, float Y)? transform = null, SKPaint? paint = null, bool isMainPortrait = false)
    {
        if (IsDragPreview && isMainPortrait)
            return;

        bool useFilePath = isMainPortrait && asset.IsEmpty && !string.IsNullOrWhiteSpace(Document.PortraitFilePath);
        if (!useFilePath && asset.IsEmpty)
            return;

        int maxEdge = isMainPortrait
            ? (Document.PortraitMaxDecodeEdge > 0 ? Document.PortraitMaxDecodeEdge : 0)
            : SecondaryDecodeMaxEdge;
        string cacheKey = isMainPortrait ? BitmapDecodeCache.PortraitKey(Document) : $"mb:{asset.AssetId}";

        string? uncachedStamp = null;
        using var ownedFallback = images is null
            ? (useFilePath ? DecodeFileUncached(Document.PortraitFilePath!, maxEdge, out uncachedStamp) : DecodeUncached(asset, maxEdge))
            : null;
        using var lease = images is not null
            ? (isMainPortrait
                ? images.DecodeWithLevels(asset, Document.PortraitFilePath, cacheKey, maxEdge,
                    levels, Document.PortraitAlphaBlack, Document.PortraitAlphaWhite, Document.PortraitAlphaGamma,
                    "The portrait could not be decoded.")
                : images.Decode(asset, "The portrait could not be decoded.", cacheKey, maxEdge))
            : default;
        if (isMainPortrait && useFilePath)
            RecordPortraitSourceStamp(images is not null ? lease!.SourceStampToken : uncachedStamp);
        var source = images is not null ? lease!.Bitmap : ownedFallback!;
        using var adjusted = (images is null || !isMainPortrait) && levels ? source.Copy() : null;
        var portrait = adjusted ?? source;
        if ((images is null || !isMainPortrait) && levels)
            ApplyAlphaLevels(portrait);

        var placement = transform ?? (Document.PortraitScale, Document.PortraitX, Document.PortraitY);
        bool applyPortraitExtra = isMainPortrait && transform is null;
        float sx = applyPortraitExtra ? Document.PortraitScaleX : 1f;
        float sy = applyPortraitExtra ? Document.PortraitScaleY : 1f;
        float rotDeg = applyPortraitExtra ? Document.PortraitRotationDeg : 0f;
        bool flipH = applyPortraitExtra && Document.PortraitFlipH;
        bool flipV = applyPortraitExtra && Document.PortraitFlipV;

        var (dx, dy, w, h) = PortraitPlacement.ComputeRect(
            template.FullHeightPortrait || (isMainPortrait && Document.PortraitCanvasAligned) ? "" : template.Id,
            Width, Height, portrait.Width, portrait.Height,
            placement.Scale, placement.X, placement.Y, sx, sy);
        canvas.Save();
        if (mirrored)
            DrawMirrorX(canvas);
        if (MathF.Abs(rotDeg) > 0.01f || flipH || flipV)
        {
            float cx = dx + w / 2f;
            float cy = dy + h / 2f;
            canvas.Translate(cx, cy);
            if (MathF.Abs(rotDeg) > 0.01f) canvas.RotateDegrees(rotDeg);
            if (flipH || flipV) canvas.Scale(flipH ? -1f : 1f, flipV ? -1f : 1f);
            var target = SKRect.Create(-w / 2f, -h / 2f, w, h);
            if (isMainPortrait) CutoutRaster.ClipPortrait(canvas, target, Document.PortraitCrop);
            Raster.PaintBitmap(canvas, portrait, target, paint);
        }
        else
        {
            var target = SKRect.Create(dx, dy, w, h);
            if (isMainPortrait) CutoutRaster.ClipPortrait(canvas, target, Document.PortraitCrop);
            Raster.PaintBitmap(canvas, portrait, target, paint);
        }
        canvas.Restore();
    }

    private static SKBitmap DecodeFileUncached(string path, int maxEdge, out string stampToken)
    {
        var (fs, stamp) = PortraitSourceValidator.OpenAndStampReadableFile(path, requireFullContentHash: maxEdge <= 0);
        stampToken = stamp.CacheToken;
        using (fs)
        {
            try
            {
                return BitmapDecodeCache.DecodeStreamBounded(fs, maxEdge, "The portrait could not be decoded.");
            }
            catch (PortraitSourceException) { throw; }
            catch (InvalidDataException ex)
            {
                throw new PortraitSourceException(path, PortraitSourceFailureReason.Corrupted,
                    $"Portrait source file is corrupted or unsupported: {Path.GetFileName(path)}", ex);
            }
        }
    }

    private static SKBitmap DecodeUncached(ImmutableMediaBytes asset, int maxEdge = 0)
    {
        using var stream = asset.OpenReadStream();
        return BitmapDecodeCache.DecodeStreamBounded(stream, maxEdge, "The portrait could not be decoded.");
    }

    internal void ApplyAlphaLevels(SKBitmap bitmap)
    {
        int black = Math.Clamp(Document.PortraitAlphaBlack, 0, 254);
        int white = Math.Clamp(Document.PortraitAlphaWhite, black + 1, 255);
        double gamma = 1 / Math.Max(0.05, Document.PortraitAlphaGamma);
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < lut.Length; i++)
        {
            double normalized = Math.Clamp((i - black) / (double)(white - black), 0, 1);
            lut[i] = (byte)Math.Floor(Math.Pow(normalized, gamma) * 255 + 0.5);
        }
        var pixels = bitmap.GetPixelSpan();
        var writable = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
            ref System.Runtime.InteropServices.MemoryMarshal.GetReference(pixels), pixels.Length);
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                int alpha = y * bitmap.RowBytes + x * 4 + 3;
                writable[alpha] = lut[writable[alpha]];
            }
        bitmap.NotifyPixelsChanged();
    }

    internal void DrawMirrorX(SKCanvas canvas)
    {
        canvas.Translate(Width, 0);
        canvas.Scale(-1, 1);
    }

    internal void DrawMirrored(SKCanvas canvas, SKBitmap bitmap)
    {
        canvas.Save();
        DrawMirrorX(canvas);
        DrawSurface(canvas, bitmap);
        canvas.Restore();
    }

    private static readonly object StaticPngGate = new();
    private static readonly Dictionary<string, (long Ticks, long Length, SKBitmap Bitmap)> StaticPngCache = new(StringComparer.Ordinal);

    internal static SKBitmap DecodeStaticPng(string path, string label)
    {
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists) throw new FileNotFoundException($"Missing PNG: {label}", full);
        string key = OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
        lock (StaticPngGate)
        {
            if (StaticPngCache.TryGetValue(key, out var hit) && hit.Ticks == info.LastWriteTimeUtc.Ticks && hit.Length == info.Length)
                return hit.Bitmap.Copy();
        }
        var decoded = SKBitmap.Decode(full) ?? throw new InvalidDataException($"Invalid PNG: {label}");
        lock (StaticPngGate)
        {
            if (StaticPngCache.TryGetValue(key, out var old)) old.Bitmap.Dispose();
            StaticPngCache[key] = (info.LastWriteTimeUtc.Ticks, info.Length, decoded.Copy());
            while (StaticPngCache.Count > 32)
            {
                var first = StaticPngCache.First();
                first.Value.Bitmap.Dispose();
                StaticPngCache.Remove(first.Key);
            }
        }
        return decoded;
    }

    internal void Overlay(SKCanvas canvas, string name, SKRect? target = null)
    {
        DrawStaticPng(canvas, Asset(name), name, target ?? Bounds);
    }

    internal static void DrawStaticPng(SKCanvas canvas, string path, string label, SKRect target, SKPaint? paint = null)
    {
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists) throw new FileNotFoundException($"Missing PNG: {label}", full);
        string key = OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
        lock (StaticPngGate)
        {
            if (StaticPngCache.TryGetValue(key, out var hit) && hit.Ticks == info.LastWriteTimeUtc.Ticks && hit.Length == info.Length)
            {
                Raster.PaintBitmap(canvas, hit.Bitmap, target, paint);
                return;
            }
        }
        var decoded = SKBitmap.Decode(full) ?? throw new InvalidDataException($"Invalid PNG: {label}");
        lock (StaticPngGate)
        {
            if (StaticPngCache.TryGetValue(key, out var old)) old.Bitmap.Dispose();
            StaticPngCache[key] = (info.LastWriteTimeUtc.Ticks, info.Length, decoded);
            while (StaticPngCache.Count > 32)
            {
                var first = StaticPngCache.First();
                first.Value.Bitmap.Dispose();
                StaticPngCache.Remove(first.Key);
            }
            Raster.PaintBitmap(canvas, decoded, target, paint);
        }
    }

    internal static void Fill(SKCanvas canvas, SKRect rect, SKColor color, SKBlendMode blend = SKBlendMode.SrcOver)
    {
        using var paint = new SKPaint { Color = color, BlendMode = blend, IsAntialias = true };
        canvas.DrawRect(rect, paint);
    }

    internal static void Gradient(SKCanvas canvas, SKRect rect, SKPoint start, SKPoint end,
        SKColor[] colors, float[] stops, SKBlendMode blend = SKBlendMode.SrcOver)
    {
        using var shader = SKShader.CreateLinearGradient(start, end, colors, stops, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, BlendMode = blend };
        canvas.DrawRect(rect, paint);
    }

    internal void VerticalGradient(SKCanvas canvas, SKColor top, SKColor bottom, SKBlendMode blend = SKBlendMode.SrcOver) =>
        Gradient(canvas, Bounds, new(), new(0, Height), [top, bottom], [0, 1], blend);

    internal void GradientMask(SKCanvas canvas, string name, Action<SKCanvas> draw, bool mirrorMaskX = false)
    {
        string path = Asset(name);
        using var gradient = Surface(surface =>
        {
            draw(surface);
            using var blend = new SKPaint { BlendMode = SKBlendMode.DstIn };
            if (mirrorMaskX)
            {
                surface.Save();
                surface.Translate(Width, 0);
                surface.Scale(-1, 1);
                DrawStaticPng(surface, path, name, Bounds, blend);
                surface.Restore();
            }
            else
            {
                DrawStaticPng(surface, path, name, Bounds, blend);
            }
        });
        DrawSurface(canvas, gradient);
    }

    internal void DrawAlphaTinted(SKCanvas canvas, Action<SKCanvas> drawMask, Action<SKCanvas> tint)
    {
        using var layer = Surface(surface =>
        {
            drawMask(surface);
            tint(surface);
        });
        DrawSurface(canvas, layer);
    }

    internal void DrawNoiseBar(SKCanvas canvas, SKRect rect)
    {
        int w = Math.Max(1, (int)MathF.Floor(rect.Width * SurfaceScaleX + 0.5f));
        int h = Math.Max(1, (int)MathF.Floor(rect.Height * SurfaceScaleY + 0.5f));
        var bounds = SKRect.Create(w, h);
        using var strip = Raster.Draw(w, h, surface =>
        {
            Gradient(surface, bounds, new(), new(0, h),
                [Color(Document.StripColorTop), Color(Document.StripColorMid), Color(Document.StripColorBottom)], [0, 0.5f, 1]);
            using var overlay = new SKPaint { BlendMode = SKBlendMode.Overlay };
            DrawStaticPng(surface, Asset("pass1-noise-bw.png"), "pass1-noise-bw.png", bounds, overlay);
        });
        Raster.PaintBitmap(canvas, strip, rect);
    }

    internal void DrawClassIcon(SKCanvas canvas, string text)
    {
        string cls = text.Trim().ToUpperInvariant();
        if (cls is "SUPPORT" or "SUPPORTER")
            cls = "SUPPORTER";
        if (cls is not ("SNIPER" or "CASTER" or "SPECIALIST" or "VANGUARD" or "MEDIC" or "DEFENDER" or "SUPPORTER" or "GUARD"))
            cls = "GUARD";
        DrawSvg(canvas, $"pass1-class-{cls}.svg");
    }

    internal static bool IsSvgBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) return false;
        string text = System.Text.Encoding.UTF8.GetString(bytes);
        int i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return false;
            if (text.AsSpan(i).StartsWith("<?", StringComparison.Ordinal))
            {
                int end = text.IndexOf("?>", i + 2, StringComparison.Ordinal);
                if (end < 0) return false;
                i = end + 2;
                continue;
            }
            if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                int end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) return false;
                i = end + 3;
                continue;
            }
            return text.AsSpan(i).StartsWith("<svg", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    internal List<StageLogoGeometry> StageLogos { get; } = [];

    internal void TrackLogo(SKRect target, float x, float y, float px, float py, bool back,
        SKCanvas? canvas = null, bool rotation = false)
    {
        if (IsDragPreview || IsBackDragPreview || target.IsEmpty) return;
        var tr = StageElementPlacement.LogoPlacement(Document);
        if (tr.Scale <= 0) return;
        // Recover neutral artwork bounds in full document pixels, removing any preview surface scale.
        var matrix = canvas?.TotalMatrix ?? SKMatrix.Identity;
        if (canvas is not null && IsScaledSurface)
            matrix = SKMatrix.Concat(SKMatrix.CreateScale(1f / SurfaceScaleX, 1f / SurfaceScaleY), matrix);
        var pivot = matrix.MapPoint(x, y);
        var rect = matrix.MapRect(target);
        px *= matrix.ScaleX;
        py *= matrix.ScaleY;
        float cx = pivot.X - tr.X * px, cy = pivot.Y - tr.Y * py;
        StageLogos.Add(new(new(back, cx + (rect.Left - pivot.X) / tr.Scale,
            cy + (rect.Top - pivot.Y) / tr.Scale, rect.Width / tr.Scale,
            rect.Height / tr.Scale, px, py, rotation), cx, cy));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SKRect> LogoAlphaBounds = new();

    internal static SKRect InkRect(SKBitmap bitmap, SKRect target, string? cacheKey = null)
    {
        var ink = cacheKey is null ? FindAlphaBounds(bitmap) : LogoAlphaBounds.GetOrAdd(cacheKey, _ => FindAlphaBounds(bitmap));
        return SKRect.Create(target.Left + target.Width * ink.Left, target.Top + target.Height * ink.Top,
            target.Width * ink.Width, target.Height * ink.Height);
    }

    private static SKRect FindAlphaBounds(SKBitmap bitmap)
    {
        int left = bitmap.Width, top = bitmap.Height, right = 0, bottom = 0;
        var pixels = bitmap.GetPixelSpan();
        bool packed = bitmap.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            byte alpha = packed ? pixels[y * bitmap.RowBytes + x * 4 + 3] : bitmap.GetPixel(x, y).Alpha;
            if (alpha == 0) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 1);
            bottom = y + 1;
        }
        return left < right ? new((float)left / bitmap.Width, (float)top / bitmap.Height,
            (float)right / bitmap.Width, (float)bottom / bitmap.Height) : SKRect.Empty;
    }

    internal SKRect PngInkRect(string name, SKRect target)
    {
        var file = new FileInfo(Asset(name));
        var ink = LogoAlphaBounds.GetOrAdd($"{file.FullName}|{file.LastWriteTimeUtc.Ticks}", _ =>
        {
            using var bitmap = SKBitmap.Decode(file.FullName);
            return FindAlphaBounds(bitmap);
        });
        return SKRect.Create(target.Left + target.Width * ink.Left, target.Top + target.Height * ink.Top,
            target.Width * ink.Width, target.Height * ink.Height);
    }

    internal void DrawTransformedLogo(SKCanvas canvas, float x, float y, SKRect ink, bool back, Action draw)
    {
        canvas.Save();
        float cx = x + Document.LogoX * Px, cy = y + Document.LogoY * Py, scale = Document.LogoScale;
        if (!ink.IsEmpty)
            TrackLogo(SKRect.Create(cx + (ink.Left - x) * scale, cy + (ink.Top - y) * scale,
                ink.Width * scale, ink.Height * scale), cx, cy, Px, Py, back, canvas);
        canvas.Translate(cx, cy);
        canvas.Scale(Document.LogoScale);
        canvas.Translate(-x, -y);
        draw();
        canvas.Restore();
    }

    internal void DrawFactionLogo(SKCanvas canvas, float x, float y, float size, bool elite)
    {
        string id = Default(Document.CardFactionLogo, "rhodes-default");
        size *= Document.LogoScale;
        x += Document.LogoX * Px;
        y += Document.LogoY * Py;
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha(elite ? (byte)255 : (byte)61) };
        if (id == "rhodes-default")
        {
            if (elite)
            {
                const string file = "elite-back-rhodes-default.png";
                var target = SKRect.Create(x - size / 2, y - size / 2, size, size);
                TrackLogo(PngInkRect(file, target), x, y, Px, Py, elite);
                Overlay(canvas, file, target);
            }
            else
            {
                using var crest = Svg("card-logo-rhodes.svg", "#000000", width: 1984, height: 1276);
                float w = 1984 * 1.38f * Px * Document.LogoScale;
                float h = 1276 * 1.38f * Px * Document.LogoScale;
                var target = SKRect.Create(x - w * (193.7f / 238.11f), y - h * (98.4f / 153.071f), w, h);
                TrackLogo(InkRect(crest, target, Asset("card-logo-rhodes.svg") + "|pass"), x, y, Px, Py, elite);
                Raster.PaintBitmap(canvas, crest, target, paint);
            }
            return;
        }

        if (id == "custom" || id.StartsWith("user-faction-", StringComparison.Ordinal))
        {
            bool fromLibrary = id.StartsWith("user-faction-", StringComparison.Ordinal);
            byte[]? libBytes = fromLibrary ? library?.TryReadFactionBytes(id) : null;
            ReadOnlySpan<byte> customSpan = fromLibrary
                ? (libBytes is { Length: > 0 } ? libBytes : ReadOnlySpan<byte>.Empty)
                : Document.CustomLogoAsset.InternalSpan;
            if (customSpan.IsEmpty)
                return;
            using var image = IsSvgBytes(customSpan)
                ? SvgTemplateRenderer.RenderXml(System.Text.Encoding.UTF8.GetString(customSpan), Math.Max(1, (int)size), Math.Max(1, (int)size), Top, Bottom, "#FFFFFF")
                : (fromLibrary ? SKBitmap.Decode(libBytes!) : DecodeCustomAssetBitmap(Document.CustomLogoAsset))
                    ?? throw new InvalidDataException("Invalid custom faction logo.");
            float fit = size / (elite ? Math.Max(image.Width, image.Height) : image.Height);
            float w = image.Width * fit, h = image.Height * fit;
            using var tint = elite && Document.LogoTintImage ? SKColorFilter.CreateBlendMode(SKColors.White, SKBlendMode.SrcIn) : null;
            paint.ColorFilter = tint;
            var target = SKRect.Create(x - w / 2, y - h / 2, w, h);
            TrackLogo(InkRect(image, target), x, y, Px, Py, elite);
            Raster.PaintBitmap(canvas, image, target, paint);
            return;

            static SKBitmap? DecodeCustomAssetBitmap(ImmutableMediaBytes asset)
            {
                using var s = asset.OpenReadStream();
                return SKBitmap.Decode(s);
            }
        }

        using var factions = JsonDocument.Parse(File.ReadAllText(Asset("factions.json")));
        foreach (var faction in factions.RootElement.EnumerateArray())
        {
            if (faction.GetProperty("id").GetString() != id)
                continue;
            float sw = faction.GetProperty("w").GetSingle();
            float sh = faction.GetProperty("h").GetSingle();
            float fit = size / (elite ? Math.Max(sw, sh) : sh);
            float w = sw * fit;
            float h = sh * fit;
            string file = faction.GetProperty("file").GetString()!["./templates/".Length..];
            using var emblem = Svg(file, width: Math.Max(1, (int)MathF.Round(w)), height: Math.Max(1, (int)MathF.Round(h)));
            using var white = elite ? SKColorFilter.CreateBlendMode(SKColors.White, SKBlendMode.SrcIn) : null;
            paint.ColorFilter = white;
            var target = SKRect.Create(x - w / 2, y - h / 2, w, h);
            TrackLogo(InkRect(emblem, target), x, y, Px, Py, elite);
            Raster.PaintBitmap(canvas, emblem, target, paint);
            break;
        }
    }

    internal ShapedRun Shape(string text, float size, float weight, float trackingPx = 0)
        => Fonts.ShapeAndMeasure(text, FontPath(MiSans), size, [new("wght", weight)], trackingPx / size);

    internal void Meta(SKCanvas canvas, string text, float size, float weight, float x, float y)
        => Fonts.DrawShapedText(canvas, Shape(text, size, weight), x, y, SKColors.White);

    internal void InlineName(SKCanvas canvas, string main, string sub, float mainSize, float subSize,
        float tracking, float width, float x, float y)
    {
        ShapedRun ShapeName(string text, float size) => fonts.ShapeAndMeasure(text, FontPath(Bebas), size,
            null, MathF.Round(tracking * size * 100) / 100 / size);
        var mainRun = ShapeName(main, mainSize);
        var subRun = ShapeName(sub, subSize);
        float space = sub.Length > 0 ? ShapeName(" ", mainSize).Width : 0;
        float total = mainRun.Width + space + subRun.Width;
        if (total > width)
        {
            float fit = width / total;
            mainRun = ShapeName(main, mainSize * fit);
            subRun = ShapeName(sub, subSize * fit);
            space = sub.Length > 0 ? ShapeName(" ", mainSize * fit).Width : 0;
        }
        fonts.DrawShapedText(canvas, mainRun, x, y, SKColors.White);
        fonts.DrawShapedText(canvas, subRun, x + mainRun.Width + space, y, SKColors.White);
    }

    internal void Barcode39(SKCanvas canvas, string text, float x, float y, float bar, float module,
        float max, SKColor ink, bool vertical = false)
    {
        var bars = Code39.Layout(text, module, max, Document.PassBarcodeRatio, Document.PassBarcodeStartStop,
            Document.PassBarcodeEdgeStroke, vertical);
        using var paint = new SKPaint { Color = ink, IsAntialias = true };
        foreach (var run in bars)
        {
            var rect = vertical ? SKRect.Create(x, y + run.Offset, bar, run.Extent)
                : SKRect.Create(x + run.Offset, y, run.Extent, bar);
            canvas.DrawRect(rect, paint);
        }
    }

    internal void Text(SKCanvas canvas, string text, string font, float points, float tracking,
        SKColor color, float x, float baseline, float maxWidth)
    {
        var run = fonts.ShapeAndMeasure(text, FontPath(font), points * template.Dpi / 72f, trackingEm: tracking);
        if (run.Width > maxWidth)
            run = fonts.ShapeAndMeasure(text, run.FontPath, run.SizePx * maxWidth / run.Width, trackingEm: tracking);
        fonts.DrawShapedText(canvas, run, x, baseline, color);
    }

    internal RenderResult Complete(SKBitmap portrait, SKBitmap color, SKBitmap white, SKBitmap readableBack,
        SKBitmap? overlay = null, SKBitmap? opaqueBack = null, int whiteX = 0, SKBitmap? previewWhite = null)
    {
        using var preview = Surface(canvas =>
        {
            DrawSurface(canvas, portrait);
            if (overlay is not null)
                DrawSurface(canvas, overlay);
            else
            {
                DrawPreviewLayer(canvas, color);
                if (previewWhite is not null)
                    DrawSurface(canvas, previewWhite);
                else if (!IsScaledSurface)
                    canvas.DrawBitmap(white, whiteX, 0);
                else
                    Raster.PaintBitmap(canvas, white, SKRect.Create(whiteX, 0, Width - whiteX, Height));
            }
        });
        if (PreviewOnly)
        {
            return new RenderResult(template, [], Raster.GetBufferScaled(preview, PreviewMaxEdge))
            {
                BackPreview = Raster.GetBufferScaled(readableBack, PreviewMaxEdge)
            };
        }

        using var back = Surface(canvas => DrawMirrored(canvas, readableBack));
        using var ink = Surface(canvas =>
        {
            if (opaqueBack is null)
                canvas.DrawBitmap(back, 0, 0);
            else
                DrawMirrored(canvas, opaqueBack);
            Fill(canvas, Bounds, SKColors.Black, SKBlendMode.SrcIn);
        });
        var layers = new List<RenderedLayer>
        {
            Layer(LayerRole.WhiteInkBack, "背面白墨", ink),
            Layer(LayerRole.Back, "背面", back),
            Layer(LayerRole.Character, "人物层", portrait),
            Layer(LayerRole.TextColor, "文字层-彩", color),
            Layer(LayerRole.TextWhite, "文字层-白", white, whiteX)
        };
        if (overlay is not null)
            layers.Add(Layer(LayerRole.TextOverlay, "文字层", overlay));
        return new RenderResult(template, layers.AsReadOnly(), Raster.GetBuffer(preview))
        {
            BackPreview = Raster.GetBuffer(readableBack)
        };
    }

    private static RenderedLayer Layer(LayerRole role, string name, SKBitmap bitmap, int x = 0) =>
        new(role, name, Raster.GetBuffer(bitmap), x);

    internal static string Default(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;
    internal FontEngine Fonts => fonts;
    internal string FontPath(string font) => Path.Combine(assetsRoot, "fonts", font);
}
