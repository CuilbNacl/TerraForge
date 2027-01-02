using System.Numerics;

namespace Merch.Core;

/// <summary>
/// Exact factory die-line contours extracted verbatim from Adobe Illustrator (.ai) cubic Bezier paths:
/// - 内存条 刀线.ai (ram)
/// - 通行证 刀线.ai (pass1/pass2/endfield/elite/as25/skinpass — preserving the exact 45° chamfered bottom-right corner!)
/// - 亚克力名片 刀线.ai (card)
/// - 工牌 刀线.ai (badge)
/// - 名扎 刀线.ai / 名扎 刀线（无开孔）.ai (nameplate)
/// - 软盘挂件 刀线.ai (floppy)
/// - 时装吊牌 刀线.ai (hangtag — asymmetric 1mm/5mm corners!)
/// Adaptive chord flattening ensures <= 0.02 mm curve deviation everywhere.
/// </summary>
public static class TemplateContours
{
    public const float CurveChordTolPt = 0.0567f; // ~0.02 mm

    public sealed record CutContour(float ArtboardW, float ArtboardH, (float X, float Y)[] Outer, (float X, float Y)[][] Holes, float DefaultThicknessMm = 4f);

    public static CutContour Ram { get; } = BuildRam();
    public static CutContour Card { get; } = BuildCard();
    public static CutContour Pass { get; } = BuildPass();
    public static CutContour Badge { get; } = BuildBadge();
    public static CutContour NameplateWithHole { get; } = BuildNameplate(true);
    public static CutContour NameplateNoHole { get; } = BuildNameplate(false);
    public static CutContour Floppy { get; } = BuildFloppy();
    public static CutContour Hangtag { get; } = BuildHangtag();

    // Studio v1 falls back to pass1 for an unknown preset. Other cutline modes never enter here.
    internal static string ResolveStudioPreset(string id) => id switch
    {
        "ram" or "card" or "pass1" or "pass2" or "endfield" or "elite" or "as25" or "skinpass"
            or "badge" or "nameplate" or "floppy" or "hangtag" => id,
        _ => "pass1"
    };

    public static CutContour ForTemplate(TemplateDefinition template, bool nameplateHasHole, float thicknessMm)
    {
        float w = (float)template.ArtboardW, h = (float)template.ArtboardH;
        var preset = ForTemplate(template.Id, w, h, template.UsesStudioPreset || nameplateHasHole,
            thicknessMm, template.ContourId);
        if (!template.UsesStudioPreset) return preset;

        // Studio rescales the entire die (including every hole) in point space, independently per axis.
        float sx = w / preset.ArtboardW, sy = h / preset.ArtboardH;
        (float X, float Y)[] Scale((float X, float Y)[] loop) => loop.Select(p => (p.X * sx, p.Y * sy)).ToArray();
        return new(w, h, Scale(preset.Outer), preset.Holes.Select(Scale).ToArray(), thicknessMm);
    }

    public static CutContour ForTemplate(string templateId, float artboardW, float artboardH, bool nameplateHasHole = true, float defaultThicknessMm = 4f, string? contourId = null)
        => (string.IsNullOrWhiteSpace(contourId) ? templateId : contourId).ToLowerInvariant() switch
        {
            "ram" => Ram,
            "card" => Card,
            "pass" or "pass1" or "pass2" or "endfield" or "elite" or "as25" or "skinpass" => Pass,
            "badge" => Badge,
            "nameplate" => nameplateHasHole ? NameplateWithHole : NameplateNoHole,
            "floppy" => Floppy,
            "hangtag" => Hangtag,
            _ => new CutContour(
                Math.Max(1f, artboardW),
                Math.Max(1f, artboardH),
                RoundedRect(0f, 0f, Math.Max(1f, artboardW), Math.Max(1f, artboardH), Math.Min(6f, Math.Min(artboardW, artboardH) * 0.05f), 10),
                [],
                Math.Max(0.8f, defaultThicknessMm))
        };

