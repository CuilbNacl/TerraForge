using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Merch.Core;
using Merch.Psd;
using Merch.Viewport3D;
using Merch.Rendering;
using Merch.Rendering.Templates.Akmt;
using Xunit;

namespace Merch.Tests;

public sealed class AkmtV2Tests
{
    private static string AssetsRoot => Path.Combine(AppContext.BaseDirectory, "assets");

    private static byte[] MakePng(int w, int h, Func<int, int, (byte R, byte G, byte B, byte A)> pixelFn)
    {
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var (r, g, b, a) = pixelFn(x, y);
            int i = (y * w + x) * 4;
            pixels[i] = r; pixels[i + 1] = g; pixels[i + 2] = b; pixels[i + 3] = a;
        }
        using var ms = new MemoryStream();
        PngExport.Write(ms, new RgbaBuffer(w, h, pixels), 300);
        return ms.ToArray();
    }

    private static PortablePaths ImportPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), $"akmt-import-{Guid.NewGuid():N}");
        var paths = PortablePaths.Resolve(["--portable-root", root]);
        Assert.False(paths.IsFallback);
        return paths;
    }

    private static string WriteImportFixture(PortablePaths paths, string name, byte pixel, string id = "test-update")
    {
        string path = Path.Combine(paths.Root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var json = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(json, new AkmtManifest { Id = id, Name = "Same name", Width = 128, Height = 128 });
        using var image = zip.CreateEntry("art.png").Open();
        image.Write(MakePng(8, 8, (_, _) => (pixel, 20, 60, 255)));
        return path;
    }

    [Fact]
    public void IdenticalImportKeepsInstalledInstanceAndDoesNotWrite()
    {
        var paths = ImportPaths();
        var store = new AkmtStore();
        string source = WriteImportFixture(paths, "first.zip", 12);
        var installed = store.ImportPackage(source, paths);
        using var held = File.Open(installed.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.True(store.PrepareImport(source).Identical);
        Assert.Same(installed, store.ImportPackage(source, paths));
        Assert.Same(installed, store.ImportPackage(installed.SourcePath, paths));
        Assert.False(Directory.Exists(Path.Combine(paths.UserData, "template-backups")));
    }

    [Fact]
    public void IdenticalReimportRestoresMissingCopyButDoesNotOverwriteUnexpectedChanges()
    {
        var paths = ImportPaths();
        var store = new AkmtStore();
        string source = WriteImportFixture(paths, "first.zip", 12);
        var original = store.ImportPackage(source, paths);
        File.Move(original.SourcePath, Path.Combine(paths.Root, "moved.zip"));
        var restored = store.ImportPackage(source, paths);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(restored.SourcePath));
        string other = WriteImportFixture(paths, "other.zip", 77);
        File.Copy(other, restored.SourcePath, overwrite: true);
        Assert.Throws<IOException>(() => store.ImportPackage(source, paths));
        Assert.Equal(File.ReadAllBytes(other), File.ReadAllBytes(restored.SourcePath));
        Assert.Same(restored, store.TryGet(restored.Id));
    }

    [Fact]
    public void FailedBackupLeavesInstalledPackageAndMemoryIntact()
    {
        var paths = ImportPaths();
        var store = new AkmtStore();
        string first = WriteImportFixture(paths, "first.zip", 12);
        var installed = store.ImportPackage(first, paths);
        File.WriteAllText(Path.Combine(paths.UserData, "template-backups"), "blocked");
        var plan = store.PrepareImport(WriteImportFixture(paths, "second.zip", 50));
        Assert.ThrowsAny<IOException>(() => store.CommitImport(plan, paths, confirmReplacement: true));
        Assert.Same(installed, store.TryGet(installed.Id));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(installed.SourcePath));
        Assert.Single(Directory.GetFiles(Path.Combine(paths.UserData, "templates")));
    }

    [Fact]
    public void AssetOnlyUpdateRequiresConfirmationAndCanBeRestoredAfterRestart()
    {
        var paths = ImportPaths();
        var store = new AkmtStore();
        string first = WriteImportFixture(paths, "first.zip", 12);
        string second = WriteImportFixture(paths, "next.zip", 50);
        var original = store.ImportPackage(first, paths);
        var plan = store.PrepareImport(second);
        Assert.True(plan.RequiresConfirmation);
        Assert.Throws<InvalidOperationException>(() => store.CommitImport(plan, paths));
        Assert.Throws<InvalidOperationException>(() => store.ImportPackage(second, paths));
        Assert.Same(original, store.TryGet(original.Id));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(original.SourcePath));
        var updated = store.CommitImport(plan, paths, confirmReplacement: true);
        Assert.Equal(File.ReadAllBytes(second), File.ReadAllBytes(updated.SourcePath));
        string backup = Assert.Single(Directory.GetFiles(Path.Combine(paths.UserData, "template-backups")));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(backup));
        Assert.Throws<IOException>(() => store.CommitImport(plan, paths, confirmReplacement: true));
        var reopened = new AkmtStore();
        reopened.LoadAll(paths);
        Assert.Equal(updated.Assets["art.png"], Assert.Single(reopened.Packages).Assets["art.png"]);
        var restored = reopened.CommitImport(reopened.PrepareImport(backup), paths, confirmReplacement: true);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(restored.SourcePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImportApprovalCannotBeReusedForChangedFiles(bool changeSource)
    {
        var paths = ImportPaths();
        var store = new AkmtStore();
        string first = WriteImportFixture(paths, "first.zip", 12);
        string second = WriteImportFixture(paths, "next.zip", 50);
        var original = store.ImportPackage(first, paths);
        var plan = store.PrepareImport(second);
        string third = WriteImportFixture(paths, "other.zip", 99);
        File.Copy(third, changeSource ? second : original.SourcePath, overwrite: true);
        Assert.Throws<IOException>(() => store.CommitImport(plan, paths, confirmReplacement: true));
        Assert.Same(original, store.TryGet(original.Id));
        Assert.Equal(File.ReadAllBytes(changeSource ? first : third), File.ReadAllBytes(original.SourcePath));
        Assert.Single(Directory.GetFiles(Path.Combine(paths.UserData, "templates")));
    }

    [Fact]
    public void LocalTemplateCanBeInstalledWithoutOverwritingTheExternalFile()
    {
        var paths = ImportPaths();
        string local = WriteImportFixture(paths, Path.Combine("external-templates", "local.zip"), 12);
        byte[] original = File.ReadAllBytes(local);
        var store = new AkmtStore();
        store.LoadAll(paths);
        var plan = store.PrepareImport(local);
        Assert.True(plan.Identical);
        Assert.False(plan.Previous!.IsInstalled);
        var installed = store.CommitImport(plan, paths);
        Assert.True(installed.IsInstalled);
        string changed = WriteImportFixture(paths, "update.zip", 42, "TEST-UPDATE");
        Assert.True(store.PrepareImport(changed).RequiresConfirmation);
        var updated = store.CommitImport(store.PrepareImport(changed), paths, confirmReplacement: true);
        Assert.Equal(installed.Id, updated.Id);
        Assert.Equal(original, File.ReadAllBytes(local));
        Assert.Single(store.Packages);
    }

    [Fact]
    public async Task PackageBitmapSurvivesEvictionUntilLastLeaseEnds()
    {
        byte[] png = MakePng(8, 8, (_, _) => (34, 90, 12, 255));
        using var first = AkmtRenderer.GetCachedPackagePng("held", "shared", png);
        using var second = AkmtRenderer.GetCachedPackagePng("held", "shared", png);
        var original = first.Bitmap;
        Assert.Same(original, second.Bitmap);
        await Task.Run(() =>
        {
            for (int i = 0; i < 110; i++)
            {
                using var lease = AkmtRenderer.GetCachedPackagePng("held", $"frame{i}", png);
                Assert.NotEqual(IntPtr.Zero, lease.Bitmap.Handle);
                Assert.Equal((byte)34, lease.Bitmap.GetPixel(0, 0).Red);
            }
        });
        using var reloaded = AkmtRenderer.GetCachedPackagePng("held", "shared", png);
        Assert.NotSame(original, reloaded.Bitmap);
        first.Dispose();
        first.Dispose();
        Assert.NotEqual(IntPtr.Zero, second.Bitmap.Handle);
        Assert.Equal((byte)90, second.Bitmap.GetPixel(1, 1).Green);
        second.Dispose();
        Assert.Equal(IntPtr.Zero, original.Handle);
        Assert.NotEqual(IntPtr.Zero, reloaded.Bitmap.Handle);
    }

    [Theory]
    [InlineData(2, 4096)]
    [InlineData(48, 512)]
    public void BitmapCacheEvictsLeastRecentlyUsedByCountOrBytes(int maxEntries, int maxBytes)
    {
        using var cache = new BitmapDecodeCache(maxEntries, maxBytes);
        var png = MakePng(8, 8, (_, _) => (10, 20, 30, 255)); // 256 decoded bytes
        SkiaSharp.SKBitmap Read(string key)
        {
            using var lease = cache.Decode(png, cacheKey: key);
            return lease.Bitmap;
        }
        var hot = Read("a");
        var cold = Read("b");
        Assert.Same(hot, Read("a"));
        var latest = Read("c");
        Assert.Equal(IntPtr.Zero, cold.Handle);
        Assert.Same(hot, Read("a"));
        Assert.Same(latest, Read("c"));
        using var oversized = cache.Decode(MakePng(40, 40, (_, _) => (50, 40, 30, 255)));
        var standalone = oversized.Bitmap;
        Assert.NotEqual(IntPtr.Zero, standalone.Handle);
        oversized.Dispose();
        Assert.Equal(IntPtr.Zero, standalone.Handle);
        Assert.Same(hot, Read("a"));
        Assert.Same(latest, Read("c"));
    }

    [Fact]
    public void ChangedPackageAssetGetsNewPixelsWhileOldLeaseRemainsValid()
    {
        var error = Assert.Throws<InvalidDataException>(() => AkmtRenderer.GetCachedPackagePng("same", "art", [1, 2, 3]));
        Assert.Contains("art", error.Message);
        using var old = AkmtRenderer.GetCachedPackagePng("same", "art", MakePng(8, 8, (_, _) => (12, 20, 40, 255)));
        using var next = AkmtRenderer.GetCachedPackagePng("same", "art", MakePng(8, 8, (_, _) => (78, 20, 40, 255)));
        Assert.Equal((byte)12, old.Bitmap.GetPixel(0, 0).Red);
        Assert.Equal((byte)78, next.Bitmap.GetPixel(0, 0).Red);
    }

    [Fact]
    public async Task ConcurrentPackagePreviewsAndExportsMatchSerialPixelsUnderEviction()
    {
        byte[] art = MakePng(16, 16, (x, y) => ((byte)(x * 15), 80, 180, (byte)(y * 17)));
        var manifest = new AkmtManifest
        {
            Id = "cache", Width = 80, Height = 96, SplitFrontLayers = true,
            Layers =
            [
                new() { Type = "image", Src = "art", Role = "character" },
                new() { Type = "maskGradient", Src = "mask", Role = "textColor", Opacity = .62f },
                new() { Type = "image", Src = "badge", Side = "back", BackBadgeTransform = true }
            ]
        };
        var pkg = new AkmtTemplatePackage("ext:cache", "synthetic", false, manifest,
            new Dictionary<string, byte[]> { ["art"] = art, ["mask"] = art, ["badge"] = art });
        var doc = new DocumentSnapshot(pkg.ToDefinition().TemplateId) { LogoScale = .8f, LogoX = 5 };
        using var baseline = new RenderService();
        var preview = baseline.RenderPreview(doc, AssetsRoot, pkg, maxPreviewEdge: 64);
        var print = baseline.Render(doc, AssetsRoot, pkg);
        Assert.Single(print.StageLogos);
        Assert.Equal(5, print.Layers.Count);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Render(bool exporting)
        {
            using var renderer = new RenderService();
            await start.Task;
            for (int i = 0; i < 48; i++)
            {
                // Both jobs request the same artwork as well as enough distinct keys to evict it.
                var current = pkg with { Id = $"ext:cache-{i}" };
                var input = doc with { TemplateId = current.ToDefinition().TemplateId };
                var actual = exporting ? renderer.Render(input, AssetsRoot, current)
                    : renderer.RenderPreview(input, AssetsRoot, current, maxPreviewEdge: 64);
                var expected = exporting ? print : preview;
                Assert.True(expected.Preview.Pixels.AsSpan().SequenceEqual(actual.Preview.Pixels));
                Assert.True(expected.BackPreview!.Pixels.AsSpan().SequenceEqual(actual.BackPreview!.Pixels));
                Assert.Equal(expected.StageLogos, actual.StageLogos);
                Assert.Equal(expected.Layers.Count, actual.Layers.Count);
                for (int n = 0; n < expected.Layers.Count; n++)
                    Assert.True(expected.Layers[n].Buffer.Pixels.AsSpan().SequenceEqual(actual.Layers[n].Buffer.Pixels));
            }
        }
        var jobs = Task.WhenAll(Task.Run(() => Render(false)), Task.Run(() => Render(true)),
            Task.Run(() => Render(false)), Task.Run(() => Render(true)));
        start.SetResult();
        await jobs;
    }

    private static AkmtTemplatePackage BuildSyntheticV2Package()
    {
        var manifest = new AkmtManifest
        {
            Id = "synthetic-v2",
            Name = "测试V2通行证",
            EnglishName = "Test V2 Pass",
            Version = "2.0.0",
            Width = 255,
            Height = 491,
            ArtboardW = 153.071,
            ArtboardH = 294.803,
            Dpi = 600,
            ThicknessMm = 4f,
            Contour = "pass",
            SplitFrontLayers = true,
            SupportsBackground = true,
            SupportsDualBottomColors = true,
            SupportsBackBadgeTransform = true,
            SupportsFactionText = true,
            Promo = new AkmtPromoSpec
            {
                Layout = "side-by-side",
                GapPx = 1,
                MaskAsset = "assets/promo-mask.png",
                BaseAlpha = 41,
                BackBackgroundPassThrough = true
            },
            Layers =
            [
                new AkmtLayerSpec { Type = "background", Side = "front", Role = "character" },
                new AkmtLayerSpec { Type = "portrait", Side = "front", Role = "character" },
                new AkmtLayerSpec
                {
                    Type = "maskGradient", Side = "front", Role = "textColor", Src = "assets/mask.png",
                    Gradients =
                    [
                        new AkmtGradientRegionSpec { X = 0, Y = 0, W = 255, H = 370, X0 = 0, Y0 = 0, X1 = 0, Y1 = 370, Color0 = "colorBottom", Color1 = "colorTop" },
                        new AkmtGradientRegionSpec { X = 0, Y = 370, W = 255, H = 121, X0 = 0, Y0 = 370, X1 = 255, Y1 = 491, Color0 = "colorBottomLeft", Color1 = "colorBottomRight" }
                    ]
                },
                new AkmtLayerSpec
                {
                    Type = "inlineName", Side = "front", Role = "textWhite",
                    Bind = "englishName", DefaultText = "AMIYA", SubBind = "alterSubName",
                    Font = "BebasNeue-Bold.otf", Color = "#FFFFFF", X = 22, Y = 430, FontSize = 28, SubFontSize = 16,
                    TrackingEm = -0.02f, MaxWidthPx = 200, Uppercase = true, ScaleWithTextScale = true
                },
                new AkmtLayerSpec
                {
                    Type = "text", Side = "front", Role = "textWhite",
                    Bind = "badgeDataNo", DefaultText = "R001", Prefix = "ARKNIGHTS - ",
                    Font = "MiSansVF.ttf", Weight = 600, Color = "#FFFFFF", X = 22, Y = 455, FontSize = 10,
                    Uppercase = true, ScaleWithTextScale = false
                },
                new AkmtLayerSpec
                {
                    Type = "portrait", Side = "back", Role = "back", Mirrored = true,
                    TintGradient = new AkmtTintGradientSpec { X0 = 0, Y0 = 0, X1 = 0, Y1 = 491, Color0 = "colorBottom", Color1 = "colorTop" }
                },
                new AkmtLayerSpec
                {
                    Type = "image", Side = "back", Role = "back", Src = "assets/badge.png",
                    BackBadgeTransform = true, PivotX = 190, PivotY = 400
                }
            ]
        };

        byte[] maskPng = MakePng(255, 491, (x, y) => (x < 40 || y >= 420) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        byte[] badgePng = MakePng(255, 491, (x, y) => (x >= 160 && x < 220 && y >= 370 && y < 430) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        byte[] promoMask = MakePng(511, 491, (_, _) => ((byte)255, (byte)255, (byte)255, (byte)255));

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                s.Write(data, 0, data.Length);
            }
            Add("manifest.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest)));
            Add("assets/mask.png", maskPng);
            Add("assets/badge.png", badgePng);
            Add("assets/promo-mask.png", promoMask);
        }
        ms.Position = 0;
        return AkmtStore.LoadPackageStream(ms, "synthetic-v2.akmt");
    }


    [Theory]
    [InlineData("preset", "pass1", "pass1")]
    [InlineData("preset", "PASS2", "pass2")]
    [InlineData("preset", "endfield", "endfield")]
    [InlineData("preset", "elite", "elite")]
    [InlineData("preset", "as25", "as25")]
    [InlineData("preset", "skinpass", "skinpass")]
    [InlineData("preset", "ram", "ram")]
    [InlineData("preset", "card", "card")]
    [InlineData("preset", "badge", "badge")]
    [InlineData("preset", "nameplate", "nameplate")]
    [InlineData("preset", "floppy", "floppy")]
    [InlineData("preset", "hangtag", "hangtag")]
    [InlineData("preset", "unknown", "pass1")]
    [InlineData("custom", "pass1", null)]
    [InlineData("rect", "pass1", null)]
    public void StudioPresetScalesOuterAndHolesToCanvas(string mode, string presetId, string? expected)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(entry, new { schemaVersion = 1, meta = new { id = "probe" },
                canvas = new { width = 800, height = 1200, dpi = 300 }, cutline = new { mode, presetId } });
        stream.Position = 0;
        var def = AkmtStore.LoadPackageStream(stream, "probe.akmt").ToDefinition();
        Assert.Equal(expected, def.ContourId);
        var cut = TemplateContours.ForTemplate(def, false, 4);
        Assert.Equal((192f, 288f), (cut.ArtboardW, cut.ArtboardH));
        if (expected is null) { Assert.Empty(cut.Holes); return; }
        var original = TemplateContours.ForTemplate(expected, 1, 1);
        Assert.Equal(original.Holes.Length, cut.Holes.Length);
        Assert.Equal(original.Outer.Length, cut.Outer.Length);
        foreach (var (a, b) in original.Outer.Concat(original.Holes.SelectMany(h => h))
                     .Zip(cut.Outer.Concat(cut.Holes.SelectMany(h => h))))
        {
            Assert.InRange(MathF.Abs(a.X / original.ArtboardW - b.X / cut.ArtboardW), 0f, 1e-6f);
            Assert.InRange(MathF.Abs(a.Y / original.ArtboardH - b.Y / cut.ArtboardH), 0f, 1e-6f);
        }
        var mesh = ContourMeshBuilder.Build(cut, 4, def.UsesStudioPreset);
        Assert.True(mesh.CapVertexCount > 0);
        var z = mesh.EdgeVertices.Where((_, i) => i % ContourMeshBuilder.FloatsPerVertex == 2).ToArray();
        Assert.Equal(-2.16f, z.Min(), 5);
        Assert.Equal(2.16f, z.Max(), 5);
    }

    [Fact]
    public void StudioCameraAndSoftwareMeshPreservePassHolesAndDualLayout()
    {
        var shadow = AcrylicFraming.ProjectShadow(new(-1, 1, 2), -10);
        Assert.Equal(new System.Numerics.Vector3(4, -4, -10),
            System.Numerics.Vector3.Transform(new System.Numerics.Vector3(0, 0, -2), shadow));
        Assert.Equal(new System.Numerics.Vector3(6, -6, -10),
            System.Numerics.Vector3.Transform(new System.Numerics.Vector3(0, 0, 2), shadow));
        const string id = "ext:probe";
        Assert.Equal(2048, AcrylicFraming.ExportSize);
        CameraPreset View(AcrylicLayoutMode mode, string preset)
        {
            var (yaw, pitch, distance) = AcrylicFraming.Preset(id, mode, preset);
            return AcrylicFraming.Camera(yaw, pitch, distance, 0, 0);
        }
        var hero = View(AcrylicLayoutMode.Dual, "hero");
        Assert.Equal(32f, hero.VerticalFovDegrees);
        Assert.Equal(20.9174f, hero.Eye.X, 3);
        Assert.Equal(9.6f, hero.Eye.Y, 3);
        Assert.Equal(239.0867f, hero.Eye.Z, 3);
        var edge = View(AcrylicLayoutMode.Front, "edge");
        Assert.Equal(109.2f, edge.Eye.X, 3);
        Assert.Equal(29.4f, edge.Eye.Y, 3);
        Assert.Equal(176.4f, edge.Eye.Z, 3);
        var mesh = ContourMeshBuilder.Build(TemplateContours.Pass, 4, studioBevel: true);
        RgbaBuffer Render(AcrylicLayoutMode mode)
        {
            var camera = View(mode, "flat");
            var scene = new AcrylicSceneSnapshot(mesh.WidthMm, mesh.HeightMm, 4, [], camera)
            {
                Mesh = mesh, Cards = AcrylicFraming.Cards(id, mode, 0, 0)
            };
            return new AcrylicSoftwareRenderer().Render(scene, 512, 512);
        }
        static byte Alpha(RgbaBuffer b, int x, int y) => b.Pixels[(y * b.Width + x) * 4 + 3];
        foreach (var mode in new[] { AcrylicLayoutMode.Front, AcrylicLayoutMode.Back })
        {
            Assert.Equal(210f, View(mode, "flat").Eye.Z);
            var single = Render(mode);
            foreach (int x in new[] { 166, 256, 346 })
            {
                Assert.Equal(0, Alpha(single, x, 58));
                Assert.True(Alpha(single, x, 85) > 0);
            }
        }
        var dual = Render(AcrylicLayoutMode.Dual);
        Assert.True(Alpha(dual, 154, 256) > 0 && Alpha(dual, 358, 256) > 0);
        Assert.Equal(0, Alpha(dual, 256, 256));
    }

    [Fact]
    public void StudioArchiveUsesDeclaredFontAliasAndClampsVariableAxes()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "meta": { "id": "font-test", "name": "Embedded font" },
              "canvas": { "width": 320, "height": 140, "dpi": 600 },
              "fields": [
                { "id": "name", "defaultValue": "AMIYA", "defaultFont": "Portable Alias" },
                { "id": "paint", "defaultValue": "#3CA1ED" }
              ],
              "fonts": [
                { "family": "Portable Alias", "asset": "variable.otf", "weight": "350 550", "stretch": "50% 115%" }
              ],
              "sides": { "front": [{
                "type": "text", "bounds": { "x": 8, "y": 12, "w": 304, "h": 100 },
                "textFieldId": "name", "colorFieldId": "paint", "fontFamily": "Layer font",
                "fontSizePx": 72, "fontWeight": 700, "fontStretch": "ultra-condensed"
              }] }
            }
            """;
        byte[] misans = File.ReadAllBytes(Path.Combine(AssetsRoot, "fonts", "MiSansVF.ttf"));
        byte[] other = File.ReadAllBytes(Path.Combine(AssetsRoot, "fonts", "BebasNeue-Bold.otf"));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] bytes)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(bytes);
            }
            Add("manifest.json", Encoding.UTF8.GetBytes(json));
            Add("fonts/variable.otf", misans);
            Add("fonts/Portable Alias.otf", other);
        }
        stream.Position = 0;
        var pkg = AkmtStore.LoadPackageStream(stream, "variable.akmt");
        var layer = Assert.Single(pkg.Manifest.Layers);
        Assert.Equal("AMIYA", layer.DefaultText);
        Assert.Equal("#3CA1ED", layer.Color);
        Assert.Equal("Portable Alias", layer.Font);
        Assert.Equal(50f, layer.WidthAxis);
        var face = Assert.Single(pkg.Manifest.Fonts);
        Assert.Equal("350 550", face.Weight);
        Assert.Equal("50% 115%", face.Stretch);

        using var service = new RenderService();
        var doc = new DocumentSnapshot(pkg.ToDefinition().TemplateId);
        var actual = service.Render(doc, AssetsRoot, pkg).Preview;
        Assert.Contains(actual.Pixels.Where((_, i) => i % 4 == 3), alpha => alpha != 0);
        RgbaBuffer WithLayer(AkmtLayerSpec spec, AkmtFontSpec font) =>
            service.Render(doc, AssetsRoot, pkg with { Manifest = pkg.Manifest with { Layers = [spec], Fonts = [font] } }).Preview;
        Assert.True(actual.Pixels.AsSpan().SequenceEqual(WithLayer(layer with { Weight = 550f }, face).Pixels));
        Assert.False(actual.Pixels.AsSpan().SequenceEqual(WithLayer(layer with { Weight = 350f }, face).Pixels));
        Assert.False(actual.Pixels.AsSpan().SequenceEqual(WithLayer(layer, face with { Asset = "Portable Alias.otf" }).Pixels));
    }

    [Fact]
    public void AkmtV2RendersSplitFiveLayersMaskGradientMirroredBackSilhouettePromoAndPassContour()
    {
        var pkg = BuildSyntheticV2Package();
        var def = pkg.ToDefinition();
        Assert.Equal("pass", def.ContourId);
        Assert.Equal("Test V2 Pass", def.EnglishName);
        Assert.Equal(TemplateContours.Pass, TemplateContours.ForTemplate(def.Id, (float)def.ArtboardW, (float)def.ArtboardH, true, 4f, def.ContourId));

        byte[] portrait = MakePng(120, 200, (x, _) => x < 60 ? ((byte)220, (byte)40, (byte)40, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        byte[] bg = MakePng(120, 200, (_, _) => ((byte)30, (byte)60, (byte)200, (byte)255));

        var doc = new DocumentSnapshot(def.TemplateId)
        {
            EnglishName = "KALTSIT",
            AlterSubName = "MON3TR",
            BadgeDataNo = "A099",
            ColorTop = "#dce16a",
            ColorBottom = "#5b9028",
            As25BottomColorLeft = "#ff2040",
            As25BottomColorRight = "#1040ff",
            PortraitAsset = ImmutableMediaBytes.FromCopy(portrait),
            BackgroundAsset = ImmutableMediaBytes.FromCopy(bg),
            Pass2BgOpacity = 0.7f,
            PromoBgColor = "#202020"
        };

        using var service = new RenderService();
        var result = service.Render(doc, AssetsRoot, pkg);

        // 5-layer print PSD matching built-in pass templates
        Assert.Equal(["背面白墨", "背面", "人物层", "文字层-彩", "文字层-白"], result.Layers.Select(l => l.Name));
        Assert.NotNull(result.BackPreview);
        Assert.NotEmpty(result.StageLogos);
        Assert.True(result.StageLogos[0].Bounds.OnBackCard);

        // Verify bottom gradient region of TextColor uses As25BottomColorLeft/Right (red left -> blue right)
        var colorLayer = result.Layers.Single(l => l.Role == LayerRole.TextColor).Buffer;
        int leftIdx = (460 * colorLayer.Width + 10) * 4;
        int rightIdx = (460 * colorLayer.Width + 245) * 4;
        Assert.True(colorLayer.Pixels[leftIdx] > colorLayer.Pixels[leftIdx + 2] + 80, "Bottom-left should be reddish");
        Assert.True(colorLayer.Pixels[rightIdx + 2] > colorLayer.Pixels[rightIdx] + 80, "Bottom-right should be bluish");

        // Verify PSD round-trip
        using var psdStream = new MemoryStream();
        PsdWriter.Write(psdStream, result.Preview, result.Layers, result.Template.Dpi);
        psdStream.Position = 0;
        var psdInfo = PsdInspector.Read(psdStream);
        Assert.Equal(5, psdInfo.Layers.Count);
        Assert.Equal(600d, psdInfo.HorizontalPpi);

        // Verify Promo sheet & PreviewSandwich
        var promo = service.RenderPromo(doc, result, AssetsRoot, pkg);
        Assert.Equal(511, promo.Width);
        Assert.Equal(491, promo.Height);

        var sandwich = service.RenderPreviewSandwich(doc, AssetsRoot, externalPackage: pkg);
        Assert.True(sandwich.Underlay.Width > 0 && sandwich.Overlay.Width > 0);
    }

    [Fact]
    public void LayeredPassKeepsPortraitAndBackgroundCenteredAcrossRenderDragAndCutout()
    {
        var pkg = BuildSyntheticV2Package();
        var def = pkg.ToDefinition();
        var doc = new DocumentSnapshot(def.TemplateId)
        {
            PortraitAsset = ImmutableMediaBytes.FromCopy(MakePng(120, 200, (x, _) =>
                x < 60 ? ((byte)255, (byte)0, (byte)0, (byte)255) : default)),
            BackgroundAsset = ImmutableMediaBytes.FromCopy(MakePng(120, 200, (_, _) => (0, 0, 255, 255)))
        };
        using var service = new RenderService();
        var character = service.Render(doc, AssetsRoot, pkg).Layers.Single(l => l.Role == LayerRole.Character).Buffer;
        // The legacy 88%-height bottom anchor leaves this row empty.
        Assert.Equal(255, character.Pixels[(10 * def.Width + 40) * 4]);
        Assert.Equal(255, character.Pixels[(10 * def.Width + 210) * 4 + 2]);

        var expected = PortraitPlacement.ComputeRect("pass2", def.Width, def.Height, 120, 200, 1.05f, 35, -20);
        foreach (var placement in new[]
        {
            StageElementPlacement.FrontPortrait(def),
            service.RenderPreviewSandwich(doc, AssetsRoot, externalPackage: pkg).Placement,
            service.RenderCutoutReference(doc, AssetsRoot, null, pkg).Placement
        })
        {
            Assert.Equal(def.Id, placement.TemplateId);
            var rect = placement.ComputeRect(120, 200, 1.05f, 35, -20);
            Assert.Equal(expected.X, rect.X, 3);
            Assert.Equal(expected.Y, rect.Y, 3);
            Assert.Equal(expected.W, rect.W, 3);
            Assert.Equal(expected.H, rect.H, 3);
        }

        foreach (var other in new[] { pkg.Manifest with { SplitFrontLayers = false },
                     pkg.Manifest with { SupportsBackground = false }, pkg.Manifest with { Contour = null } })
        {
            var legacy = (pkg with { Manifest = other }).ToDefinition();
            Assert.Equal(PortraitPlacement.ComputeRect(def.Id, def.Width, def.Height, 120, 200, 1, 0, 0),
                StageElementPlacement.FrontPortrait(legacy).ComputeRect(120, 200, 1, 0, 0));
        }
    }

#if EDITION_FULL
    // Exercise the real exporter from this checkout, independent of any local release archive.
    private static async Task<AkmtTemplatePackage> ExportAs25FixtureAsync(
        [System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));
        string script = Path.Combine(root, "scripts", "export-as25-akmt.ps1");
        string fixture = Path.Combine(root, "obj", "test-fixtures", Guid.NewGuid().ToString("N"), "pass-as25.akmt");
        var start = new System.Diagnostics.ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root,
            RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-File", script, "-OutputPath", fixture }
        };
        using var process = System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException("PowerShell 7 is required for the Full export fixture.");
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0 && File.Exists(fixture), $"AS25 fixture export failed: {error}");
        return AkmtStore.LoadPackageFile(fixture);
    }

    [Fact]
    public async Task ExportedAs25AkmtMatchesBuiltInAs25PixelForPixelAcrossLayersAndPromo()
    {
        var pkg = await ExportAs25FixtureAsync();
        byte[] portrait = MakePng(320, 480, (x, y) => x < 180 ? ((byte)230, (byte)(y * 255 / 480), (byte)90, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        byte[] bg = MakePng(320, 480, (x, _) => ((byte)40, (byte)(x * 200 / 320), (byte)180, (byte)255));

        var baseDoc = new DocumentSnapshot(TemplateId.As25)
        {
            EnglishName = "AMIYA",
            AlterSubName = "MEDIC",
            BadgeDataNo = "R025",
            FactionText = "RHODES ISLAND",
            ColorTop = "#e2c84f",
            ColorBottom = "#3c6e21",
            As25BottomColorLeft = "#ff4466",
            As25BottomColorRight = "#2255cc",
            PortraitAsset = ImmutableMediaBytes.FromCopy(portrait),
            BackgroundAsset = ImmutableMediaBytes.FromCopy(bg),
            PortraitScale = 1.05f,
            PortraitX = 35f,
            PortraitY = -20f,
            BackTextScale = 1.1f,
            BackTextX = -15f,
            BackTextY = 12f,
            LogoScale = 0.95f,
            LogoX = 8f,
            LogoY = -6f,
            PromoBgColor = "#da1732",
            Pass2BgOpacity = 0.65f
        };

        using var service = new RenderService();
        var builtin = service.Render(baseDoc, AssetsRoot);
        var extDoc = baseDoc with { TemplateId = pkg.ToDefinition().TemplateId };
        var external = service.Render(extDoc, AssetsRoot, pkg);

        Assert.Equal(builtin.Layers.Select(l => l.Name), external.Layers.Select(l => l.Name));
        Assert.Equal(builtin.Preview.Width, external.Preview.Width);
        Assert.Equal(builtin.Preview.Height, external.Preview.Height);

        static double MeanAbsDiff(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            long sum = 0;
            for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
            return sum / (double)a.Length;
        }

        double frontMad = MeanAbsDiff(builtin.Preview.Pixels, external.Preview.Pixels);
        double backMad = MeanAbsDiff(builtin.BackPreview!.Pixels, external.BackPreview!.Pixels);
        Assert.True(frontMad < 0.05, $"Front preview diverged from built-in as25 (MAD={frontMad:F9})");
        Assert.True(backMad < 0.05, $"Back preview diverged from built-in as25 (MAD={backMad:F9})");
        for (int i = 0; i < builtin.Layers.Count; i++)
        {
            double mad = MeanAbsDiff(builtin.Layers[i].Buffer.Pixels, external.Layers[i].Buffer.Pixels);
            Assert.True(mad < 0.05, $"Layer '{builtin.Layers[i].Name}' diverged (MAD={mad:F4})");
        }

        var builtinPromo = service.RenderPromo(baseDoc, builtin, AssetsRoot);
        var externalPromo = service.RenderPromo(extDoc, external, AssetsRoot, pkg);
        Assert.Equal(builtinPromo.Width, externalPromo.Width);
        Assert.Equal(builtinPromo.Height, externalPromo.Height);
        double promoMad = MeanAbsDiff(builtinPromo.Pixels, externalPromo.Pixels);
        Assert.True(promoMad < 0.05, $"Promo sheet diverged from built-in as25 (MAD={promoMad:F9})");

        // Stage logo bounds (back 25-AS badge) match built-in as25
        Assert.Equal(builtin.StageLogos.Count, external.StageLogos.Count);
        Assert.Single(external.StageLogos);
        Assert.Equal(builtin.StageLogos[0].Bounds.OnBackCard, external.StageLogos[0].Bounds.OnBackCard);
        Assert.Equal(builtin.StageLogos[0].PivotX, external.StageLogos[0].PivotX, 1);
        Assert.Equal(builtin.StageLogos[0].PivotY, external.StageLogos[0].PivotY, 1);
        Assert.Equal(builtin.StageLogos[0].Bounds.Width, external.StageLogos[0].Bounds.Width, 1);
        Assert.Equal(builtin.StageLogos[0].Bounds.Height, external.StageLogos[0].Bounds.Height, 1);
    }
#endif
}
