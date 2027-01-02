using System.Runtime.CompilerServices;
using Merch.Core;

namespace Merch.Rendering;

public static class ProjectMediaValidator
{
    // Keep only successful dimensions. Undo and autosave share the same immutable
    // bytes, and discarding a history entry must not keep its images alive.
    private sealed record Dimensions(int Width, int Height);
    private static readonly ConditionalWeakTable<ImmutableMediaBytes, Dimensions> Validated = new();

    public static (int Width, int Height) ValidateRaster(ImmutableMediaBytes image)
    {
        var size = Validated.GetValue(image, static bytes =>
        {
            using var input = bytes.OpenReadStream();
            var decoded = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(input, 512,
                "图片不完整或无法解码 / Invalid project media.");
            using var bitmap = decoded.Bitmap;
            return new Dimensions(decoded.NaturalWidth, decoded.NaturalHeight);
        });
        return (size.Width, size.Height);
    }

    public static void ValidateImages(IReadOnlyDictionary<string, ImmutableMediaBytes> images, int width, int height)
    {
        // The archive omits empty slots. Logo entries may contain SVG and are
        // checked by the format-specific importer before assignment.
        bool hasFront = images.TryGetValue("front", out var front) && !front.IsEmpty;
        if (hasFront != (width > 0 && height > 0))
            throw new InvalidDataException("Invalid project portrait dimensions.");
        foreach (var (id, bytes) in images)
        {
            if (bytes.IsEmpty || id.StartsWith("logo-", StringComparison.Ordinal)) continue;
            var size = ValidateRaster(bytes);
            if (id == "front" && size != (width, height))
                throw new InvalidDataException("Invalid project portrait dimensions.");
        }
    }
}
