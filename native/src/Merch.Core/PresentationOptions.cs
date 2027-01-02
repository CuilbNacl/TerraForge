namespace Merch.Core;

public enum PromoLayout { Template, Pair, Staggered, Front, Back, Tilted }

// A reusable camera bookmark belongs to this installation, not the print document.
internal sealed record CameraBookmark(float Yaw, float Pitch, float Distance, float PanX, float PanY,
    double Front, double Back, bool Sync, int Layout)
{
    public bool IsValid() => float.IsFinite(Yaw) && Pitch is >= -1.30f and <= 1.30f && Distance is >= 55 and <= 1400
        && Math.Abs(PanX) <= 100000 && Math.Abs(PanY) <= 100000 && Front is >= 0 and <= 360
        && Back is >= 0 and <= 360 && Layout is >= 0 and <= 2;
}

internal static class LayerInspection
{
    public static bool IsBack(LayerRole role) => role is LayerRole.Back or LayerRole.WhiteInkBack;

    // Some external templates use the same role and display name on more than one plate.
    public static IEnumerable<(LayerRole Role, string Name, int Occurrence)> Keys(IReadOnlyList<RenderedLayer> layers)
    {
        var counts = new Dictionary<(LayerRole, string), int>();
        foreach (var layer in layers)
        {
            var key = (layer.Role, layer.Name);
            int occurrence = counts.GetValueOrDefault(key);
            counts[key] = occurrence + 1;
            yield return (layer.Role, layer.Name, occurrence);
        }
    }
}
