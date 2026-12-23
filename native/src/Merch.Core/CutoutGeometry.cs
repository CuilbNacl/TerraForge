namespace Merch.Core;

public static class CutoutGeometry
{
    public static (float X, float Y) SnapAngle45(float ox, float oy, float tx, float ty)
    {
        float dx = tx - ox, dy = ty - oy;
        float step = MathF.PI / 4;
        float angle = MathF.Round(MathF.Atan2(dy, dx) / step) * step;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        return (ox + MathF.Cos(angle) * length, oy + MathF.Sin(angle) * length);
    }

    public static bool IsShapeMostlyInsideExistingAdd(IReadOnlyList<MaskAnchor> candidate,
        IReadOnlyList<PortraitMaskShape> existingShapes)
    {
        if (candidate.Count < 3) return false;
        float cx = candidate.Average(p => p.X), cy = candidate.Average(p => p.Y);
        int threshold = (3 * (candidate.Count + 1) + 4) / 5;
        foreach (var shape in existingShapes)
        {
            if (!shape.Closed || shape.Operation != PortraitMaskOperation.Add || shape.Points.Count < 3)
                continue;
            var polygon = Flatten(shape.Points);
            int hits = Contains(cx, cy) ? 1 : 0;
            hits += candidate.Count(p => Contains(p.X, p.Y));
            if (hits >= threshold) return true;

            bool Contains(float x, float y)
            {
                int winding = 0;
                var a = polygon[^1];
                foreach (var b in polygon)
                {
                    float cross = (b.X - a.X) * (y - a.Y) - (x - a.X) * (b.Y - a.Y);
                    if (cross == 0 && x >= Math.Min(a.X, b.X) && x <= Math.Max(a.X, b.X)
                        && y >= Math.Min(a.Y, b.Y) && y <= Math.Max(a.Y, b.Y))
                        return true;
                    if (a.Y <= y && b.Y > y && cross > 0) winding++;
                    if (a.Y > y && b.Y <= y && cross < 0) winding--;
                    a = b;
                }
                return winding != 0;
            }
        }
        return false;
    }

    private static List<(float X, float Y)> Flatten(IReadOnlyList<MaskAnchor> points)
    {
        const int subdivisions = 32;
        var polygon = new List<(float, float)>(points.Count * subdivisions);
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            for (int j = 0; j < subdivisions; j++)
            {
                float t = j / (float)subdivisions, s = 1 - t;
                polygon.Add((Cubic(a.X, a.OutX, b.InX, b.X), Cubic(a.Y, a.OutY, b.InY, b.Y)));
                float Cubic(float p0, float p1, float p2, float p3) =>
                    s * s * s * p0 + 3 * s * s * t * p1 + 3 * s * t * t * p2 + t * t * t * p3;
            }
        }
        return polygon;
    }

    public static MaskAnchor ToggleAnchorSmooth(IReadOnlyList<MaskAnchor> points, int index)
    {
        var a = points[index];
        if (a.InX != a.X || a.InY != a.Y || a.OutX != a.X || a.OutY != a.Y)
            return new(a.X, a.Y, a.X, a.Y, a.X, a.Y);

        var prev = points[(index + points.Count - 1) % points.Count];
        var next = points[(index + 1) % points.Count];
        float dx = 0.2f * (next.X - prev.X), dy = 0.2f * (next.Y - prev.Y);
        return new(a.X, a.Y, a.X - dx, a.Y - dy, a.X + dx, a.Y + dy);
    }
}