    // Exact paths from E:\明日方舟\刀线\内存条 刀线.ai (translate 95.6693, 326.8347)
    private static CutContour BuildRam()
    {
        var o = new PathBuilder(95.6693f, 326.8347f)
            .M(30.472f, -63.213f)
            .L(30.472f, 14.74f)
            .C(30.472f, 17.088f, 28.569f, 18.992f, 26.22f, 18.992f)
            .L(-76.677f, 18.992f)
            .C(-79.025f, 18.992f, -80.929f, 17.088f, -80.929f, 14.74f)
            .L(-80.929f, -173.764f)
            .L(-90f, -179.433f)
            .L(-90f, -319.748f)
            .C(-90f, -320.531f, -89.365f, -321.165f, -88.583f, -321.165f)
            .L(41.811f, -321.165f)
            .C(42.594f, -321.165f, 43.228f, -320.531f, 43.228f, -319.748f)
            .L(43.228f, -71.717f)
            .L(30.472f, -63.213f)
            .Build();

        var hole = new PathBuilder(95.6693f, 326.8347f)
            .M(0f, 0f)
            .L(-50.457f, 0f)
            .C(-52.962f, 0f, -54.992f, 2.031f, -54.992f, 4.535f)
            .C(-54.992f, 7.04f, -52.962f, 9.071f, -50.457f, 9.071f)
            .L(-30.518f, 9.071f)
            .C(-29.904f, 9.071f, -29.393f, 9.478f, -29.171f, 10.05f)
            .C(-28.556f, 11.632f, -27.029f, 12.756f, -25.228f, 12.756f)
            .C(-23.427f, 12.756f, -21.901f, 11.632f, -21.286f, 10.05f)
            .C(-21.063f, 9.478f, -20.553f, 9.071f, -19.939f, 9.071f)
            .L(0f, 9.071f)
            .C(2.505f, 9.071f, 4.535f, 7.04f, 4.535f, 4.535f)
            .C(4.535f, 2.031f, 2.505f, 0f, 0f, 0f)
            .Build();

        return new(144.567f, 351.496f, o, [hole], 4f);
    }

    // Exact paths from E:\明日方舟\刀线\通行证 刀线.ai (preserves the exact 45° chamfered bottom-right triangle corner!)
    private static CutContour BuildPass()
    {
        var o = new PathBuilder(147.4016f, 119.0551f)
            .M(0f, 0f)
            .L(-4.252f, 5.669f)
            .L(-4.252f, 143.15f)
            .L(0f, 148.819f)
            .L(0f, 168.803f)
            .C(0f, 169.508f, -0.571f, 170.079f, -1.276f, 170.079f)
            .L(-140.457f, 170.079f)
            .C(-141.161f, 170.079f, -141.732f, 169.508f, -141.732f, 168.803f)
            .L(-141.732f, -112.11f)
            .C(-141.732f, -112.815f, -141.161f, -113.386f, -140.457f, -113.386f)
            .L(-2.835f, -113.386f)
            // Exact 45° chamfered bottom-right triangle corner (Image 2!)
            .L(0f, -110.551f)
            .Build();

        var cLeft = Circle(17.0078f, 277.7953f, 4.819f, 28);
        var cRight = Circle(136.0629f, 277.7953f, 4.819f, 28);
        var slot = new PathBuilder(104.315f, 272.9764f)
            .M(0f, 0f)
            .L(-55.559f, 0f)
            .C(-58.22f, 0f, -60.378f, 2.158f, -60.378f, 4.819f)
            .C(-60.378f, 7.48f, -58.22f, 9.638f, -55.559f, 9.638f)
            .L(0f, 9.638f)
            .C(2.661f, 9.638f, 4.819f, 7.48f, 4.819f, 4.819f)
            .C(4.819f, 2.158f, 2.661f, 0f, 0f, 0f)
            .Build();

        return new(153.071f, 294.803f, o, [cLeft, cRight, slot], 4f);
    }

