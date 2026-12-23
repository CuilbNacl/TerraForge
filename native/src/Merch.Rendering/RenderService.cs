using Merch.Core;
using Merch.Rendering.Fonts;
using Merch.Rendering.Templates.Akmt;
using Merch.Rendering.Templates.BuiltIn;

namespace Merch.Rendering;

public sealed class RenderService : IDisposable
{
    private readonly FontEngine _fonts = new();
    private readonly BitmapDecodeCache _images = new();

    public RenderResult Render(DocumentSnapshot snapshot, string assetsRoot, AkmtTemplatePackage? externalPackage = null, CustomLibraryStore? library = null)
    {
        if (externalPackage is not null)
            return AkmtRenderer.Render(snapshot, externalPackage, assetsRoot, _fonts, _images);

        var definition = TemplateCatalog.Load(assetsRoot).Get(snapshot.TemplateId);
        if (!float.IsFinite(snapshot.TextScale) || snapshot.TextScale <= 0 || snapshot.TextScale > 10)
            throw new ArgumentOutOfRangeException(nameof(snapshot), "Text scale must be positive and at most 10.");
        SvgTemplateRenderer.ParseColor(snapshot.ColorTop);
        SvgTemplateRenderer.ParseColor(snapshot.ColorBottom);
        var art = new TemplateArtwork(snapshot, definition, assetsRoot, _fonts, library, _images);
        return definition.Id switch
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
            _ => throw new InvalidOperationException($"No renderer registered for '{definition.Id}'.")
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
