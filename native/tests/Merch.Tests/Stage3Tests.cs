using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using Merch.Rendering.Templates.Akmt;
using Merch.Rendering.Templates.BuiltIn;
using Merch.Viewport3D;
using Xunit;

namespace Merch.Tests;

public sealed class Stage3Tests
{
    private static string AssetsRoot => Path.Combine(AppContext.BaseDirectory, "assets");

    [Fact]
    public void PsdReaderRoundTripsWrittenLayeredPsdAndSplitsE2()
    {
        var full = new RgbaBuffer(20, 20, MakeSolid(20, 20, 20, 40, 80, 255));
        var upperBg = new RgbaBuffer(10, 10, MakeSolid(10, 10, 10, 220, 30, 255));
        var subjectPx = MakeSolid(8, 8, 255, 10, 10, 255);
        // Mark outer border pixels transparent so SplitE2 identifies it as the cutout portrait layer.
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                if (x == 0 || y == 0 || x == 7 || y == 7)
                    subjectPx[(y * 8 + x) * 4 + 3] = 0;
        var subject = new RgbaBuffer(8, 8, subjectPx);
        // Adobe PSD binary order: bottom to top.
        var layers = new[]
        {
            new RenderedLayer(LayerRole.TextColor, "底层背景", full, 0, 0),
            new RenderedLayer(LayerRole.TextColor, "上层背景", upperBg, 0, 0),
            new RenderedLayer(LayerRole.Character, "人物主体", subject, 12, 12)
        };
        using var ms = new MemoryStream();
        PsdWriter.Write(ms, full, layers, dpi: 300);
        ms.Position = 0;

        var doc = PsdReader.Read(ms);
        Assert.Equal(20, doc.Width);
        Assert.Equal(20, doc.Height);
        Assert.Equal(8, doc.BitDepth);
        Assert.Equal(300, doc.HorizontalPpi);
        Assert.Equal(3, doc.Layers.Count);
        Assert.Equal("底层背景", doc.Layers[0].Name);
        Assert.Equal("人物主体", doc.Layers[2].Name);
        Assert.Equal(12, doc.Layers[2].Left);
        Assert.Equal(12, doc.Layers[2].Top);
        Assert.Equal(255, doc.Layers[2].Image.Pixels[0]);
        Assert.Equal(10, doc.Layers[2].Image.Pixels[1]);

        ms.Position = 0;
        var split = PsdReader.SplitE2(ms);
        Assert.NotNull(split.Portrait);
        Assert.NotNull(split.Background);
        Assert.Equal(3, split.LayerCount);
        // Overlapping top-left pixel (2,2) must come from upper background (green), not bottom (blue).
        int overlap = (2 * 20 + 2) * 4;
        Assert.Equal(220, split.Background!.Pixels[overlap + 1]);
        // Non-overlapping pixel (18,18) must come from bottom background (blue).
        int baseOnly = (18 * 20 + 18) * 4;
        Assert.Equal(80, split.Background.Pixels[baseOnly + 2]);
    }

