using Merch.Core;
using SkiaSharp;

namespace Merch.Rendering;

public static class StageElementPlacement
{
    public static bool SupportsBackImage(string? id) => id is "ram" or "card" or "nameplate" or "floppy" or "skinpass";

    public static PreviewPortraitPlacement FrontPortrait(TemplateDefinition template)
    {
        var placement = new PreviewPortraitPlacement(template.Id, template.Width, template.Height);
        if (template.FullHeightPortrait) return placement.CanvasAligned();
        float w = template.Width, h = template.Height;
        return template.Id switch
        {
            "card" => placement with { PortraitBox = SKRect.Create(112 * w / 1984, 113 * h / 1276,
                400 * w / 1984, 962 * h / 1276), Cover = true, OffsetScaleX = w / 1984, OffsetScaleY = h / 1276 },
            "nameplate" => placement with { PortraitBox = SKRect.Create(544 * w / 2117, h * .04f, 0, h * .96f),
                Bottom = true, OffsetScaleX = w / 2117, OffsetScaleY = h / 1370 },
            "floppy" => placement with { PortraitBox = FloppySticker(template) },
            "hangtag" => placement with { PortraitBox = SKRect.Create(w, h), Cover = true },
            "skinpass" => placement with { PortraitBox = SKRect.Create(w, h) },
            _ => placement
        };
    }

    public static SKRect? BackFrame(TemplateDefinition template)
    {
        float px = template.Width / 1984f, py = template.Height / 1276f;
        return template.Id switch
        {
            "card" => SKRect.Create(179 * px, 118 * py, 1593 * px, 933 * py),
            "floppy" => FloppySticker(template),
            _ => null
        };
    }

    public static StageTransformBounds? ComputeBackPortraitRect(TemplateDefinition template, int imageWidth, int imageHeight,
        float scale, float x, float y)
    {
        if (!SupportsBackImage(template.Id) || imageWidth <= 0 || imageHeight <= 0 || scale <= 0)
            return null;

        float w = template.Width, h = template.Height;
        float px = 1, py = 1;
        SKRect rect;
        switch (template.Id)
        {
            case "card":
                px = w / 1984; py = h / 1276;
                rect = PreviewPortraitPlacement.Place(imageWidth, imageHeight,
                    BackFrame(template)!.Value, scale, x * px, y * py, cover: true, bottom: false);
                break;
            case "nameplate":
                px = w / 2117; py = h / 1370;
                rect = PreviewPortraitPlacement.Place(imageWidth, imageHeight,
                    SKRect.Create(w * 0.72f, h * 0.025f, 0, h * 0.95f), scale, x * px, y * py, cover: false, bottom: false);
                break;
            case "floppy":
                rect = PreviewPortraitPlacement.Place(imageWidth, imageHeight, FloppySticker(template), scale, x, y, cover: false, bottom: false);
                break;
            default:
                var (left, top, width, height) = PortraitPlacement.ComputeRect(template.Id, template.Width, template.Height,
                    imageWidth, imageHeight, scale, x, y);
                rect = SKRect.Create(left, top, width, height);
                break;
        }
        return new(true, rect.Left, rect.Top, rect.Width, rect.Height, px, py);
    }

    internal static SKRect FloppySticker(TemplateDefinition template)
    {
        float top = 968 * (template.Height / 2315f), height = template.Height - top;
        return SKRect.Create(0, top - height * 0.075f, template.Width, height * 1.15f);
    }

    internal static SKRect BackPortraitRect(TemplateDefinition template, DocumentSnapshot snapshot, int width, int height) =>
        ComputeBackPortraitRect(template, width, height, snapshot.BackImageScale, snapshot.BackImageX, snapshot.BackImageY)
            is { } b ? SKRect.Create(b.X, b.Y, b.Width, b.Height) : SKRect.Empty;

    public static ImagePlacement LogoPlacement(DocumentSnapshot snapshot) => snapshot.TemplateId.Value switch
    {
        "skinpass" => snapshot.SkinpassFrontBrand,
        "hangtag" when snapshot is { LogoX: 0, LogoY: 0, LogoScale: 1 } => snapshot.HangtagBrandTransform,
        _ => new(snapshot.LogoX, snapshot.LogoY, snapshot.LogoScale)
    };

    public static StageTransformBounds ComputeLogoRect(StageLogoGeometry geometry, DocumentSnapshot snapshot) =>
        ComputeLogoRect(geometry, LogoPlacement(snapshot));

    public static StageTransformBounds ComputeLogoRect(StageLogoGeometry geometry, ImagePlacement placement)
    {
        var b = geometry.Bounds;
        return b with
        {
            X = geometry.PivotX + (b.X - geometry.PivotX) * placement.Scale + placement.X * b.OffsetScaleX,
            Y = geometry.PivotY + (b.Y - geometry.PivotY) * placement.Scale + placement.Y * b.OffsetScaleY,
            Width = b.Width * placement.Scale,
            Height = b.Height * placement.Scale
        };
    }
}
