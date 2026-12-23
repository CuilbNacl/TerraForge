using System.Numerics;
using Merch.Core;

namespace Merch.Viewport3D;

public sealed record MaterialLayer(RenderedLayer Artwork, float DepthMm, float Opacity);
public sealed record CameraPreset(Vector3 Eye, Vector3 Target, Vector3 Up, float VerticalFovDegrees);
public sealed record AcrylicSceneSnapshot(float WidthMm, float HeightMm, float ThicknessMm,
    IReadOnlyList<MaterialLayer> Layers, CameraPreset Camera);

public interface IAcrylicRenderer
{
    RgbaBuffer Render(AcrylicSceneSnapshot scene, int width, int height, CancellationToken cancellationToken = default);
}
