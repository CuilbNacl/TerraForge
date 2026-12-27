using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Merch.Core;
using Merch.Psd;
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

#if EDITION_FULL
    [Fact]
    public void ExportedAs25AkmtMatchesBuiltInAs25PixelForPixelAcrossLayersAndPromo()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string akmtPath = Path.Combine(repoRoot, "release_package", "pass-as25.akmt");
        if (!File.Exists(akmtPath))
            return; // Only runs when pass-as25.akmt has been generated

        var pkg = AkmtStore.LoadPackageFile(akmtPath);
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

        Assert.True(MeanAbsDiff(builtin.Preview.Pixels, external.Preview.Pixels) < 0.05, "Front preview diverged from built-in as25");
        Assert.True(MeanAbsDiff(builtin.BackPreview!.Pixels, external.BackPreview!.Pixels) < 0.05, "Back preview diverged from built-in as25");
        for (int i = 0; i < builtin.Layers.Count; i++)
        {
            double mad = MeanAbsDiff(builtin.Layers[i].Buffer.Pixels, external.Layers[i].Buffer.Pixels);
            Assert.True(mad < 0.05, $"Layer '{builtin.Layers[i].Name}' diverged (MAD={mad:F4})");
        }

        var builtinPromo = service.RenderPromo(baseDoc, builtin, AssetsRoot);
        var externalPromo = service.RenderPromo(extDoc, external, AssetsRoot, pkg);
        Assert.Equal(builtinPromo.Width, externalPromo.Width);
        Assert.Equal(builtinPromo.Height, externalPromo.Height);
        Assert.True(MeanAbsDiff(builtinPromo.Pixels, externalPromo.Pixels) < 0.05, "Promo sheet diverged from built-in as25");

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
