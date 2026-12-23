using Merch.Core;
using Merch.Rendering;
using Merch.Rendering.Templates.Akmt;
using Xunit;

namespace Merch.Tests;

public sealed class V16ParityTests
{
    private static string AssetsRoot => Path.Combine(AppContext.BaseDirectory, "assets");

    [Fact]
    public void AkmtRendererSupportsMaxWidthAutoShrinkAndAutoRule()
    {
        var manifest = new AkmtManifest
        {
            Id = "autofit-test",
            Name = "AutoFit",
            Width = 600,
            Height = 200,
            Dpi = 300,
            Layers =
            [
                new AkmtLayerSpec
                {
                    Type = "text", Side = "front", Bind = "englishName", Font = "Gilroy-ExtraBold.otf",
                    Color = "#FFFFFF", X = 40, Y = 100, FontSize = 90, MaxWidthPx = 220, Uppercase = true,
                    AutoRule = new AkmtAutoRuleSpec { Enabled = true, Position = "bottom", GapPx = 10, ThicknessPx = 6, Color = "#FF0000" }
                }
            ]
        };
        var pkg = new AkmtTemplatePackage("ext:autofit-test", "mem.akmt", false, manifest, new Dictionary<string, byte[]>());
        using var service = new RenderService();
        var res = service.Render(new DocumentSnapshot(new TemplateId(pkg.Id)) { EnglishName = "very long operator codename" }, AssetsRoot, pkg);

        // Text must not overflow past x = 40 + 220 + small AA margin (275).
        int leak = 0;
        for (int y = 0; y < 105; y++)
            for (int x = 285; x < 600; x++)
                if (res.Preview.Pixels[(y * 600 + x) * 4 + 3] > 0)
                    leak++;
        Assert.Equal(0, leak);

        // Red autoRule must be drawn below the text baseline (y = 110..115).
        int redRulePx = 0;
        for (int y = 108; y < 120; y++)
            for (int x = 40; x < 270; x++)
            {
                int i = (y * 600 + x) * 4;
                if (res.Preview.Pixels[i] > 200 && res.Preview.Pixels[i + 1] < 40 && res.Preview.Pixels[i + 3] > 200)
                    redRulePx++;
            }
        Assert.True(redRulePx > 100);
    }

