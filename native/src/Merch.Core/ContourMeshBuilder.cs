using System.Numerics;

namespace Merch.Core;

/// <summary>
/// Pure C# die-cut contour triangulator (Earcut with hole bridging) + physical acrylic slab mesh builder.
/// Matches real manufactured acrylic geometry:
/// - Front face (+halfZ): razor-clean 45° micro-bevel chamfer b = min(0.10*t, 0.50 mm)
/// - Back face (-halfZ): crisp 90° flat straight edge (NO back bevel!)
/// - Side walls carry BOTH perimeter UV and nearest artwork-edge UV (artUv) + surfaceType tag:
///     0 = outer vertical wall (TIR side refraction sampling _texMid/_texBack)
///     1 = front micro-bevel chamfer (bright studio rim gleam)
///     2 = inner hole wall (pure glassy highlight, zero outer bleed)
///     3 = flat cap / UV print plane
/// Interleaved vertex format: pos(3) + norm(3) + uv(2) + artUv(2) + surfType(1) = 11 floats.
/// </summary>
public static class ContourMeshBuilder
{
    public const float PtToMm = 25.4f / 72f;
    public const int FloatsPerVertex = 11;

    public sealed record AcrylicSlabMesh(
        float WidthMm,
        float HeightMm,
        float ThicknessMm,
        float BevelMm,
        float[] CapFrontVertices,
        float[] CapBackVertices,
        float[] CapFrontBevelVertices,
        float[] EdgeVertices,
        int CapVertexCount,
        int CapFrontBevelVertexCount,
        int EdgeVertexCount);