    // Exact path from E:\明日方舟\刀线\亚克力名片 刀线.ai
    private static CutContour BuildCard()
    {
        var o = new PathBuilder(226.9701f, 130.2981f)
            .M(-2.466f, 17.104f)
            .L(-194.372f, 17.104f)
            .L(-221.301f, -9.826f)
            .L(-221.301f, -116.692f)
            .L(-213.364f, -124.629f)
            .L(-125.858f, -124.629f)
            .L(-117.921f, -116.692f)
            .L(-40.252f, -116.692f)
            .L(-32.315f, -124.629f)
            .L(-2.466f, -124.629f)
            .L(5.471f, -116.692f)
            .L(5.471f, 9.167f)
            .Build();
        return new(238.11f, 153.071f, o, [], 2f);
    }

    // Exact paths from E:\明日方舟\刀线\工牌 刀线.ai
    private static CutContour BuildBadge()
    {
        var o = new PathBuilder(155.9055f, 248.0315f)
            .M(0f, 0f)
            .L(-36.24f, 0f)
            .L(-41.102f, 4.252f)
            .L(-106.299f, 4.252f)
            .L(-111.161f, 0f)
            .L(-147.402f, 0f)
            .C(-148.967f, 0f, -150.236f, -1.269f, -150.236f, -2.835f)
            .L(-150.236f, -239.528f)
            .C(-150.236f, -241.093f, -148.967f, -242.362f, -147.402f, -242.362f)
            .L(0f, -242.362f)
            .C(1.566f, -242.362f, 2.835f, -241.093f, 2.835f, -239.528f)
            .L(2.835f, -2.835f)
            .C(2.835f, -1.269f, 1.566f, 0f, 0f, 0f)
            .Build();

        var slot = new PathBuilder(109.9843f, 238.3937f)
            .M(0f, 0f)
            .L(-55.559f, 0f)
            .C(-58.22f, 0f, -60.378f, 2.158f, -60.378f, 4.819f)
            .C(-60.378f, 7.48f, -58.22f, 9.638f, -55.559f, 9.638f)
            .L(0f, 9.638f)
            .C(2.661f, 9.638f, 4.819f, 7.48f, 4.819f, 4.819f)
            .C(4.819f, 2.158f, 2.661f, 0f, 0f, 0f)
            .Build();

        return new(164.409f, 257.953f, o, [slot], 2f);
    }

    // Exact paths from E:\明日方舟\刀线\名扎 刀线.ai
    private static CutContour BuildNameplate(bool hasHole)
    {
        var o = new PathBuilder(239.3008f, 5.6693f)
            .M(0f, 0f)
            .L(-224.617f, 0f)
            .C(-229.596f, 0f, -233.631f, 4.036f, -233.631f, 9.014f)
            .L(-233.631f, 144.057f)
            .C(-233.631f, 149.035f, -229.596f, 153.071f, -224.617f, 153.071f)
            .L(0f, 153.071f)
            .C(4.978f, 153.071f, 9.014f, 149.035f, 9.014f, 144.057f)
            .L(9.014f, 9.014f)
            .C(9.014f, 4.036f, 4.978f, 0f, 0f, 0f)
            .Build();

        var holes = hasHole
            ? new[]
            {
                new PathBuilder(154.7717f, 143.8325f)
                    .M(0f, 0f)
                    .L(-55.559f, 0f)
                    .C(-58.22f, 0f, -60.378f, 2.157f, -60.378f, 4.819f)
                    .C(-60.378f, 7.48f, -58.22f, 9.638f, -55.559f, 9.638f)
                    .L(0f, 9.638f)
                    .C(2.661f, 9.638f, 4.819f, 7.48f, 4.819f, 4.819f)
                    .C(4.819f, 2.157f, 2.661f, 0f, 0f, 0f)
                    .Build()
            }
            : Array.Empty<(float, float)[]>();

        return new(253.984f, 164.409f, o, holes, 2f);
    }