    [Fact]
    public void CustomLibraryStorePersistsFactionsBranchesAndRegions()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"akmt-lib-{Guid.NewGuid():N}");
        try
        {
            var store = new CustomLibraryStore();
            store.Load(dir);
            var fac = store.AddFaction("TestFaction", [1, 2, 3, 4], 64, 64, ".png");
            store.AddSubClass("MEDIC", "MY MEDIC", "测试分支");
            store.AddRegion("TERRA", "泰拉");

            var reloaded = new CustomLibraryStore();
            reloaded.Load(dir);
            Assert.Contains(reloaded.Data.Factions, f => f.Id == fac.Id && f.Label == "TestFaction");
            Assert.Equal([1, 2, 3, 4], reloaded.TryReadFactionBytes(fac.Id));
            Assert.Contains(reloaded.Data.Regions, r => r.Value == "TERRA");
            Assert.True(reloaded.RemoveFaction(fac.Id));
            Assert.True(reloaded.RemoveSubClass("MEDIC", "MY MEDIC"));
            Assert.True(reloaded.RemoveRegion("TERRA"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CustomLibraryStorePreservesCorruptJsonAndHandlesNullCollections()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"akmt-lib-corrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string jsonPath = Path.Combine(dir, "custom-library.json");
            File.WriteAllText(jsonPath, "{invalid json");
            var store = new CustomLibraryStore();
            store.Load(dir);
            Assert.NotNull(store.LastError);
            Assert.Equal("{invalid json", File.ReadAllText(jsonPath));
            store.AddRegion("R1", "Region1");
            Assert.Contains(Directory.GetFiles(dir, "*.bak"), _ => true);

            File.WriteAllText(jsonPath, """{"Factions":null,"Regions":null,"SubClasses":{"GUARD":null}}""");
            var nullSafe = new CustomLibraryStore();
            nullSafe.Load(dir);
            Assert.Empty(nullSafe.Data.Factions);
            Assert.Empty(nullSafe.Data.Regions);
            Assert.Empty(nullSafe.Data.SubClasses["GUARD"]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AkmtStoreLoadsV16ManifestFormatAndRendersStackedPromo()
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var e = zip.CreateEntry("manifest.json");
            using var s = e.Open();
            s.Write(System.Text.Encoding.UTF8.GetBytes("""
            {
              "schemaVersion": 1,
              "meta": { "id": "legacy-v16", "name": "Legacy V16", "version": "1.0.0" },
              "canvas": { "width": 200, "height": 120, "dpi": 300, "thicknessMm": 2 },
              "sides": {
                "front": [
                  { "type": "rect", "bounds": { "x": 0, "y": 0, "w": 200, "h": 120 }, "fixedColor": "#159ECF" },
                  { "type": "rect", "visible": false, "bounds": { "x": 0, "y": 0, "w": 200, "h": 120 }, "fixedColor": "#FF0000" },
                  { "type": "text", "textFieldId": "englishName", "fontWeight": "bold", "bounds": { "x": 10, "y": 10, "w": 180, "h": 60 } }
                ],
                "back": [{ "type": "rect", "bounds": { "x": 0, "y": 0, "w": 200, "h": 120 }, "fixedColor": "#222222" }]
              },
              "outputs": { "promo": { "layout": "stacked", "gapPx": 300 } }
            }
            """));
        }
        ms.Position = 0;
        var pkg = AkmtStore.LoadPackageStream(ms, "legacy.akmt");
        Assert.Equal("ext:legacy-v16", pkg.Id);
        Assert.Equal(300, pkg.ToDefinition().Dpi);
        Assert.Equal(3, pkg.Manifest.Layers.Count); // 2 front + 1 back (hidden rect skipped!)
        using var service = new RenderService();
        var doc = new DocumentSnapshot(new TemplateId(pkg.Id));
        var res = service.Render(doc, AssetsRoot, pkg);
        var promo = service.RenderPromo(doc, res, AssetsRoot, pkg);
        Assert.Equal(200, promo.Width);
        Assert.Equal(540, promo.Height); // 120 + 120 + 300 gap
    }

    [Fact]
    public void PromoRendererProducesExpectedDimensionsForEditionTemplates()
    {
        var catalog = TemplateCatalog.Load(AssetsRoot);
        using var service = new RenderService();
        foreach (var t in catalog.Templates)
        {
            var doc = new DocumentSnapshot(t.TemplateId);
            var rendered = service.Render(doc, AssetsRoot);
            var promo = service.RenderPromo(doc, rendered, AssetsRoot);
            var (expectedW, expectedH) = t.Id switch
            {
                "ram" => (2409, 2929),
                "card" => (1983, 2551),
                "badge" => (2740, 2150),
                "nameplate" => (2117, 2740),
                "floppy" => (4441, 2315),
                "hangtag" => (4205, 2457),
                _ => (2551, 2457)
            };
            Assert.Equal(expectedW, promo.Width);
            Assert.Equal(expectedH, promo.Height);
        }
    }

#if EDITION_FULL
    [Fact]
    public void HangtagAutoFitsOverlongFieldsInsideRightMargin()
    {
        using var service = new RenderService();
        var doc = new DocumentSnapshot(new TemplateId("hangtag"))
        {
            ChineseName = "这是一个非常非常非常非常非常长的干员名称",
            HangtagSkinName = "这是一个超长测试时装名称标题用来验证自动缩放",
            HangtagBrand = "SUPER LONG BRAND NAME HERE",
            HangtagTheme = "SUPER LONG THEME LINE ONE\nSECOND LINE",
            HangtagKeywords = "EXTREMELY LONG KEYWORDS LIST"
        };
        var res = service.Render(doc, AssetsRoot);
        Assert.Equal(2102, res.Preview.Width);
        Assert.Equal(2457, res.Preview.Height);
        // Bottom-right text zone outside 1939..2102 margin (y=2000..2200) must stay clear of overflow text.
        int overflow = 0;
        for (int y = 2000; y < 2220; y++)
            for (int x = 1970; x < 2095; x++)
            {
                int i = (y * 2102 + x) * 4;
                if (res.Preview.Pixels[i] > 240 && res.Preview.Pixels[i + 1] > 240 && res.Preview.Pixels[i + 2] > 240 && res.Preview.Pixels[i + 3] > 200)
                    overflow++;
            }
        Assert.Equal(0, overflow);
    }

    [Fact]
    public void BadgeBackClassIconMatchesBadgeInkColor()
    {
        using var service = new RenderService();
        // Default black ink
        var blackDoc = new DocumentSnapshot(new TemplateId("badge")) { BadgeInkColor = "#000000" };
        var blackRes = service.Render(blackDoc, AssetsRoot);
        var blackBack = blackRes.BackPreview!;
        // White ink
        var whiteDoc = new DocumentSnapshot(new TemplateId("badge")) { BadgeInkColor = "#ffffff" };
        var whiteRes = service.Render(whiteDoc, AssetsRoot);
        var whiteBack = whiteRes.BackPreview!;

        // Icon box sits at (155.5..250.65, 1383.2..1478.2) on 1370x2150.
        // Sample solid frame pixels near the inner left edge of the icon square (159, 1400).
        int idx = (1400 * blackBack.Width + 159) * 4;
        Assert.True(blackBack.Pixels[idx] < 20 && blackBack.Pixels[idx + 1] < 20 && blackBack.Pixels[idx + 2] < 20,
            $"Expected black badge icon frame, got RGB({blackBack.Pixels[idx]},{blackBack.Pixels[idx + 1]},{blackBack.Pixels[idx + 2]})");
        Assert.True(whiteBack.Pixels[idx] > 235 && whiteBack.Pixels[idx + 1] > 235 && whiteBack.Pixels[idx + 2] > 235,
            $"Expected white badge icon frame, got RGB({whiteBack.Pixels[idx]},{whiteBack.Pixels[idx + 1]},{whiteBack.Pixels[idx + 2]})");
    }
#endif

    [Fact]
    public void AlphaLevelsDefaultsMatchPerTemplatePolicy()
    {
        string[] enabled = ["ram", "pass1", "floppy", "nameplate"];
        string[] disabled = ["pass2", "elite", "as25", "badge", "card", "endfield", "hangtag", "skinpass"];
        foreach (string id in enabled)
            Assert.True(new DocumentSnapshot(new TemplateId(id)).PortraitAlphaLevelsEnabled, $"{id} should default alpha levels ON");
        foreach (string id in disabled)
            Assert.False(new DocumentSnapshot(new TemplateId(id)).PortraitAlphaLevelsEnabled, $"{id} should default alpha levels OFF");
    }

    [Fact]
    public void BarcodeTextChangesRenderedPixelsAcrossBarcodeTemplates()
    {
        using var service = new RenderService();
#if EDITION_FULL
        string[] ids = ["ram", "pass1", "pass2", "elite", "card", "skinpass"];
#else
        string[] ids = ["ram", "pass1", "pass2", "elite"];
#endif
        foreach (string id in ids)
        {
            var a = new DocumentSnapshot(new TemplateId(id)) { BarcodeSyncEnglish = false, BarcodeText = "ALPHA12" };
            var b = new DocumentSnapshot(new TemplateId(id)) { BarcodeSyncEnglish = false, BarcodeText = "BRAVO34" };
            var ra = service.Render(a, AssetsRoot);
            var rb = service.Render(b, AssetsRoot);
            int diff = 0;
            var pa = ra.Preview.Pixels;
            var pb = rb.Preview.Pixels;
            for (int i = 0; i < pa.Length; i += 4)
            {
                if (pa[i] != pb[i] || pa[i + 1] != pb[i + 1] || pa[i + 2] != pb[i + 2] || pa[i + 3] != pb[i + 3])
                    diff++;
            }
            Assert.True(diff > 500, $"Template '{id}' preview did not visibly change when BarcodeText changed (diff={diff}).");
        }
    }

    [Fact]
    public void Pass1AndPass2DefaultToYellowGreenPalette()
    {
        foreach (string id in new[] { "pass1", "pass2", "elite" })
        {
            var doc = new DocumentSnapshot(new TemplateId(id));
            Assert.Equal("#6e9d41", doc.StripColorTop);
            Assert.Equal("#dce16a", doc.StripColorMid);
            Assert.Equal("#ffff37", doc.StripColorBottom);
            Assert.Equal("#6e9d41", doc.GradColorBottom);
        }
    }

    [Fact]
    public void Pass1TextGhostExcludesDiagonalGradient()
    {
        using var service = new RenderService();
        var doc = new DocumentSnapshot(new TemplateId("pass1")) { GradOpacity = 0.9f };
        var res = service.Render(doc, AssetsRoot);
        var sandwich = AcrylicTexturePrep.Prepare(res, maxTextureEdge: 1536, thicknessMm: 4f);
        var ghost = sandwich.TextGhost;
        // Sample an empty bottom-right background region inside the pass1 diagonal gradient
        // (well below "STAFF" and left of bottom-right copyright logo — zero text/lines!).
        int x = (int)(ghost.Width * 0.72);
        int y = (int)(ghost.Height * 0.80);
        int idx = (y * ghost.Width + x) * 4;
        Assert.Equal(0, ghost.Pixels[idx + 3]);
    }
}
