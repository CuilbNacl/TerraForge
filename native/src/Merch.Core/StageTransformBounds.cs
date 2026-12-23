namespace Merch.Core;

public readonly record struct StageTransformBounds(bool OnBackCard, float X, float Y, float Width, float Height,
    float OffsetScaleX, float OffsetScaleY, bool SupportsRotation = false);

/// <summary>The renderer's untransformed artwork bounds and scale/rotation pivot, in document pixels.</summary>
public readonly record struct StageLogoGeometry(StageTransformBounds Bounds, float PivotX, float PivotY);
