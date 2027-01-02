using Merch.Core;
using Merch.Rendering.Fonts;
using Merch.Rendering.Templates.Akmt;
using Merch.Rendering.Templates.BuiltIn;

namespace Merch.Rendering;

public sealed class RenderService : IDisposable
{
    private readonly FontEngine _fonts = new();
    private readonly BitmapDecodeCache _images = new();

    public (SkiaSharp.SKBitmap Bitmap, int NaturalWidth, int NaturalHeight) CopyPortraitForEditing(
        DocumentSnapshot snapshot, int maxEdge) => _images.CopyForEditing(snapshot, maxEdge);

    private static FileStream? LockSource(DocumentSnapshot doc) =>
        doc.ExpectedPortraitToken != null && doc.PortraitAsset.IsEmpty && doc.PortraitFilePath is { Length: > 0 } path
            ? PortraitSourceValidator.OpenVerified(path, doc.ExpectedPortraitToken) : null;

    public RenderResult Render(DocumentSnapshot snapshot, string assetsRoot, AkmtTemplatePackage? externalPackage = null, CustomLibraryStore? library = null)
    {
        using var sourceLock = LockSource(snapshot);
        RenderResult result;
        if (externalPackage is not null)
        {
            result = AkmtRenderer.Render(snapshot, externalPackage, assetsRoot, _fonts, _images);
        }
        else
        {
            result = RenderBuiltIn(CreateArtwork(snapshot, assetsRoot, library))
                ?? throw new InvalidOperationException("The built-in renderer did not produce an export result.");
        }
        if (result.PortraitSourceStamp is null && snapshot.PortraitAsset.IsEmpty && !string.IsNullOrWhiteSpace(snapshot.PortraitFilePath))
        {
            var stamp = PortraitSourceValidator.ValidateSnapshotSource(snapshot, requireFullContentHash: true);
            result = result with { PortraitSourceStamp = stamp?.CacheToken };
        }
        return result;
    }

    public RenderResult RenderPreview(DocumentSnapshot snapshot, string assetsRoot, AkmtTemplatePackage? externalPackage = null, CustomLibraryStore? library = null, int maxPreviewEdge = 1280)
    {
        using var sourceLock = LockSource(snapshot);
        RenderResult result;
        if (externalPackage is not null)
        {
            result = AkmtRenderer.Render(snapshot, externalPackage, assetsRoot, _fonts, _images,
                previewOnly: true, maxPreviewEdge: maxPreviewEdge);
        }
        else
        {
            var art = CreateArtwork(snapshot, assetsRoot, library);
            art.PreviewOnly = true;
            art.PreviewMaxEdge = maxPreviewEdge;
            result = RenderBuiltIn(art)
                ?? throw new InvalidOperationException("The built-in renderer did not produce a preview result.");
        }
        if (result.PortraitSourceStamp is null && snapshot.PortraitAsset.IsEmpty && !string.IsNullOrWhiteSpace(snapshot.PortraitFilePath))
        {
            var stamp = PortraitSourceValidator.ValidateSnapshotSource(snapshot, requireFullContentHash: false);
            result = result with { PortraitSourceStamp = stamp?.CacheToken };
        }
        return result;
    }

    public PreviewSandwich RenderPreviewSandwich(DocumentSnapshot snapshot, string assetsRoot, CustomLibraryStore? library = null, AkmtTemplatePackage? externalPackage = null)
    {
        PortraitSourceValidator.ValidateSnapshotSource(snapshot);
        if (externalPackage is not null)
            return AkmtRenderer.RenderPreviewSandwich(snapshot, externalPackage, assetsRoot, _fonts, _images);
        var art = CreateArtwork(snapshot, assetsRoot, library);
        art.IsDragPreview = true;
        RenderBuiltIn(art);
        return art.DragPreview ?? throw new InvalidOperationException("The built-in renderer did not produce drag layers.");
    }

    public BackPreviewSandwich? RenderBackPreviewSandwich(DocumentSnapshot snapshot, string assetsRoot, CustomLibraryStore? library = null)
    {
        if (!StageElementPlacement.SupportsBackImage(snapshot.TemplateId.Value))
            return null;
        PortraitSourceValidator.ValidateSnapshotSource(snapshot);
        var art = CreateArtwork(snapshot, assetsRoot, library);
        art.IsBackDragPreview = true;
        RenderBuiltIn(art);
        return art.BackDragPreview;
    }

    public PreviewSandwich RenderCutoutReference(DocumentSnapshot snapshot, string assetsRoot,
        CustomLibraryStore? library, AkmtTemplatePackage? externalPackage)
    {
        return externalPackage is null
            ? RenderPreviewSandwich(snapshot with { PortraitMask = null }, assetsRoot, library)
            : AkmtRenderer.RenderCutoutReference(snapshot, externalPackage, assetsRoot, _fonts, _images);
    }

    private TemplateArtwork CreateArtwork(DocumentSnapshot snapshot, string assetsRoot, CustomLibraryStore? library)
    {
        var definition = TemplateCatalog.Load(assetsRoot).Get(snapshot.TemplateId);
        if (!float.IsFinite(snapshot.TextScale) || snapshot.TextScale <= 0 || snapshot.TextScale > 10)
            throw new ArgumentOutOfRangeException(nameof(snapshot), "Text scale must be positive and at most 10.");
        SvgTemplateRenderer.ParseColor(snapshot.ColorTop);
        SvgTemplateRenderer.ParseColor(snapshot.ColorBottom);
        return new TemplateArtwork(snapshot, definition, assetsRoot, _fonts, library, _images);
    }

    private static RenderResult? RenderBuiltIn(TemplateArtwork art)
    {
        var result = art.Definition.Id switch
        {
            "ram" => RamRenderer.Render(art),
            "pass1" => PassRenderer.Render(art, pass2: false),
            "pass2" => PassRenderer.Render(art, pass2: true),
            "elite" => EliteRenderer.Render(art),
#if EDITION_FULL
            "as25" => As25Renderer.Render(art),
            "card" => CardRenderer.Render(art),
            "endfield" => EndfieldRenderer.Render(art),
            "skinpass" => SkinpassRenderer.Render(art),
            "badge" => BadgeRenderer.Render(art),
            "nameplate" => NameplateRenderer.Render(art),
            "floppy" => FloppyRenderer.Render(art),
            "hangtag" => HangtagRenderer.Render(art),
#endif
            _ => throw new InvalidOperationException($"No renderer registered for '{art.Definition.Id}'.")
        };
        return result is null ? null : result with
        {
            StageLogos = art.StageLogos.ToArray(),
            PortraitSourceStamp = art.UsedPortraitSourceStamp
        };
    }

    public RgbaBuffer RenderPromo(DocumentSnapshot snapshot, RenderResult result, string assetsRoot, AkmtTemplatePackage? externalPackage = null) =>
        PromoRenderer.Render(snapshot, result, assetsRoot, externalPackage);

    public void Dispose()
    {
        _images.Dispose();
        _fonts.Dispose();
    }
}