    public static AcrylicSlabMesh Build(TemplateContours.CutContour contour, float thicknessMm, bool studioBevel = false)
    {
        if (!float.IsFinite(contour.ArtboardW) || contour.ArtboardW <= 0f || !float.IsFinite(contour.ArtboardH) || contour.ArtboardH <= 0f)
            throw new ArgumentException("Contour artboard dimensions must be finite and positive.", nameof(contour));

        float tMm = float.IsFinite(thicknessMm) ? Math.Max(0.8f, thicknessMm) : 4.0f;
        float halfZ = tMm * 0.5f;
        float ox = contour.ArtboardW * 0.5f;
        float oy = contour.ArtboardH * 0.5f;
        float wMm = contour.ArtboardW * PtToMm;
        float hMm = contour.ArtboardH * PtToMm;

        // Front-only micro-bevel chamfer: b = min(0.10 * t, 0.50 mm)
        float bev = Math.Clamp(MathF.Min(tMm * 0.10f, 0.50f), 0.08f, 0.50f);

        var outer = CleanLoop(contour.Outer.Select(p => new Vector2((p.X - ox) * PtToMm, (p.Y - oy) * PtToMm)).ToList());
        if (outer.Count < 3)
            throw new InvalidOperationException("Outer contour must have at least 3 distinct vertices.");
        if (SignedArea(outer) < 0) outer.Reverse();

        var holes = new List<List<Vector2>>();
        foreach (var h in contour.Holes)
        {
            var hl = CleanLoop(h.Select(p => new Vector2((p.X - ox) * PtToMm, (p.Y - oy) * PtToMm)).ToList());
            if (hl.Count >= 3 && MathF.Abs(SignedArea(hl)) > 0.01f)
            {
                if (SignedArea(hl) > 0) hl.Reverse();
                holes.Add(hl);
            }
        }

        var capTris = TriangulateWithHoles(outer, holes);

        // Share exact bevel-termination rings with EmitRingWalls so outer & hole chamfers seal cleanly with zero seams.
        if (studioBevel) bev = 0f; // Studio extrudes outward from the original print outline on both faces.
        float outerLip = bev * 0.85f;
        float holeBev = bev * 0.45f;
        float holeLip = holeBev * 0.85f;
        var outerInset = OffsetLoopInward(outer, outerLip);
        if (outerInset.Count < 3 || SignedArea(outerInset) <= 1e-4f)
        {
            bev = 0f;
            outerLip = 0f;
            holeBev = 0f;
            holeLip = 0f;
            outerInset = outer;
        }
        var holesInset = new List<List<Vector2>>(holes.Count);
        foreach (var h in holes)
        {
            var hi = holeLip > 0f ? OffsetLoopInward(h, holeLip) : h;
            holesInset.Add(hi.Count >= 3 && SignedArea(hi) < -1e-4f ? hi : h);
        }
        var capBevelTris = studioBevel ? capTris : TriangulateWithHoles(outerInset, holesInset);

        Vector2 ToUv(Vector2 mm, bool flipU = false)
        {
            float xPt = mm.X / PtToMm + ox;
            float yPt = mm.Y / PtToMm + oy;
            float u = xPt / contour.ArtboardW;
            float v = 1f - yPt / contour.ArtboardH;
            return new Vector2(flipU ? 1f - u : u, v);
        }

        var frontCap = new List<float>(capTris.Count * FloatsPerVertex);
        var backCap = new List<float>(capTris.Count * FloatsPerVertex);
        for (int i = 0; i + 2 < capTris.Count; i += 3)
        {
            var a = capTris[i]; var b = capTris[i + 1]; var c = capTris[i + 2];
            var ua = ToUv(a, false); var ub = ToUv(b, false); var uc = ToUv(c, false);
            AddV(frontCap, new(a.X, a.Y, halfZ), Vector3.UnitZ, ua, ua, 3f);
            AddV(frontCap, new(b.X, b.Y, halfZ), Vector3.UnitZ, ub, ub, 3f);
            AddV(frontCap, new(c.X, c.Y, halfZ), Vector3.UnitZ, uc, uc, 3f);

            var bua = ToUv(a, true); var bub = ToUv(b, true); var buc = ToUv(c, true);
            AddV(backCap, new(a.X, a.Y, -halfZ), -Vector3.UnitZ, bua, bua, 3f);
            AddV(backCap, new(c.X, c.Y, -halfZ), -Vector3.UnitZ, buc, buc, 3f);
            AddV(backCap, new(b.X, b.Y, -halfZ), -Vector3.UnitZ, bub, bub, 3f);
        }

        var frontBevCap = new List<float>(capBevelTris.Count * FloatsPerVertex);
        for (int i = 0; i + 2 < capBevelTris.Count; i += 3)
        {
            var a = capBevelTris[i]; var b = capBevelTris[i + 1]; var c = capBevelTris[i + 2];
            var ua = ToUv(a, false); var ub = ToUv(b, false); var uc = ToUv(c, false);
            AddV(frontBevCap, new(a.X, a.Y, halfZ), Vector3.UnitZ, ua, ua, 3f);
            AddV(frontBevCap, new(b.X, b.Y, halfZ), Vector3.UnitZ, ub, ub, 3f);
            AddV(frontBevCap, new(c.X, c.Y, halfZ), Vector3.UnitZ, uc, uc, 3f);
        }

        var edges = new List<float>();
        if (studioBevel)
        {
            bev = StudioBevelDepth;
            EmitStudioWalls(edges, outer, halfZ, false, ToUv);
            foreach (var hole in holes) EmitStudioWalls(edges, hole, halfZ, true, ToUv);
        }
        else
        {
            EmitRingWalls(edges, outer, outerInset, halfZ, bev, isHole: false, ToUv);
            for (int i = 0; i < holes.Count; i++)
                EmitRingWalls(edges, holes[i], holesInset[i], halfZ, holeBev, isHole: true, ToUv);
        }

        return new AcrylicSlabMesh(
            wMm, hMm, tMm, bev,
            frontCap.ToArray(),
            backCap.ToArray(),
            frontBevCap.ToArray(),
            edges.ToArray(),
            frontCap.Count / FloatsPerVertex,
            frontBevCap.Count / FloatsPerVertex,
            edges.Count / FloatsPerVertex);
    }

    public const float StudioBevelDepth = 0.16f;

    // Three.js ExtrudeGeometry uses three quarter-ellipse segments on each face.
    // The winding of a hole is opposite the perimeter, so the same outward offset narrows it.
    private static void EmitStudioWalls(List<float> dst, List<Vector2> ring, float halfZ, bool hole,
        Func<Vector2, bool, Vector2> toUv)
    {
        const float radius = 0.12f;
        var wide = OffsetLoopInward(ring, -radius);
        if (hole && SignedArea(wide) >= 0) wide = ring;
        Vector3 Point(int i, float t, float side) => new(Vector2.Lerp(ring[i], wide[i], MathF.Sin(t)),
            side * (halfZ + StudioBevelDepth * MathF.Cos(t)));
        for (int i = 0; i < ring.Count; i++)
        {
            int j = (i + 1) % ring.Count;
            var uv0 = toUv(ring[i], false);
            var uv1 = toUv(ring[j], false);
            void Strip(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float type)
            {
                var normal = Vector3.Cross(b - a, d - a);
                if (normal.LengthSquared() < 1e-14f) return;
                normal = Vector3.Normalize(normal);
                AddQuadSmooth(dst, a, b, c, d, normal, normal, new(0, 0), new(1, 0), new(1, 1), new(0, 1),
                    uv0, uv1, hole ? 2f : type);
            }
            for (int k = 0; k < 3; k++)
            {
                float t0 = k * MathF.PI / 6, t1 = (k + 1) * MathF.PI / 6;
                Strip(Point(i, t0, -1), Point(j, t0, -1), Point(j, t1, -1), Point(i, t1, -1), 1);
                Strip(Point(i, t1, 1), Point(j, t1, 1), Point(j, t0, 1), Point(i, t0, 1), 1);
            }
            Strip(new(wide[i], -halfZ), new(wide[j], -halfZ), new(wide[j], halfZ), new(wide[i], halfZ), 0);
        }
    }

