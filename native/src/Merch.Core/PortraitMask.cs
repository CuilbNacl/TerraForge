namespace Merch.Core;

public enum PortraitMaskOperation { Add, Subtract, Intersect, Exclude }

public readonly record struct MaskAnchor(float X, float Y, float InX, float InY, float OutX, float OutY);

public sealed record PortraitMaskShape(PortraitMaskOperation Operation, bool Closed, IReadOnlyList<MaskAnchor> Points)
{
    public string? Name { get; init; }
    public bool Hidden { get; init; }
    public bool Locked { get; init; }
}

public sealed record PortraitMask(IReadOnlyList<PortraitMaskShape> Shapes, bool StartOpaque = true,
    bool Invert = false, float FeatherPx = 0, bool UseDefaultFrame = false);

public static class PortraitPlacement
{
    public const float NameplateFrameLeft = 214f / 2117f;
    public const float NameplateFrameRight = 875f / 2117f;

    public static (float X, float Y, float W, float H) ComputeRect(
        string templateId, int docW, int docH, int portraitW, int portraitH,
        float scaleFactor, float offsetX, float offsetY,
        float scaleX = 1f, float scaleY = 1f)
    {
        if (portraitW <= 0 || portraitH <= 0 || docW <= 0 || docH <= 0)
            return (0, 0, 0, 0);
        bool pass1 = string.Equals(templateId, "pass1", StringComparison.OrdinalIgnoreCase);
        bool eliteOrExt = string.Equals(templateId, "elite", StringComparison.OrdinalIgnoreCase)
            || templateId.StartsWith("ext:", StringComparison.OrdinalIgnoreCase);
        float fraction = pass1 ? 0.72f : eliteOrExt ? 0.88f : 1f;
        float baseScale = docH * fraction / portraitH * scaleFactor;
        float baseW = portraitW * baseScale;
        float baseH = portraitH * baseScale;
        float baseY = eliteOrExt ? docH - baseH : (docH * (pass1 ? 0.62f : 1f) - baseH) / 2f;
        float cx = docW / 2f + offsetX;
        float cy = baseY + baseH / 2f + offsetY;
        float w = baseW * MathF.Max(0.05f, scaleX);
        float h = baseH * MathF.Max(0.05f, scaleY);
        return (cx - w / 2f, cy - h / 2f, w, h);
    }
}