    [Fact]
    public void PsdReaderDecodes16BitLr16WithZipPredictionAndRelativeMask()
    {
        const int w = 4, h = 2;
        using var ms = new MemoryStream();
        void Be16(ushort v) { ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
        void Be32(uint v) { Be16((ushort)(v >> 16)); Be16((ushort)v); }
        void Tag(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

        Tag("8BPS"); Be16(1); ms.Write(new byte[6]); Be16(3); Be32(h); Be32(w); Be16(16); Be16(3);
        Be32(0); // color mode
        Be32(0); // image resources

        byte[] ZipPredict16(ushort[] samples)
        {
            var raw = new byte[w * h * 2];
            for (int y = 0; y < h; y++)
            {
                ushort prev = 0;
                for (int x = 0; x < w; x++)
                {
                    ushort val = samples[y * w + x];
                    ushort delta = x == 0 ? val : unchecked((ushort)(val - prev));
                    prev = val;
                    int o = (y * w + x) * 2;
                    raw[o] = (byte)(delta >> 8);
                    raw[o + 1] = (byte)delta;
                }
            }
            using var zms = new MemoryStream();
            zms.WriteByte(0); zms.WriteByte(3); // compression = 3 (ZIP with prediction)
            using (var z = new ZLibStream(zms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            return zms.ToArray();
        }

        // Layer positioned at (2, 1) with relative mask flag (0x01) covering only x=2..3 (local x=2..3 -> doc x=4..5).
        var r = ZipPredict16([0xFFFF, 0xFFFF, 0x8000, 0x8000, 0xFFFF, 0xFFFF, 0x8000, 0x8000]);
        var g = ZipPredict16(new ushort[w * h]);
        var b = ZipPredict16(new ushort[w * h]);
        var a = ZipPredict16(Enumerable.Repeat((ushort)0xFFFF, w * h).ToArray());
        var m = ZipPredict16([0x0000, 0x0000, 0xFFFF, 0xFFFF, 0x0000, 0x0000, 0xFFFF, 0xFFFF]);
        // Mask has local top=0, left=0, right=4, bottom=2, relative flag=0x01, defaultColor=0
        using var lr16 = new MemoryStream();
        void L16(ushort v) { lr16.WriteByte((byte)(v >> 8)); lr16.WriteByte((byte)v); }
        void L32(uint v) { L16((ushort)(v >> 16)); L16((ushort)v); }
        L16(1); // 1 layer
        L32(1); L32(2); L32(1 + h); L32(2 + w); // top, left, bottom, right
        L16(5);
        L16(0xFFFF); L32((uint)a.Length);
        L16(0); L32((uint)r.Length);
        L16(1); L32((uint)g.Length);
        L16(2); L32((uint)b.Length);
        L16(0xFFFE); L32((uint)m.Length);
        lr16.Write(Encoding.ASCII.GetBytes("8BIMnorm"));
        lr16.Write([255, 0, 0, 0]);
        // extra data: mask(20) + blend(4) + pascal name("L\0\0" -> 4 bytes)
        L32(24 + 4 + 4);
        L32(20); L32(0); L32(0); L32(h); L32(w); lr16.WriteByte(0); lr16.WriteByte(0x01); L16(0);
        L32(0);
        lr16.Write([1, (byte)'L', 0, 0]);
        lr16.Write(a); lr16.Write(r); lr16.Write(g); lr16.Write(b); lr16.Write(m);
        if ((lr16.Length & 1) != 0) lr16.WriteByte(0);
        var lrBytes = lr16.ToArray();

        // Non-empty 8-bit placeholder primary LayerInfo (would throw truncated if decoded as 16-bit before Lr16!)
        using var stub = new MemoryStream();
        void S16(ushort v) { stub.WriteByte((byte)(v >> 8)); stub.WriteByte((byte)v); }
        void S32(uint v) { S16((ushort)(v >> 16)); S16((ushort)v); }
        S16(1);
        S32(0); S32(0); S32(h); S32(w);
        S16(1); S16(0); S32((uint)(2 + w * h)); // 8-bit sized payload (too short for 16-bit!)
        stub.Write(Encoding.ASCII.GetBytes("8BIMnorm")); stub.Write([255, 0, 0, 0]);
        S32(12); S32(0); S32(0); stub.Write([1, (byte)'X', 0, 0]);
        S16(0); stub.Write(new byte[w * h]);
        if ((stub.Length & 1) != 0) stub.WriteByte(0);
        var stubBytes = stub.ToArray();

        // LayerMask section: non-empty 8-bit stub LayerInfo + Mt16(0) + Lr16(lrBytes)
        Be32((uint)(4 + stubBytes.Length + 12 + 12 + lrBytes.Length));
        Be32((uint)stubBytes.Length);
        ms.Write(stubBytes);
        Tag("8BIM"); Tag("Mt16"); Be32(0);
        Tag("8BIM"); Tag("Lr16"); Be32((uint)lrBytes.Length); ms.Write(lrBytes);
        // Image data (raw 16-bit dummy)
        Be16(0); ms.Write(new byte[w * h * 3 * 2]);

        ms.Position = 0;
        var doc = PsdReader.Read(ms);
        Assert.Equal(16, doc.BitDepth);
        var layer = Assert.Single(doc.Layers);
        Assert.True(layer.HasMask);
        // Left half masked out (alpha 0), right half visible (alpha 255) with R=0x80.
        Assert.Equal(0, layer.Image.Pixels[3]);
        Assert.Equal(255, layer.Image.Pixels[2 * 4 + 3]);
        Assert.Equal(0x80, layer.Image.Pixels[2 * 4]);
    }

    [Fact]
    public void AkmtRendererAppliesPartialOpacityToPortraitLayer()
    {
        using var portraitStream = new MemoryStream();
        PngExport.Write(portraitStream, new RgbaBuffer(100, 100, MakeSolid(100, 100, 255, 0, 0, 255)), 300);
        var manifest = new AkmtManifest
        {
            Id = "opacity-test",
            Name = "Opacity",
            Width = 200,
            Height = 200,
            Dpi = 300,
            Layers = [new AkmtLayerSpec { Type = "portrait", Side = "front", Opacity = 0.5f }]
        };
        var pkg = new AkmtTemplatePackage("ext:opacity-test", "mem.akmt", false, manifest, new Dictionary<string, byte[]>());
        using var service = new RenderService();
        var res = service.Render(new DocumentSnapshot(new TemplateId(pkg.Id)) { PortraitBytes = portraitStream.ToArray() }, AssetsRoot, pkg);
        byte centerAlpha = res.Preview.Pixels[(150 * 200 + 100) * 4 + 3];
        Assert.InRange(centerAlpha, 120, 136);
    }

    [Fact]
    public void PortraitPlacementMatchesTemplateFractions()
    {
        var pass1 = PortraitPlacement.ComputeRect("pass1", 1000, 2000, 500, 500, 1f, 10f, -20f);
        Assert.Equal(1440f, pass1.H, 1);
        Assert.Equal(-120f, pass1.Y, 1);
        var elite = PortraitPlacement.ComputeRect("elite", 1000, 2000, 500, 500, 1f, 0f, 0f);
        Assert.Equal(1760f, elite.H, 1);
        Assert.Equal(240f, elite.Y, 1);
        var ext = PortraitPlacement.ComputeRect("ext:custom", 1000, 2000, 500, 500, 1f, 0f, 0f);
        Assert.Equal(elite, ext);
    }

    [Fact]
    public void AkmtStoreUniqueFileNamesPreventCollisionAndRejectNullLayers()
    {
        string fn1 = AkmtStore.BuildUniqueFileName("ext:a?b");
        string fn2 = AkmtStore.BuildUniqueFileName("ext:a*b");
        Assert.NotEqual(fn1, fn2);

        using var badManifest = new MemoryStream();
        using (var zip = new ZipArchive(badManifest, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("manifest.json");
            using var s = e.Open();
            s.Write(Encoding.UTF8.GetBytes("""{"id":"bad","name":"Bad","width":200,"height":200,"dpi":300,"layers":null}"""));
        }
        badManifest.Position = 0;
        Assert.Throws<InvalidDataException>(() => AkmtStore.LoadPackageStream(badManifest, "bad.akmt"));
    }

    [Fact]
    public void AkmtStoreLoadsValidPackageAndRejectsTraversal()
    {
        using var validZip = new MemoryStream();
        using (var zip = new ZipArchive(validZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = new AkmtManifest
            {
                Id = "test-card",
                Name = "测试模板",
                Width = 400,
                Height = 200,
                Dpi = 300,
                Layers =
                [
                    new AkmtLayerSpec { Type = "rect", Side = "front", Color = "#123456", X = 0, Y = 0, W = 400, H = 200 },
                    new AkmtLayerSpec { Type = "text", Side = "front", Bind = "englishName", Font = "BebasNeue-Bold.otf", Color = "#FFFFFF", X = 20, Y = 120, FontSize = 64, TrackingEm = -0.02f },
                    new AkmtLayerSpec { Type = "barcode", Side = "front", Color = "#FFFFFF", X = 20, Y = 150, W = 200, H = 24 }
                ]
            };
            var entry = zip.CreateEntry("manifest.json");
            using (var es = entry.Open())
                es.Write(JsonSerializer.SerializeToUtf8Bytes(manifest));
        }
        validZip.Position = 0;
        var pkg = AkmtStore.LoadPackageStream(validZip, "test.akmt");
        Assert.Equal("ext:test-card", pkg.Id);
        Assert.Equal(300, pkg.ToDefinition().Dpi);

        using var service = new RenderService();
        var result = service.Render(new DocumentSnapshot(new TemplateId(pkg.Id)) { EnglishName = "AMIYA" }, AssetsRoot, pkg);
        Assert.Equal(400, result.Preview.Width);
        Assert.Equal(200, result.Preview.Height);
        Assert.NotNull(result.BackPreview);

        using var badZip = new MemoryStream();
        using (var zip = new ZipArchive(badZip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("../evil.txt");
            using var es = entry.Open();
            es.Write(Encoding.UTF8.GetBytes("nope"));
        }
        badZip.Position = 0;
        Assert.Throws<InvalidDataException>(() => AkmtStore.LoadPackageStream(badZip, "bad.akmt"));
    }

    [Fact]
    public void SvgTemplateRendererUsesViewportWhenWidthDiffersFromViewBox()
    {
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 20 10"><rect x="10" y="0" width="10" height="10" fill="#ff0000"/></svg>""";
        string tmp = Path.Combine(Path.GetTempPath(), $"svg-test-{Guid.NewGuid():N}.svg");
        File.WriteAllText(tmp, svg);
        try
        {
            using var bmp = SvgTemplateRenderer.Render(tmp, 200, 100, "#000000", "#000000", "#ffffff");
            // Left half must stay transparent; right half must be solid red (no 10x double scale!).
            Assert.Equal(0, bmp.GetPixel(40, 50).Alpha);
            Assert.Equal(255, bmp.GetPixel(150, 50).Red);
            Assert.Equal(255, bmp.GetPixel(150, 50).Alpha);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public void AcrylicSoftwareRendererProducesTransparentBackgroundAndCorrectBackOrientation()
    {
        // Left half RED, right half BLUE.
        var px = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                int i = (y * 64 + x) * 4;
                bool left = x < 32;
                px[i] = left ? (byte)255 : (byte)0;
                px[i + 1] = 0;
                px[i + 2] = left ? (byte)0 : (byte)255;
                px[i + 3] = 255;
            }
        var tex = new RgbaBuffer(64, 64, px);

        var backScene = new AcrylicSceneSnapshot(
            80f, 80f, 4f,
            [new MaterialLayer(new RenderedLayer(LayerRole.Back, "back", tex, 0, 0), -2f, 1f)],
            new CameraPreset(new Vector3(0f, 0f, -220f), Vector3.Zero, Vector3.UnitY, 35f));

        var renderer = new AcrylicSoftwareRenderer();
        // Readable BackPreview (backIsMirrored: false) must show RED on viewer's LEFT.
        var readable = renderer.Render(backScene, 200, 200, backIsMirrored: false);
        Assert.Equal(0, readable.Pixels[3]); // transparent corner
        int leftIdx = (100 * 200 + 70) * 4;
        int rightIdx = (100 * 200 + 130) * 4;
        Assert.True(readable.Pixels[leftIdx] > readable.Pixels[leftIdx + 2]);   // red on left
        Assert.True(readable.Pixels[rightIdx + 2] > readable.Pixels[rightIdx]); // blue on right

        // Mirrored print back (backIsMirrored: true) flips it so BLUE is on viewer's LEFT.
        var mirrored = renderer.Render(backScene, 200, 200, backIsMirrored: true);
        Assert.True(mirrored.Pixels[leftIdx + 2] > mirrored.Pixels[leftIdx]);
    }

    [Fact]
    public void RamDiagonalSlashHasZeroWhiteLeakPastSplit()
    {
        using var service = new RenderService();
        var result = service.Render(new DocumentSnapshot(new TemplateId("ram")) { EnglishName = "MON3TR" }, AssetsRoot);
        int nonZero = 0;
        for (int y = 0; y < 1400; y++)
            for (int x = 196; x < 230; x++)
                if (result.Preview.Pixels[(y * result.Preview.Width + x) * 4 + 3] > 0)
                    nonZero++;
        Assert.Equal(0, nonZero);
    }

    [Fact]
    public void PortraitPlacementAndFlipRotateRenderCleanly()
    {
        var baseRect = PortraitPlacement.ComputeRect("ram", 1205, 2929, 400, 800, 1f, 0f, 0f, 1f, 1f);
        var stretched = PortraitPlacement.ComputeRect("ram", 1205, 2929, 400, 800, 1f, 0f, 0f, 2f, 0.5f);
        Assert.Equal(baseRect.W * 2f, stretched.W, 2);
        Assert.Equal(baseRect.H * 0.5f, stretched.H, 2);
        // Center stays anchored
        Assert.Equal(baseRect.X + baseRect.W / 2f, stretched.X + stretched.W / 2f, 2);
        Assert.Equal(baseRect.Y + baseRect.H / 2f, stretched.Y + stretched.H / 2f, 2);

        // Render with rotation + flipH + flipV + non-uniform scale
        var px = MakeSolid(32, 32, 255, 0, 0, 255);
        using var ms = new MemoryStream();
        PngExport.Write(ms, new RgbaBuffer(32, 32, px), 72);
        using var svc = new RenderService();
        var doc = new DocumentSnapshot(new TemplateId("ram"))
        {
            PortraitBytes = ms.ToArray(),
            PortraitScaleX = 1.4f,
            PortraitScaleY = 0.8f,
            PortraitRotationDeg = 35f,
            PortraitFlipH = true,
            PortraitFlipV = true
        };
        var res = svc.Render(doc, AssetsRoot);
        Assert.Equal(1205, res.Preview.Width);
    }

    [Fact]
    public void LayerCompositorPreservesExactRgbaChannelsWithoutBgraSwap()
    {
        // Pure yellow-green #dce16a (R=220, G=225, B=106) — previously shifted to cyan #6ae1dc on Windows!
        var layer = new RenderedLayer(LayerRole.Character, "theme", new RgbaBuffer(16, 16, MakeSolid(16, 16, 0xDC, 0xE1, 0x6A, 255)), 0, 0);
        var composited = LayerCompositor.Composite(16, 16, [layer], [true]);
        int i = (8 * 16 + 8) * 4;
        Assert.Equal(0xDC, composited.Pixels[i]);
        Assert.Equal(0xE1, composited.Pixels[i + 1]);
        Assert.Equal(0x6A, composited.Pixels[i + 2]);
        Assert.Equal(255, composited.Pixels[i + 3]);
    }

    [Fact]
    public void SwatchStoreNormalizesPersistsAndRemovesColors()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"swatch-test-{Guid.NewGuid():N}");
        try
        {
            var store = new SwatchStore();
            store.Load(dir);
            Assert.NotEmpty(store.Colors);
            Assert.True(store.Add("DCE16A"));
            Assert.Equal("#dce16a", store.Colors[0]);
            Assert.Equal("#ffffff", SwatchStore.Normalize("fff"));
            Assert.Null(SwatchStore.Normalize("not-a-color"));

            var reloaded = new SwatchStore();
            reloaded.Load(dir);
            Assert.Equal("#dce16a", reloaded.Colors[0]);
            Assert.True(reloaded.Remove("#DCE16A"));
            Assert.DoesNotContain("#dce16a", reloaded.Colors);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void BitmapDecodeCacheReusesEntryEvictsAndSurvivesEarlyDispose()
    {
        byte[] MakePng(byte r, byte g, byte b)
        {
            var buf = new RgbaBuffer(16, 16, MakeSolid(16, 16, r, g, b, 255));
            using var ms = new MemoryStream();
            PngExport.Write(ms, buf, 72);
            return ms.ToArray();
        }

        using var cache = new BitmapDecodeCache();
        var png0 = MakePng(10, 20, 30);
        using (var first = cache.Decode(png0))
        using (var second = cache.Decode(png0))
        {
            Assert.Same(first.Bitmap, second.Bitmap);
            Assert.Equal(16, first.Bitmap.Width);
        }

        // Hold lease across eviction (> MaxEntries = 8) and ensure bitmap remains valid until released.
        using var held = cache.Decode(png0);
        for (int i = 1; i <= 9; i++)
        {
            using var tmp = cache.Decode(MakePng((byte)(i * 25), 0, 0));
            Assert.Equal(16, tmp.Bitmap.Width);
        }
        Assert.Equal((byte)10, held.Bitmap.GetPixel(0, 0).Red);
    }

    [Fact]
    public void ContourMeshBuilderBuildsAll12TemplatesWithValidHolesAndBevel()
    {
        string[] ids = ["ram", "card", "pass1", "pass2", "endfield", "elite", "as25", "skinpass", "badge", "nameplate", "floppy", "hangtag", "ext:custom"];
        foreach (var id in ids)
        {
            var contour = TemplateContours.ForTemplate(id, 150f, 250f, nameplateHasHole: true, defaultThicknessMm: 4f);
            var mesh = ContourMeshBuilder.Build(contour, 4f);
            Assert.True(mesh.CapVertexCount >= 3, $"{id}: empty cap");
            Assert.True(mesh.EdgeVertexCount >= 18, $"{id}: missing bevel/edges");
            Assert.All(mesh.CapFrontVertices, f => Assert.True(float.IsFinite(f)));
            Assert.All(mesh.EdgeVertices, f => Assert.True(float.IsFinite(f)));
        }

        var npHole = ContourMeshBuilder.Build(TemplateContours.ForTemplate("nameplate", 254f, 164f, nameplateHasHole: true), 2f);
        var npSolid = ContourMeshBuilder.Build(TemplateContours.ForTemplate("nameplate", 254f, 164f, nameplateHasHole: false), 2f);
        Assert.True(npHole.EdgeVertexCount > npSolid.EdgeVertexCount);
    }

    [Fact]
    public void StreamingProxyDownsampleHandlesLargePngWithoutFullResAllocation()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"large-proxy-{Guid.NewGuid():N}.png");
        try
        {
            // Write a 4800×3200 solid PNG with a red center band
            int w = 4800, h = 3200;
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                bool mid = y >= 1000 && y < 2200;
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    px[i] = mid ? (byte)220 : (byte)40;
                    px[i + 1] = 80;
                    px[i + 2] = 160;
                    px[i + 3] = 255;
                }
            }
            using (var fs = File.Create(tmp))
                PngExport.Write(fs, new RgbaBuffer(w, h, px), 72);

            using var cache = new BitmapDecodeCache();
            using var lease1 = cache.DecodeFile(tmp, "test-large-1", maxEdge: 1024);
            using var lease2 = cache.DecodeFile(tmp, "test-large-1", maxEdge: 1024);
            Assert.Same(lease1.Bitmap, lease2.Bitmap);
            Assert.Equal(1024, lease1.Bitmap.Width);
            Assert.InRange(lease1.Bitmap.Height, 680, 686);
            var midPx = lease1.Bitmap.GetPixel(512, 341);
            Assert.True(midPx.Red > 200);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void ContourBackgroundIsFixedInDarkModeAndAdaptiveInLightMode()
    {
        var darkA = AcrylicTexturePrep.RenderContourBackground(AssetsRoot, "#dce16a", darkTone: true, 480, 320);
        var darkB = AcrylicTexturePrep.RenderContourBackground(AssetsRoot, "#0ea5e9", darkTone: true, 480, 320);
        Assert.Equal(darkA.Pixels, darkB.Pixels); // Dark contour must NEVER shift with theme color!

        var lightA = AcrylicTexturePrep.RenderContourBackground(AssetsRoot, "#dce16a", darkTone: false, 480, 320);
        var lightB = AcrylicTexturePrep.RenderContourBackground(AssetsRoot, "#0ea5e9", darkTone: false, 480, 320);
        Assert.NotEqual(lightA.Pixels, lightB.Pixels); // Light contour adapts subtly to theme color!
    }

    [Fact]
    public void AcrylicSandwichPrepExtractsAllLayersAndBlurredGhost()
    {
        using var service = new RenderService();
        var result = service.Render(new DocumentSnapshot(new TemplateId("ram")) { EnglishName = "MON3TR" }, AssetsRoot);
        var sw = AcrylicTexturePrep.Prepare(result, 1024);
        Assert.Equal(1024, sw.Top.Height);
        Assert.Equal(sw.Top.Width, sw.Mid.Width);
        Assert.Equal(sw.Top.Width, sw.WhiteInk.Width);
        Assert.Equal(sw.Top.Width, sw.Back.Width);
        Assert.Equal(Math.Max(1, sw.Top.Width / 2), sw.TextGhost.Width);
        Assert.Equal(Math.Max(1, sw.Top.Width / 2), sw.ShadowMask.Width);
        Assert.Contains(sw.TextGhost.Pixels, b => b > 0);
        Assert.Contains(sw.ShadowMask.Pixels, b => b > 0);
    }

#if EDITION_FULL
    [Fact]
    public void SkinpassBottomBarAlignsAtTopAndBottomAcrossFrontAndBack()
    {
        using var service = new RenderService();
        var result = service.Render(new DocumentSnapshot(new TemplateId("skinpass")) { EnglishName = "AMIYA" }, AssetsRoot);
        Assert.NotNull(result.BackPreview);
        int w = result.Preview.Width;
        Assert.True(result.Preview.Pixels[(2456 * w + (w - 4)) * 4 + 3] > 200);
        Assert.True(result.BackPreview!.Pixels[(2456 * w + 4) * 4 + 3] > 200);
        // Compare bottom-bar top anti-aliased edge on the non-arch edge (front x=4 vs back x=w-4).
        byte frontA = result.Preview.Pixels[(2338 * w + 4) * 4 + 3];
        byte backA = result.BackPreview.Pixels[(2338 * w + (w - 4)) * 4 + 3];
        Assert.Equal(frontA, backA);
    }
#endif

    private static byte[] MakeSolid(int w, int h, byte r, byte g, byte b, byte a)
    {
        var data = new byte[w * h * 4];
        for (int i = 0; i < data.Length; i += 4)
        {
            data[i] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = a;
        }
        return data;
    }
}