    private static List<Vector2> OffsetLoopInward(List<Vector2> ring, float dist)
    {
        int n = ring.Count;
        if (n < 3 || MathF.Abs(dist) <= 1e-4f) return ring;
        var outPts = new List<Vector2>(n);
        for (int i = 0; i < n; i++)
        {
            var n0 = SegOutNormal(ring[(i - 1 + n) % n], ring[i]);
            var n1 = SegOutNormal(ring[i], ring[(i + 1) % n]);
            var sum = n0 + n1;
            float len = sum.Length();
            var miter = len > 1e-4f ? (sum / len) * MathF.Min(1.35f, 1f / MathF.Max(0.45f, Vector2.Dot(sum / len, n1))) : n1;
            outPts.Add(ring[i] - miter * dist);
        }
        return outPts;
    }

    private static Vector2 SegOutNormal(Vector2 a, Vector2 b)
    {
        var d = b - a;
        float len = d.Length();
        return len > 1e-6f ? new Vector2(d.Y / len, -d.X / len) : new Vector2(1, 0);
    }

    private static void EmitRingWalls(List<float> dst, List<Vector2> ring, List<Vector2> innerTopRing, float halfZ, float bev, bool isHole, Func<Vector2, bool, Vector2> toUv)
    {
        int n = ring.Count;
        if (n < 3) return;
        // ONLY FRONT (+halfZ) has micro-bevel; BACK (-halfZ) is razor-sharp 90° flat edge!
        float wallTopZ = bev > 0.02f ? Math.Max(-halfZ + 0.05f, halfZ - bev) : halfZ;
        const float smoothCos = 0.788f; // ~38°: smooth rounded arcs, crisp hard chamfers/corners!

        var segN = new Vector2[n];
        for (int i = 0; i < n; i++)
            segN[i] = SegOutNormal(ring[i], ring[(i + 1) % n]);

        Vector2 VertexNormal(int idx, int segIdx)
        {
            int other = idx == segIdx ? (segIdx - 1 + n) % n : (segIdx + 1) % n;
            var a = segN[segIdx];
            var b = segN[other];
            if (Vector2.Dot(a, b) >= smoothCos)
            {
                var avg = a + b;
                float l = avg.Length();
                if (l > 1e-4f) return avg / l;
            }
            return a;
        }

        float wallSurf = isHole ? 2f : 0f;
        float bevSurf = isHole ? 2f : 1f;
        bool useSharedTop = innerTopRing.Count == n;

        for (int i = 0; i < n; i++)
        {
            int nextIdx = (i + 1) % n;
            var p0 = ring[i];
            var p1 = ring[nextIdx];
            var vn0 = VertexNormal(i, i);
            var vn1 = VertexNormal(nextIdx, i);
            var n30 = new Vector3(vn0.X, vn0.Y, 0f);
            var n31 = new Vector3(vn1.X, vn1.Y, 0f);
            float u0 = i / (float)n;
            float u1 = (i + 1) / (float)n;
            var art0 = toUv(p0, false);
            var art1 = toUv(p1, false);

            var bOut0 = new Vector3(p0.X, p0.Y, -halfZ);
            var bOut1 = new Vector3(p1.X, p1.Y, -halfZ);
            var fOut0 = new Vector3(p0.X, p0.Y, wallTopZ);
            var fOut1 = new Vector3(p1.X, p1.Y, wallTopZ);

            // Straight vertical side wall (90° flat bottom at -halfZ, stops at +halfZ - bev)
            // v = 0 at back (-halfZ), v = 1 at front wall top (+halfZ - bev)
            AddQuadSmooth(dst, bOut0, bOut1, fOut1, fOut0, n30, n31, new(u0, 0f), new(u1, 0f), new(u1, 1f), new(u0, 1f), art0, art1, wallSurf);

            // Front-only 45° micro-bevel chamfer strip sharing EXACT innerTopRing coordinates with capBevelTris!
            if (bev > 0.02f && useSharedTop)
            {
                var q0 = innerTopRing[i];
                var q1 = innerTopRing[nextIdx];
                var fIn0 = new Vector3(q0.X, q0.Y, halfZ);
                var fIn1 = new Vector3(q1.X, q1.Y, halfZ);
                var nb0 = Vector3.Normalize(new Vector3(vn0.X * 0.71f, vn0.Y * 0.71f, 0.70f));
                var nb1 = Vector3.Normalize(new Vector3(vn1.X * 0.71f, vn1.Y * 0.71f, 0.70f));
                AddQuadSmooth(dst, fOut0, fOut1, fIn1, fIn0, nb0, nb1, new(u0, 0f), new(u1, 0f), new(u1, 1f), new(u0, 1f), art0, art1, bevSurf);
            }
        }
    }

