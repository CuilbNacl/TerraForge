using System.Numerics;
using Merch.Core;

namespace Merch.Viewport3D;

/// <summary>
/// Cross-platform pure C# multi-threaded CPU software PBR-style 3D acrylic slab renderer.
/// Serves as the deterministic fallback for headless CLI tests and systems without a GPU GL context.
/// </summary>
public sealed class AcrylicSoftwareRenderer : IAcrylicRenderer
{
    public RgbaBuffer Render(AcrylicSceneSnapshot scene, int width, int height, CancellationToken cancellationToken = default)
        => Render(scene, width, height, backIsMirrored: false, cancellationToken);

    public RgbaBuffer Render(AcrylicSceneSnapshot scene, int width, int height, bool backIsMirrored, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        width = Math.Clamp(width, 64, 2048);
        height = Math.Clamp(height, 64, 2048);

        var outColor = new Vector4[width * height]; // premultiplied RGBA

        float hw = Math.Max(1f, scene.WidthMm) * 0.5f;
        float hh = Math.Max(1f, scene.HeightMm) * 0.5f;
        float hz = Math.Max(0.5f, scene.ThicknessMm) * 0.5f;

        var view = Matrix4x4.CreateLookAt(scene.Camera.Eye, scene.Camera.Target, scene.Camera.Up);
        float fov = Math.Clamp(scene.Camera.VerticalFovDegrees, 15f, 80f) * MathF.PI / 180f;
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(fov, width / (float)height, 0.5f, 1000f);
        var vp = view * proj;

        var lightDir = Vector3.Normalize(new Vector3(0.45f, 0.65f, 0.9f));
        var eyeDir = Vector3.Normalize(scene.Camera.Eye - scene.Camera.Target);

        var frontLayer = scene.Layers.FirstOrDefault(l => l.Artwork.Role is LayerRole.Preview or LayerRole.TextOverlay or LayerRole.Character)?.Artwork.Buffer;
        var backLayer = scene.Layers.FirstOrDefault(l => l.Artwork.Role == LayerRole.Back)?.Artwork.Buffer;

        // Pre-filter oversized textures with box downsampling so minified previews stay sharp without moire.
        var frontTex = frontLayer is not null ? DownsampleIfLarge(frontLayer, 1024) : null;
        var backTex = backLayer is not null ? DownsampleIfLarge(backLayer, 1024) : null;

        if (scene.Mesh is { } mesh)
        {
            foreach (var (pos, rot) in scene.Cards.OrderByDescending(c => Vector3.DistanceSquared(c.Pos, scene.Camera.Eye)))
            {
                var model = Matrix4x4.CreateRotationY(rot) * Matrix4x4.CreateTranslation(pos);
                bool front = Vector3.Dot(scene.Camera.Eye - pos, Vector3.TransformNormal(Vector3.UnitZ, model)) >= 0;
                DrawMesh(mesh.EdgeVertices, model, true, null, false);
                DrawMesh(front ? mesh.CapFrontVertices : mesh.CapBackVertices, model, false,
                    front ? frontTex : backTex, !front && backIsMirrored);
            }
        }
        else
        {
            // Retain the rectangular slab for callers without a cutline.
            Vector3 p0 = new(-hw, -hh, hz), p1 = new(hw, -hh, hz), p2 = new(hw, hh, hz), p3 = new(-hw, hh, hz);
            Vector3 b0 = new(-hw, -hh, -hz), b1 = new(hw, -hh, -hz), b2 = new(hw, hh, -hz), b3 = new(-hw, hh, -hz);

            // Looking at the back face from -Z outward: b1 (+X) is LEFT, b0 (-X) is RIGHT.
            // Only cull back-facing opposite print layers behind an opaque acrylic sheet so reverse text never bleeds through.
            var faces = new (Vector3 A, Vector3 B, Vector3 C, Vector3 D, Vector3 N, bool IsSide, RgbaBuffer? Tex, bool FlipU)[]
            {
                (b1, b0, b3, b2, new(0, 0, -1), false, backTex, backIsMirrored),
                (p0, p1, p2, p3, new(0, 0, 1), false, frontTex, false),
                (p1, b1, b2, p2, new(1, 0, 0), true, null, false),
                (b0, p0, p3, b3, new(-1, 0, 0), true, null, false),
                (p3, p2, b2, b3, new(0, 1, 0), true, null, false),
                (b0, b1, p1, p0, new(0, -1, 0), true, null, false),
            };

            var ordered = faces
                .OrderByDescending(f => Vector3.DistanceSquared((f.A + f.B + f.C + f.D) * 0.25f, scene.Camera.Eye))
                .ToArray();

            foreach (var f in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Vector3.Dot(f.N, eyeDir) < -0.05f) continue;
                Vector2 uvA = f.FlipU ? new(1, 1) : new(0, 1);
                Vector2 uvB = f.FlipU ? new(0, 1) : new(1, 1);
                Vector2 uvC = f.FlipU ? new(0, 0) : new(1, 0);
                Vector2 uvD = f.FlipU ? new(1, 0) : new(0, 0);

                DrawTriangle(f.N, f.IsSide, f.Tex, f.A, f.B, f.C, uvA, uvB, uvC);
                DrawTriangle(f.N, f.IsSide, f.Tex, f.A, f.C, f.D, uvA, uvC, uvD);
            }
        }