    // Exact paths from E:\明日方舟\刀线\软盘挂件 刀线.ai
    private static CutContour BuildFloppy()
    {
        const float tx = 252.2834f, ty = 30.4725f;
        var o = new PathBuilder(tx, ty)
            .M(-5.669f, 241.653f)
            .L(-17.008f, 241.653f)
            .L(-17.008f, 240.236f)
            .L(-36.85f, 240.236f)
            .L(-41.102f, 235.984f)
            .L(-53.858f, 235.984f)
            .L(-53.858f, 241.653f)
            .L(-188.504f, 241.653f)
            .L(-188.504f, 240.236f)
            .L(-208.346f, 240.236f)
            .L(-212.598f, 235.984f)
            .L(-221.102f, 235.984f)
            .L(-221.102f, 241.653f)
            .L(-242.362f, 241.653f)
            .C(-244.71f, 241.653f, -246.614f, 239.75f, -246.614f, 237.402f)
            .L(-246.614f, -20.551f)
            .C(-246.614f, -22.899f, -244.71f, -24.803f, -242.362f, -24.803f)
            .L(4.252f, -24.803f)
            .C(6.6f, -24.803f, 8.504f, -22.899f, 8.504f, -20.551f)
            .L(8.504f, 227.48f)
            .Build();

        var hRight = new PathBuilder(tx, ty)
            .M(0f, 0f)
            .C(0f, -2.74f, -2.221f, -4.961f, -4.961f, -4.961f)
            .L(-7.795f, -4.961f)
            .C(-10.535f, -4.961f, -12.756f, -2.74f, -12.756f, 0f)
            .C(-12.756f, 2.74f, -10.535f, 4.961f, -7.795f, 4.961f)
            .L(-4.961f, 4.961f)
            .C(-2.221f, 4.961f, 0f, 2.74f, 0f, 0f)
            .Build();

        var hCircle = Circle(tx - 11.339f, ty + 224.646f, 5.9525f, 28);

        var hLeft = new PathBuilder(tx, ty)
            .M(-225.354f, 0f)
            .C(-225.354f, -2.74f, -227.575f, -4.961f, -230.315f, -4.961f)
            .L(-233.15f, -4.961f)
            .C(-235.889f, -4.961f, -238.11f, -2.74f, -238.11f, 0f)
            .C(-238.11f, 2.74f, -235.889f, 4.961f, -233.15f, 4.961f)
            .L(-230.315f, 4.961f)
            .C(-227.575f, 4.961f, -225.354f, 2.74f, -225.354f, 0f)
            .Build();

        return new(266.457f, 277.795f, o, [hCircle, hRight, hLeft], 2f);
    }

    // Exact paths from E:\明日方舟\刀线\时装吊牌 刀线.ai (asymmetric r=14.173pt / r=2.835pt corners!)
    private static CutContour BuildHangtag()
    {
        var o = new PathBuilder(21.9074f, 269.4885f)
            .M(221.872f, 19.645f)
            .L(-2.065f, 19.645f)
            .C(-9.893f, 19.645f, -16.238f, 13.3f, -16.238f, 5.472f)
            .L(-16.238f, -260.984f)
            .C(-16.238f, -262.55f, -14.969f, -263.819f, -13.403f, -263.819f)
            .L(210.534f, -263.819f)
            .C(218.361f, -263.819f, 224.707f, -257.474f, 224.707f, -249.646f)
            .L(224.707f, 16.811f)
            .C(224.707f, 18.376f, 223.438f, 19.645f, 221.872f, 19.645f)
            .Build();

        var hole = Circle(21.9074f, 269.4885f + 4.677f, 4.677f, 28);
        return new(252.283f, 294.803f, o, [hole], 2f);
    }

    public static (float X, float Y)[] Circle(float cx, float cy, float r, int segs = 24)
    {
        var pts = new (float, float)[segs];
        for (int i = 0; i < segs; i++)
        {
            float a = i * MathF.PI * 2f / segs;
            pts[i] = (cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r);
        }
        return pts;
    }

    public static (float X, float Y)[] Capsule(float xL, float xR, float cy, float r, int segs = 12)
    {
        var pts = new List<(float, float)>(segs * 2 + 2);
        for (int i = 0; i <= segs; i++)
        {
            float a = -MathF.PI / 2f + i * MathF.PI / segs;
            pts.Add((xR + MathF.Cos(a) * r, cy + MathF.Sin(a) * r));
        }
        for (int i = 0; i <= segs; i++)
        {
            float a = MathF.PI / 2f + i * MathF.PI / segs;
            pts.Add((xL + MathF.Cos(a) * r, cy + MathF.Sin(a) * r));
        }
        return pts.ToArray();
    }