    private static void AddQuadSmooth(List<float> dst, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Vector3 n0, Vector3 n1, Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD,
        Vector2 art0, Vector2 art1, float surfType)
    {
        AddV(dst, a, n0, uvA, art0, surfType);
        AddV(dst, b, n1, uvB, art1, surfType);
        AddV(dst, c, n1, uvC, art1, surfType);
        AddV(dst, a, n0, uvA, art0, surfType);
        AddV(dst, c, n1, uvC, art1, surfType);
        AddV(dst, d, n0, uvD, art0, surfType);
    }

    private static void AddV(List<float> dst, Vector3 p, Vector3 n, Vector2 uv, Vector2 artUv, float surfType)
    {
        dst.Add(p.X); dst.Add(p.Y); dst.Add(p.Z);
        dst.Add(n.X); dst.Add(n.Y); dst.Add(n.Z);
        dst.Add(uv.X); dst.Add(uv.Y);
        dst.Add(artUv.X); dst.Add(artUv.Y);
        dst.Add(surfType);
    }

    private static List<Vector2> CleanLoop(List<Vector2> raw)
    {
        var outPts = new List<Vector2>(raw.Count);
        foreach (var p in raw)
        {
            if (outPts.Count == 0 || Vector2.DistanceSquared(outPts[^1], p) > 1e-6f)
                outPts.Add(p);
        }
        while (outPts.Count > 2 && Vector2.DistanceSquared(outPts[^1], outPts[0]) <= 1e-6f)
            outPts.RemoveAt(outPts.Count - 1);
        return outPts;
    }

    private static float SignedArea(IReadOnlyList<Vector2> pts)
    {
        double area = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            area += (double)pts[j].X * pts[i].Y - (double)pts[i].X * pts[j].Y;
        return (float)(area * 0.5);
    }

    private static List<Vector2> TriangulateWithHoles(List<Vector2> outer, List<List<Vector2>> holes)
    {
        var poly = new List<Vector2>(outer);
        if (holes.Count > 0)
        {
            var holeInfos = holes
                .Select(h =>
                {
                    int maxIdx = 0;
                    for (int i = 1; i < h.Count; i++)
                        if (h[i].X > h[maxIdx].X || (MathF.Abs(h[i].X - h[maxIdx].X) < 1e-6f && h[i].Y < h[maxIdx].Y))
                            maxIdx = i;
                    return (Hole: h, MaxIdx: maxIdx, MaxX: h[maxIdx].X);
                })
                .OrderByDescending(x => x.MaxX)
                .ToList();

            foreach (var hi in holeInfos)
            {
                int bridgeIdx = FindBridgeIndex(poly, hi.Hole[hi.MaxIdx]);
                if (bridgeIdx >= 0)
                    poly = SpliceHole(poly, bridgeIdx, hi.Hole, hi.MaxIdx);
            }
        }
        return EarClip(poly);
    }

    private static int FindBridgeIndex(List<Vector2> outer, Vector2 hPt)
    {
        float bestX = float.PositiveInfinity;
        int bestEdge = -1;
        Vector2 intersect = default;

        for (int i = 0; i < outer.Count; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % outer.Count];
            if ((a.Y > hPt.Y) == (b.Y > hPt.Y)) continue;
            float t = (hPt.Y - a.Y) / (b.Y - a.Y);
            float ix = a.X + t * (b.X - a.X);
            if (ix >= hPt.X && ix < bestX)
            {
                bestX = ix;
                bestEdge = i;
                intersect = new Vector2(ix, hPt.Y);
            }
        }

