using System.Numerics;
using Merch.Core;

namespace Merch.Viewport3D;

public sealed record MaterialLayer(RenderedLayer Artwork, float DepthMm, float Opacity);
public sealed record CameraPreset(Vector3 Eye, Vector3 Target, Vector3 Up, float VerticalFovDegrees);
public sealed record AcrylicSceneSnapshot(float WidthMm, float HeightMm, float ThicknessMm,
    IReadOnlyList<MaterialLayer> Layers, CameraPreset Camera)
{
    public ContourMeshBuilder.AcrylicSlabMesh? Mesh { get; init; }
    public IReadOnlyList<(Vector3 Pos, float RotRad)> Cards { get; init; } = [(Vector3.Zero, 0f)];
}

public enum AcrylicLayoutMode { Dual, Front, Back }

public static class AcrylicFraming
{
    public const int ExportSize = 2048;
    public const float VerticalFovDegrees = 32f;

    // Studio's world unit is 10 mm. Keep the eye independent of the window's aspect ratio.
    public static (float Yaw, float Pitch, float Distance) Preset(string id, AcrylicLayoutMode layout, string preset)
    {
        float d = layout == AcrylicLayoutMode.Dual
            ? id switch { "floppy" or "hangtag" => 290f, "card" => 230f, _ => 240f }
            : id == "card" ? 150f : 210f;
        return preset switch
        {
            "hero" => (5f * MathF.PI / 180f, MathF.Atan(0.04f), d * MathF.Sqrt(1 + 0.04f * 0.04f)),
            "edge" => (MathF.Atan2(0.52f, 0.84f), MathF.Atan2(0.14f, MathF.Sqrt(0.52f * 0.52f + 0.84f * 0.84f)),
                d * new Vector3(0.52f, 0.14f, 0.84f).Length()),
            _ => (0f, 0f, d)
        };
    }

    // Project each world-space point along the light rays onto the backdrop z = planeZ.
    public static Matrix4x4 ProjectShadow(Vector3 light, float planeZ)
    {
        float x = light.X / light.Z, y = light.Y / light.Z;
        return new(1, 0, 0, 0, 0, 1, 0, 0, -x, -y, 0, 0, x * planeZ, y * planeZ, planeZ, 1);
    }

    public static CameraPreset Camera(float yaw, float pitch, float distance, float panX, float panY)
    {
        var target = new Vector3(panX, panY, 0);
        float horizontal = distance * MathF.Cos(pitch);
        var eye = target + new Vector3(horizontal * MathF.Sin(yaw), distance * MathF.Sin(pitch), horizontal * MathF.Cos(yaw));
        return new(eye, target, Vector3.UnitY, VerticalFovDegrees);
    }

    public static List<(Vector3 Pos, float RotRad)> Cards(string id, AcrylicLayoutMode layout, float frontAngle, float backAngle)
    {
        float front = frontAngle * MathF.PI / 180f;
        float back = MathF.PI + backAngle * MathF.PI / 180f;
        if (layout == AcrylicLayoutMode.Front) return [(Vector3.Zero, front)];
        if (layout == AcrylicLayoutMode.Back) return [(Vector3.Zero, back)];
        // External Studio templates retain their external ID even when using a built-in die.
        Vector3 offset = id switch
        {
            "card" or "nameplate" => new(0f, 30.5f, 0f),
            "floppy" => new(-52.5f, 0f, 0f),
            "hangtag" => new(-48.5f, 0f, 0f),
            "badge" => new(-33f, 0f, 0f),
            "pass1" or "pass2" or "endfield" or "elite" or "as25" or "skinpass" => new(-31f, 0f, 0f),
            _ => new(-27.5f, 0f, 0f)
        };
        return [(offset, front), (-offset, back)];
    }
}

public interface IAcrylicRenderer
{
    RgbaBuffer Render(AcrylicSceneSnapshot scene, int width, int height, CancellationToken cancellationToken = default);
}