        void DrawMesh(float[] vertices, Matrix4x4 model, bool side, RgbaBuffer? texture, bool flip)
        {
            const int stride = ContourMeshBuilder.FloatsPerVertex;
            Vector3 Position(int i) => Vector3.Transform(new Vector3(vertices[i], vertices[i + 1], vertices[i + 2]), model);
            Vector2 Uv(int i) => new(flip ? 1f - vertices[i + 6] : vertices[i + 6], vertices[i + 7]);
            for (int i = 0; i < vertices.Length; i += 3 * stride)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normal = Vector3.TransformNormal(new Vector3(vertices[i + 3], vertices[i + 4], vertices[i + 5]), model);
                var first = Position(i);
                if (Vector3.Dot(normal, scene.Camera.Eye - first) <= 0) continue;
                DrawTriangle(normal, side, texture, first, Position(i + stride), Position(i + 2 * stride),
                    Uv(i), Uv(i + stride), Uv(i + 2 * stride));
            }
        }

        void DrawTriangle(Vector3 normal, bool side, RgbaBuffer? texture, Vector3 v0, Vector3 v1, Vector3 v2,
            Vector2 t0, Vector2 t1, Vector2 t2)
        {
            Vector4 baseTint = side
                ? new Vector4(0.80f, 0.91f, 0.97f, 0.56f)
                : new Vector4(0.95f, 0.98f, 1.00f, 0.16f);

            float ndl = MathF.Max(0f, Vector3.Dot(normal, lightDir));
            var halfVec = Vector3.Normalize(lightDir + eyeDir);
            float spec = MathF.Pow(MathF.Max(0f, Vector3.Dot(normal, halfVec)), 42f) * 0.42f;
            float fresnel = MathF.Pow(1f - MathF.Max(0f, Vector3.Dot(normal, eyeDir)), 3f) * 0.34f;

            if (!Project(v0, vp, width, height, out var s0, out float w0) ||
                !Project(v1, vp, width, height, out var s1, out float w1) ||
                !Project(v2, vp, width, height, out var s2, out float w2))
                return;

            float area = Edge(s0, s1, s2);
            if (MathF.Abs(area) < 1e-4f) return;
            if (area < 0f)
            {
                (s1, s2) = (s2, s1);
                (w1, w2) = (w2, w1);
                (t1, t2) = (t2, t1);
                area = -area;
            }

            bool tl0 = IsTopLeft(s1, s2);
            bool tl1 = IsTopLeft(s2, s0);
            bool tl2 = IsTopLeft(s0, s1);

            int minX = Math.Clamp((int)MathF.Floor(MathF.Min(s0.X, MathF.Min(s1.X, s2.X))), 0, width - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(s0.X, MathF.Max(s1.X, s2.X))), 0, width - 1);
            int minY = Math.Clamp((int)MathF.Floor(MathF.Min(s0.Y, MathF.Min(s1.Y, s2.Y))), 0, height - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(s0.Y, MathF.Max(s1.Y, s2.Y))), 0, height - 1);
            float invArea = 1f / area;

            void Row(int y)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    var p = new Vector2(x + 0.5f, py);
                    float e0 = Edge(s1, s2, p);
                    float e1 = Edge(s2, s0, p);
                    float e2 = Edge(s0, s1, p);
                    if ((e0 < 0f || (e0 == 0f && !tl0)) ||
                        (e1 < 0f || (e1 == 0f && !tl1)) ||
                        (e2 < 0f || (e2 == 0f && !tl2)))
                        continue;

                    float bA = e0 * invArea;
                    float bB = e1 * invArea;
                    float bC = e2 * invArea;
                    float invW = bA * w0 + bB * w1 + bC * w2;
                    if (invW <= 1e-6f) continue;
                    float z = 1f / invW;
                    int idx = y * width + x;

                    Vector4 srcPremul = new(baseTint.X * baseTint.W, baseTint.Y * baseTint.W, baseTint.Z * baseTint.W, baseTint.W);
                    if (texture is { Width: > 0, Height: > 0 } tex)
                    {
                        Vector2 uv = (t0 * (bA * w0) + t1 * (bB * w1) + t2 * (bC * w2)) * z;
                        var sampledPremul = SamplePremul(tex, uv.X, uv.Y);
                        float invA = 1f - sampledPremul.W;
                        srcPremul = new Vector4(
                            sampledPremul.X + srcPremul.X * invA,
                            sampledPremul.Y + srcPremul.Y * invA,
                            sampledPremul.Z + srcPremul.Z * invA,
                            sampledPremul.W + srcPremul.W * invA);
                    }

                    float shade = side ? 0.68f + 0.42f * ndl : 0.92f + 0.12f * ndl;
                    float gloss = spec + fresnel;
                    float alpha = Math.Clamp(srcPremul.W + fresnel * 0.25f + spec * 0.16f, 0f, 1f);
                    var litPremul = new Vector4(
                        Math.Clamp(srcPremul.X * shade + gloss * alpha, 0f, alpha),
                        Math.Clamp(srcPremul.Y * shade + gloss * alpha, 0f, alpha),
                        Math.Clamp(srcPremul.Z * shade + gloss * alpha, 0f, alpha),
                        alpha);

                    var dst = outColor[idx];
                    float dstFactor = 1f - litPremul.W;
                    outColor[idx] = new Vector4(
                        litPremul.X + dst.X * dstFactor,
                        litPremul.Y + dst.Y * dstFactor,
                        litPremul.Z + dst.Z * dstFactor,
                        litPremul.W + dst.W * dstFactor);
                }
            }
            if ((maxX - minX) * (maxY - minY) < 32768)
            {
                for (int y = minY; y <= maxY; y++) Row(y);
            }
            else Parallel.For(minY, maxY + 1, new ParallelOptions { CancellationToken = cancellationToken }, Row);
        }

        var pixels = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int i = row + x;
                float a = outColor[i].W;
                if (a <= 1e-6f) continue;
                float inv = 1f / a;
                pixels[i * 4 + 0] = (byte)Math.Clamp(MathF.Round(outColor[i].X * inv * 255f), 0f, 255f);
                pixels[i * 4 + 1] = (byte)Math.Clamp(MathF.Round(outColor[i].Y * inv * 255f), 0f, 255f);
                pixels[i * 4 + 2] = (byte)Math.Clamp(MathF.Round(outColor[i].Z * inv * 255f), 0f, 255f);
                pixels[i * 4 + 3] = (byte)Math.Clamp(MathF.Round(a * 255f), 0f, 255f);
            }
        });
        return new RgbaBuffer(width, height, pixels);
    }

    private static RgbaBuffer DownsampleIfLarge(RgbaBuffer src, int maxEdge)
    {
        if (Math.Max(src.Width, src.Height) <= maxEdge) return src;
        float scale = maxEdge / (float)Math.Max(src.Width, src.Height);
        int dw = Math.Max(1, (int)MathF.Round(src.Width * scale));
        int dh = Math.Max(1, (int)MathF.Round(src.Height * scale));
        var dst = new byte[dw * dh * 4];
        float rx = src.Width / (float)dw;
        float ry = src.Height / (float)dh;

        Parallel.For(0, dh, y =>
        {
            int y0 = (int)(y * ry);
            int y1 = Math.Min(src.Height, Math.Max(y0 + 1, (int)MathF.Ceiling((y + 1) * ry)));
            for (int x = 0; x < dw; x++)
            {
                int x0 = (int)(x * rx);
                int x1 = Math.Min(src.Width, Math.Max(x0 + 1, (int)MathF.Ceiling((x + 1) * rx)));
                float pr = 0, pg = 0, pb = 0, pa = 0;
                int count = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int si = (sy * src.Width + sx) * 4;
                        float a = src.Pixels[si + 3] / 255f;
                        pr += (src.Pixels[si] / 255f) * a;
                        pg += (src.Pixels[si + 1] / 255f) * a;
                        pb += (src.Pixels[si + 2] / 255f) * a;
                        pa += a;
                        count++;
                    }
                int di = (y * dw + x) * 4;
                if (pa > 1e-6f)
                {
                    float inv = 255f / pa;
                    dst[di] = (byte)Math.Clamp(MathF.Round(pr * inv), 0, 255);
                    dst[di + 1] = (byte)Math.Clamp(MathF.Round(pg * inv), 0, 255);
                    dst[di + 2] = (byte)Math.Clamp(MathF.Round(pb * inv), 0, 255);
                    dst[di + 3] = (byte)Math.Clamp(MathF.Round(pa / count * 255f), 0, 255);
                }
            }
        });
        return new RgbaBuffer(dw, dh, dst);
    }

    private static bool IsTopLeft(Vector2 a, Vector2 b) =>
        (b.Y == a.Y && b.X < a.X) || (b.Y < a.Y);

    private static bool Project(Vector3 p, Matrix4x4 vp, int w, int h, out Vector2 screen, out float invW)
    {
        var c = Vector4.Transform(new Vector4(p, 1f), vp);
        if (c.W <= 0.1f) { screen = default; invW = 0; return false; }
        invW = 1f / c.W;
        float ndcX = c.X * invW;
        float ndcY = c.Y * invW;
        screen = new Vector2((ndcX * 0.5f + 0.5f) * w, (0.5f - ndcY * 0.5f) * h);
        return true;
    }

    private static float Edge(Vector2 a, Vector2 b, Vector2 c) =>
        (c.X - a.X) * (b.Y - a.Y) - (c.Y - a.Y) * (b.X - a.X);

    private static Vector4 SamplePremul(RgbaBuffer tex, float u, float v)
    {
        u = Math.Clamp(u, 0f, 1f);
        v = Math.Clamp(v, 0f, 1f);
        float fx = u * (tex.Width - 1);
        float fy = v * (tex.Height - 1);
        int x0 = (int)fx, y0 = (int)fy;
        int x1 = Math.Min(x0 + 1, tex.Width - 1);
        int y1 = Math.Min(y0 + 1, tex.Height - 1);
        float tx = fx - x0, ty = fy - y0;

        var top = Vector4.Lerp(PixelPremul(tex, x0, y0), PixelPremul(tex, x1, y0), tx);
        var bot = Vector4.Lerp(PixelPremul(tex, x0, y1), PixelPremul(tex, x1, y1), tx);
        return Vector4.Lerp(top, bot, ty);
    }

    private static Vector4 PixelPremul(RgbaBuffer tex, int x, int y)
    {
        int i = (y * tex.Width + x) * 4;
        float a = tex.Pixels[i + 3] / 255f;
        return new Vector4((tex.Pixels[i] / 255f) * a, (tex.Pixels[i + 1] / 255f) * a, (tex.Pixels[i + 2] / 255f) * a, a);
    }
}