        if (bestEdge < 0)
        {
            int closest = 0;
            float minDist = float.PositiveInfinity;
            for (int i = 0; i < outer.Count; i++)
            {
                float d = Vector2.DistanceSquared(outer[i], hPt);
                if (d < minDist) { minDist = d; closest = i; }
            }
            return closest;
        }

        var ea = outer[bestEdge];
        var eb = outer[(bestEdge + 1) % outer.Count];
        int pIdx = ea.X >= eb.X ? bestEdge : (bestEdge + 1) % outer.Count;
        var p = outer[pIdx];

        float minTan = float.PositiveInfinity;
        int candidate = pIdx;
        for (int i = 0; i < outer.Count; i++)
        {
            var v = outer[i];
            if (v.X < hPt.X) continue;
            if (Vector2.DistanceSquared(v, p) < 1e-8f) continue;
            if (PointInTriInclusive(v, hPt, intersect, p))
            {
                float dx = MathF.Abs(v.X - hPt.X);
                float dy = MathF.Abs(v.Y - hPt.Y);
                float tan = dx > 1e-6f ? dy / dx : float.PositiveInfinity;
                if (tan < minTan) { minTan = tan; candidate = i; }
            }
        }
        return candidate;
    }

    private static List<Vector2> SpliceHole(List<Vector2> outer, int outerIdx, List<Vector2> hole, int holeIdx)
    {
        var merged = new List<Vector2>(outer.Count + hole.Count + 2);
        for (int i = 0; i <= outerIdx; i++) merged.Add(outer[i]);
        for (int i = 0; i < hole.Count; i++) merged.Add(hole[(holeIdx + i) % hole.Count]);
        merged.Add(hole[holeIdx]);
        merged.Add(outer[outerIdx]);
        for (int i = outerIdx + 1; i < outer.Count; i++) merged.Add(outer[i]);
        return merged;
    }

    private static List<Vector2> EarClip(List<Vector2> poly)
    {
        var result = new List<Vector2>(Math.Max(0, poly.Count - 2) * 3);
        var indices = Enumerable.Range(0, poly.Count).ToList();
        long guard = (long)indices.Count * indices.Count + 16L;

        bool passStrict = true;
        while (indices.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            int n = indices.Count;
            for (int i = 0; i < n; i++)
            {
                int iPrev = indices[(i - 1 + n) % n];
                int iCurr = indices[i];
                int iNext = indices[(i + 1) % n];
                var a = poly[iPrev]; var b = poly[iCurr]; var c = poly[iNext];
                float cross = Cross(a, b, c);
                if (cross <= (passStrict ? 1e-6f : -1e-7f)) continue;

                bool containsAny = false;
                if (passStrict)
                {
                    for (int j = 0; j < n; j++)
                    {
                        int k = indices[j];
                        if (k == iPrev || k == iCurr || k == iNext) continue;
                        var pt = poly[k];
                        if (Vector2.DistanceSquared(pt, a) < 1e-8f || Vector2.DistanceSquared(pt, b) < 1e-8f || Vector2.DistanceSquared(pt, c) < 1e-8f)
                            continue;
                        if (PointInTriInclusive(pt, a, b, c))
                        {
                            containsAny = true;
                            break;
                        }
                    }
                }
                if (containsAny) continue;

                result.Add(a); result.Add(b); result.Add(c);
                indices.RemoveAt(i);
                clipped = true;
                passStrict = true;
                break;
            }
            if (!clipped)
            {
                if (passStrict) passStrict = false;
                else break;
            }
        }
        if (indices.Count == 3)
        {
            var a = poly[indices[0]];
            var b = poly[indices[1]];
            var c = poly[indices[2]];
            float area2 = Cross(a, b, c);
            if (MathF.Abs(area2) > 1e-7f)
            {
                if (area2 < 0f) (b, c) = (c, b);
                result.Add(a);
                result.Add(b);
                result.Add(c);
            }
        }
        return result;
    }

    private static float Cross(Vector2 a, Vector2 b, Vector2 c)
        => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private static bool PointInTriInclusive(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Cross(a, b, p);
        float d2 = Cross(b, c, p);
        float d3 = Cross(c, a, p);
        return d1 >= -1e-6f && d2 >= -1e-6f && d3 >= -1e-6f;
    }
}