    public static (float X, float Y)[] RoundedRect(float x0, float y0, float x1, float y1, float r, int segs = 10)
    {
        var pts = new List<(float, float)>(segs * 4 + 4);
        (float Cx, float Cy, float A0, float A1)[] corners =
        [
            (x1 - r, y0 + r, -MathF.PI / 2f, 0f),
            (x1 - r, y1 - r, 0f, MathF.PI / 2f),
            (x0 + r, y1 - r, MathF.PI / 2f, MathF.PI),
            (x0 + r, y0 + r, MathF.PI, MathF.PI * 1.5f)
        ];
        foreach (var c in corners)
            for (int i = 0; i <= segs; i++)
            {
                float a = c.A0 + (c.A1 - c.A0) * i / segs;
                pts.Add((c.Cx + MathF.Cos(a) * r, c.Cy + MathF.Sin(a) * r));
            }
        return pts.ToArray();
    }

    private sealed class PathBuilder(float tx, float ty)
    {
        private readonly List<(float X, float Y)> _pts = [];
        private Vector2 _cur;

        public PathBuilder M(float x, float y)
        {
            _cur = new Vector2(x + tx, y + ty);
            _pts.Add((_cur.X, _cur.Y));
            return this;
        }

        public PathBuilder L(float x, float y)
        {
            var next = new Vector2(x + tx, y + ty);
            if (_pts.Count == 0 || Vector2.DistanceSquared(_cur, next) > 1e-6f)
                _pts.Add((next.X, next.Y));
            _cur = next;
            return this;
        }

        public PathBuilder C(float x1, float y1, float x2, float y2, float x3, float y3)
        {
            var p0 = _cur;
            var p1 = new Vector2(x1 + tx, y1 + ty);
            var p2 = new Vector2(x2 + tx, y2 + ty);
            var p3 = new Vector2(x3 + tx, y3 + ty);
            FlattenCubic(p0, p1, p2, p3, CurveChordTolPt, 0);
            _cur = p3;
            return this;
        }

        private void FlattenCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float tol, int depth)
        {
            if (depth >= 8 || IsFlat(p0, p1, p2, p3, tol))
            {
                if (Vector2.DistanceSquared(_pts[^1].X == 0 && _pts[^1].Y == 0 ? default : new(_pts[^1].X, _pts[^1].Y), p3) > 1e-6f)
                    _pts.Add((p3.X, p3.Y));
                return;
            }
            var p01 = (p0 + p1) * 0.5f;
            var p12 = (p1 + p2) * 0.5f;
            var p23 = (p2 + p3) * 0.5f;
            var p012 = (p01 + p12) * 0.5f;
            var p123 = (p12 + p23) * 0.5f;
            var p0123 = (p012 + p123) * 0.5f;
            FlattenCubic(p0, p01, p012, p0123, tol, depth + 1);
            FlattenCubic(p0123, p123, p23, p3, tol, depth + 1);
        }

        private static bool IsFlat(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float tol)
        {
            var d = p3 - p0;
            float lenSq = d.LengthSquared();
            if (lenSq < 1e-6f)
                return Vector2.DistanceSquared(p1, p0) <= tol * tol && Vector2.DistanceSquared(p2, p0) <= tol * tol;
            float d1 = MathF.Abs((p1.X - p0.X) * d.Y - (p1.Y - p0.Y) * d.X);
            float d2 = MathF.Abs((p2.X - p0.X) * d.Y - (p2.Y - p0.Y) * d.X);
            float lim = tol * MathF.Sqrt(lenSq);
            return d1 <= lim && d2 <= lim;
        }

        public (float X, float Y)[] Build()
        {
            while (_pts.Count > 2)
            {
                float dx = _pts[^1].X - _pts[0].X, dy = _pts[^1].Y - _pts[0].Y;
                if (dx * dx + dy * dy <= 1e-6f) _pts.RemoveAt(_pts.Count - 1);
                else break;
            }
            return _pts.ToArray();
        }
    }
}
