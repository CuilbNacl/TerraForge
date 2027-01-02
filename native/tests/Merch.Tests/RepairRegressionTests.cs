using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using SkiaSharp;
using Xunit;

namespace Merch.Tests;

public sealed class RepairRegressionTests
{
    [Theory]
    [InlineData(0, 0.5, 2)]
    [InlineData(90, 0.5, 2)]
    // At 45° the 200 × 50 rectangle spans 250 / √2 along each axis.
    [InlineData(45, 0.5656854249, 2.8284271247)]
    public void CanvasFitAndFillProjectOnCorrectAxes(double angle, double fit, double cover)
    {
        var image = new CanvasPlacement(0, 0, 200, 50, angle);
        Assert.Equal(fit, image.FitFactor(100, 100, false), 7);
        Assert.Equal(cover, image.FitFactor(100, 100, true), 7);
    }

    [Theory]
    [InlineData(false, false, 60, 95)]
    [InlineData(true, false, 60, -5)]
    [InlineData(false, true, 160, 95)]
    [InlineData(true, true, 160, -5)]
    public void CroppedCenterFollowsFlipsBeforeRotation(bool flipX, bool flipY, double cx, double cy)
    {
        var bounds = new StageTransformBounds(false, 10, -55, 200, 200, 2, .5f);
        var placement = CanvasPlacement.Visible(bounds, 90, new(.5, .5, 1, 1), flipX, flipY);
        Assert.Equal(cx, placement.X, 6);
        Assert.Equal(cy, placement.Y, 6);
        var (x, y) = placement.CenteredOffsets(bounds, 7, -11, 150, 50);
        Assert.Equal(150, placement.X + (x - 7) * 2, 6);
        Assert.Equal(50, placement.Y + (y + 11) * .5, 6);
    }

    [Fact]
    public void RotatedLandscapeProjectsFrameCornersForFill()
    {
        var image = new CanvasPlacement(0, 0, 500, 250, 30);
        var cover = image.FitFactor(400, 800, true);
        Assert.Equal((200 + 400 * Math.Sqrt(3)) / 250, cover, 7);
        Assert.Equal(400 / (250 * Math.Sqrt(3) + 125), image.FitFactor(400, 800, false), 7);
    }

    [Fact]
    public void CanvasPreferencesKeepOriginalWheelBehaviorForExistingUsers()
    {
        var defaults = System.Text.Json.JsonSerializer.Deserialize<CanvasPreferences>("{}")!;
        Assert.Equal(new CanvasPreferences(), defaults);
        Assert.False(defaults.WheelZoom || defaults.ReverseWheel || defaults.Navigator);
        var prefs = defaults with { WheelZoom = true, Navigator = true, QuickTools = false, Background = CanvasBackdrop.Grey };
        Assert.Equal(prefs, System.Text.Json.JsonSerializer.Deserialize<CanvasPreferences>(
            System.Text.Json.JsonSerializer.Serialize(prefs)));
    }

    [Theory]
    [InlineData(980, 520, 380)]
    [InlineData(1400, 900, 520)]
    [InlineData(1400, 220, 320)]
    [InlineData(1366, 414, 414)]
    [InlineData(1400, double.NaN, 368)]
    public void SidebarKeepsCanvasSpaceWithoutLosingPreferredWidth(int window, double saved, double expected)
    {
        var layout = new WorkspacePreferences(Width: saved);
        Assert.Equal(expected, layout.WidthFor(window));
        Assert.Equal(saved, layout.Width);
    }

    [Fact]
    public void WorkspaceVisibilityAndGroupsRoundTripWithoutPersistingFocusMode()
    {
        var defaults = System.Text.Json.JsonSerializer.Deserialize<WorkspacePreferences>("{}")!;
        Assert.Equal(368, defaults.Width);
        Assert.True(defaults.Visible(980, studio: false, focus: false));
        Assert.False(defaults.Visible(980, studio: true, focus: false));
        Assert.True(defaults.Visible(1400, studio: true, focus: false));
        var layout = defaults.WithVisibility(studio: true, visible: true).WithVisibility(studio: false, visible: false)
            with { Width = 498, Colors = false, Advanced = true };
        var json = System.Text.Json.JsonSerializer.Serialize(layout);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<WorkspacePreferences>(json)!;
        Assert.Equal(layout, loaded);
        Assert.False(loaded.Visible(1400, studio: false, focus: false));
        Assert.False(loaded.Visible(980, studio: true, focus: true));
        Assert.True(loaded.Visible(980, studio: true, focus: false));
        Assert.Equal(380, loaded.WidthFor(980));
        Assert.Equal(498, loaded.WidthFor(1400));
    }

    [Fact]
    public void LinkedPortraitAcceptsIdenticalRelocationButDetectsSameStampChanges()
    {
        string dir = MakeTempDir("source-token");
        var first = Path.Combine(dir, "a.png");
        var other = Path.Combine(dir, "b.png");
        File.WriteAllBytes(first, [1, 2, 3]);
        File.Copy(first, other);
        var token = PortraitSourceValidator.ProbeReadableFile(first, true).ContentToken;
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-1));
        using (var stream = PortraitSourceValidator.OpenVerified(other, token)) Assert.Equal(1, stream.ReadByte());
        var modified = File.GetLastWriteTimeUtc(other);
        File.WriteAllBytes(other, [1, 9, 3]);
        File.SetLastWriteTimeUtc(other, modified);
        var ex = Assert.Throws<PortraitSourceException>(() => PortraitSourceValidator.OpenVerified(other, token));
        Assert.Equal(PortraitSourceFailureReason.Modified, ex.Reason);
        Assert.Throws<IOException>(() => PairedExportWriter.GuardSource(Path.Combine(dir, ".", "a.png"), other, first));
        PairedExportWriter.GuardSource(Path.Combine(dir, "export.png"), first, other);
    }

    [Fact]
    public void CutoutAndCanvasKeepTheLastHundredEdits()
    {
        var studio = new CutoutHistory();
        var main = new CompositionHistory<string>();
        main.Reset("0");
        var page = new CutoutEditState([], 0, false, 0, new(1, 0, 0), [], PortraitMaskOperation.Add, -1, -1);
        for (int i = 1; i <= 130; i++)
        {
            studio.Push(page with { Feather = i - 1 });
            main.Record(i.ToString());
        }
        Assert.Equal(100, studio.Cursor);
        Assert.Equal(100, main.Cursor);
        Assert.Equal("30", main.Jump(0));
        for (int i = 129; i >= 30; i--)
            Assert.Equal((float)i, studio.Undo(page)!.Feather);
        Assert.Null(studio.Undo(page));
    }

    [Fact]
    public void DetailMaskMatchesDocumentRegionAndIgnoresHiddenPaths()
    {
        static MaskAnchor Point(float x, float y) => new(x, y, x, y, x, y);
        var box = new PortraitMaskShape(PortraitMaskOperation.Add, true,
            [Point(3, 4), Point(9, 4), Point(9, 10), Point(3, 10)]) { Locked = true };
        var hidden = box with { Hidden = true, Operation = PortraitMaskOperation.Subtract };
        var mask = new PortraitMask([box, hidden], false);
        using var full = CutoutRaster.BuildMask(16, 16, 1, 1, mask);
        using var tile = CutoutRaster.BuildMask(8, 8, 1, 1, mask, offsetX: -2, offsetY: -3);
        Assert.Equal(255, full.GetPixel(5, 7).Alpha);
        Assert.Equal(0, tile.GetPixel(0, 0).Alpha);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++) Assert.Equal(full.GetPixel(x+2, y+3), tile.GetPixel(x, y));
    }

    [Theory]
    [InlineData(200, 300)]
    [InlineData(2048, 1024)]
    public void ProjectRasterRequiresDecodablePixelsAndKeepsNaturalSize(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        new Random(18).NextBytes(pixels);
        using var encoded = new MemoryStream();
        PngExport.Write(encoded, new RgbaBuffer(width, height, pixels), 600);
        var complete = ImmutableMediaBytes.FromCopy(encoded.ToArray());
        var partial = ImmutableMediaBytes.FromCopy(encoded.GetBuffer().AsSpan(0, (int)encoded.Length / 2));
        using var header = SKCodec.Create(partial.OpenReadStream());
        Assert.Equal((width, height), (header.Info.Width, header.Info.Height));
        Assert.Equal((width, height), ProjectMediaValidator.ValidateRaster(complete));
        Assert.Throws<InvalidDataException>(() => ProjectMediaValidator.ValidateRaster(partial));
        var images = new Dictionary<string, ImmutableMediaBytes> { ["front"] = complete };
        ProjectMediaValidator.ValidateImages(images, width, height);
        Assert.Throws<InvalidDataException>(() => ProjectMediaValidator.ValidateImages(images, height, width));
        images["front"] = partial;
        Assert.Throws<InvalidDataException>(() => ProjectMediaValidator.ValidateImages(images, width, height));
    }

    [Fact]
    public void ProjectMediaChecksOtherSlotsAndDraftsWithoutRequiringAPortrait()
    {
        var images = new Dictionary<string, ImmutableMediaBytes>
        {
            ["front"] = ImmutableMediaBytes.Empty,
            ["logo-0"] = ImmutableMediaBytes.FromCopy("<svg xmlns='http://www.w3.org/2000/svg'/>"u8)
        };
        ProjectMediaValidator.ValidateImages(images, 0, 0);
        Assert.Throws<InvalidDataException>(() => ProjectMediaValidator.ValidateImages(images, 20, 20));
        var png = MakePng(128, 128, 20, 80, 140);
        foreach (var key in new[] { "bg-0", "back-1", "trial", "original", "preview" })
        {
            images[key] = ImmutableMediaBytes.FromCopy(png.AsSpan(0, png.Length / 2));
            Assert.Throws<InvalidDataException>(() => ProjectMediaValidator.ValidateImages(images, 0, 0));
            images[key] = ImmutableMediaBytes.FromCopy(png);
            ProjectMediaValidator.ValidateImages(images, 0, 0);
        }
    }

    [Fact]
    public void StaleProjectCannotReplaceAnotherEditorsChanges()
    {
        string file = Path.Combine(MakeTempDir("stale"), "work.tfproj");
        var assets = new Dictionary<string, ImmutableMediaBytes>();
        ProjectArchive.Save(file, 1, assets);
        var opened = ProjectArchive.LoadVersioned<int>(file);
        var current = ProjectArchive.SaveVersioned(file, 2, assets, opened.Revision);
        string saved = Sha256Hex(file);
        Assert.Throws<ProjectConflictException>(() => ProjectArchive.SaveVersioned(file, 3, assets, opened.Revision));
        Assert.Equal(saved, Sha256Hex(file));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
        ProjectArchive.SaveVersioned(file, 4, assets, current);
        Assert.Equal(4, ProjectArchive.Load<int>(file).Data);
    }

    [Fact]
    public void ProjectRevisionDetectsChangedMediaAndMissingFiles()
    {
        string file = Path.Combine(MakeTempDir("changed-media"), "media.tfproj");
        var assets = new Dictionary<string, ImmutableMediaBytes> { ["front"] = ImmutableMediaBytes.FromCopy([1]) };
        var first = ProjectArchive.SaveVersioned(file, 1, assets, null);
        assets["front"] = ImmutableMediaBytes.FromCopy([2]);
        var second = ProjectArchive.SaveVersioned(file, 1, assets, first);
        Assert.Throws<ProjectConflictException>(() => ProjectArchive.SaveVersioned(file, 1, assets, first));
        string moved = file + ".moved";
        File.Move(file, moved);
        Assert.Throws<ProjectConflictException>(() => ProjectArchive.SaveVersioned(file, 2, assets, second));
        Assert.False(File.Exists(file));
        Assert.Equal(second, ProjectArchive.LoadVersioned<int>(moved).Revision);
    }

    [Fact]
    public void ProjectRoundTripsDraftAndRejectsCorruptionWithoutLosingExistingSave()
    {
        string file = Path.Combine(MakeTempDir("project"), "draft.tfproj");
        var state = new CutoutEditState([], 1, true, 2, new(2, 3, 4), [new(1, 2, 3, 4, 5, 6)],
            PortraitMaskOperation.Add, -1, 0, new PortraitCrop(.1, .2, .9, .8));
        var image = ImmutableMediaBytes.FromCopy(new byte[] { 7, 3, 5 });
        ProjectArchive.Save(file, state, new Dictionary<string, ImmutableMediaBytes> { ["front"] = image });
        string saved = Sha256Hex(file);
        Assert.Throws<InvalidDataException>(() => ProjectArchive.Save(file, state,
            new Dictionary<string, ImmutableMediaBytes> { ["../front"] = image }));
        Assert.Equal(saved, Sha256Hex(file));
        var (data, assets) = ProjectArchive.Load<CutoutEditState>(file);
        Assert.Equal(state.Crop, data.Crop);
        Assert.Equal(state.Draft.Single(), data.Draft.Single());
        Assert.Equal(image.ToArray(), assets["front"].ToArray());
        using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Update))
        using (var stream = zip.GetEntry("front")!.Open()) stream.WriteByte(0);
        Assert.Throws<InvalidDataException>(() => ProjectArchive.Load<CutoutEditState>(file));
    }

    [Fact]
    public void ScaleSnapKeepsExactAlignmentAndRejectsUnavailableAxes()
    {
        var exact = CanvasSnapSettings.Scale(1, .1, 5, 100, 100, 1, 1, new(0, 100), new(3, 103));
        Assert.Equal(1, exact.Factor);
        Assert.Equal(100, exact.Vertical);
        Assert.Null(exact.Horizontal);
        var limited = CanvasSnapSettings.Scale(1, .1, 1, 100, 100, 1, 1, new(2, 102), new(-4, 96));
        Assert.Equal(.96, limited.Factor);
        Assert.Null(limited.Vertical);
        Assert.Equal(96, limited.Horizontal);
        var flat = CanvasSnapSettings.Scale(1, .1, 5, 0, 100, 1, 1, new(0, 0), default);
        Assert.Null(flat.Vertical);
        Assert.Equal(1, flat.Factor);
    }

    [Fact]
    public void SnapUsesVisibleTargetsOnlyAndIsIndependentOfViewportZoom()
    {
        var settings = new CanvasSnapSettings();
        var guides = System.Collections.Immutable.ImmutableList.Create(new CanvasGuide(true, 30), new CanvasGuide(false, 33));
        Assert.Equal(new SnapMatch(-4, 30), settings.Find(true, 200, 2, true, guides, false, 34));
        Assert.Null(settings.Find(true, 200, 2, true, guides, false, 34.01).Target);
        Assert.Null(settings.Find(true, 200, 1, false, guides, false, 34).Target);
        Assert.Null(settings.Find(true, 200, 1, true, guides, true, 30, 100, 200).Target);
        settings.Guides = false;
        Assert.Null(settings.Find(true, 200, 1, true, guides, false, 30).Target);
        Assert.Equal(new SnapMatch(1, 200), settings.Find(true, 200, 1, true, guides, false, 5, 102, 199));
        settings.Edges = false;
        Assert.Equal(new SnapMatch(-2, 100), settings.Find(true, 200, 1, true, guides, false, 5, 102, 199));
        settings.Center = false;
        Assert.Null(settings.Find(true, 200, 1, true, guides, false, 5, 102, 199).Target);
        settings.Enabled = false;
        settings.Center = true;
        Assert.Null(settings.Find(true, 200, 1, true, guides, false, 100).Target);
    }

    [Fact]
    public void GuideHistoryPreservesDraftAndDoesNotMutatePreviousPositions()
    {
        var a = new CutoutEditState([], 0, false, 0, new(1, 0, 0), [new(2, 3, 1, 3, 3, 3)], PortraitMaskOperation.Add, -1, 0);
        var b = a with { Guides = a.Guides.Add(new(true, 56)) };
        var c = b with { Guides = b.Guides.SetItem(0, new(true, 72)) };
        var history = new CutoutHistory();
        history.Push(a);
        history.Push(b);
        history.Push(c);
        var restored = history.Undo(c with { Guides = [] })!;
        Assert.Equal(72, restored.Guides.Single().Position);
        Assert.Same(a.Draft, restored.Draft);
        Assert.Equal(56, history.Undo(restored)!.Guides.Single().Position);
        Assert.Empty(history.Undo(b)!.Guides);
        Assert.Equal(b, history.Redo(a));
        Assert.Equal(c, history.Redo(b));
        Assert.Empty(history.Redo(c)!.Guides);
    }

    private static byte[] MakePng(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }
        using var ms = new MemoryStream();
        PngExport.Write(ms, new RgbaBuffer(w, h, pixels), 300);
        return ms.ToArray();
    }

    private static byte[] MakeMinimalPsd(int w, int h, params (string Name, RgbaBuffer Buf, bool Visible)[] layers)
    {
        var rendered = layers.Select((l, i) => new RenderedLayer(
            i == 0 ? LayerRole.Back : LayerRole.Character, l.Name, l.Buf)).ToArray();
        using var ms = new MemoryStream();
        PsdWriter.Write(ms, layers[^1].Buf, rendered, 600);
        return ms.ToArray();
    }

    private static string Sha256Hex(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string MakeTempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tf-reg-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(90, true, false)]
    [InlineData(-90, false, true)]
    public void SourceCropFollowsTransformWithoutMovingDocumentMask(int angle, bool flipH, bool flipV)
    {
        using var src = new SKBitmap(12, 10);
        src.Erase(SKColors.Transparent);
        for (int y = 2; y < 9; y++)
        for (int x = 1; x < 10; x++) src.SetPixel(x, y, new SKColor((byte)(x * 20), (byte)(y * 20), 120));
        Assert.Equal(new SKRectI(1, 2, 10, 9), CutoutRaster.TrimBounds(src, 0, true, true, true, true));
        using var expected = src.Copy();
        for (int y = 0; y < src.Height; y++)
        for (int x = 0; x < 5; x++) expected.SetPixel(x, y, SKColors.Transparent);
        MaskAnchor P(float x, float y) => new(x, y, x, y, x, y);
        var mask = new PortraitMask([new(PortraitMaskOperation.Add, true, [P(3, 4), P(17, 4), P(17, 12), P(3, 12)])], false);
        var placement = SKRect.Create(5, 3, 12, 10);
        var actual = CutoutRaster.Bake(src, 20, 20, placement, mask, null, angle, flipH, flipV,
            crop: PortraitCrop.FromPixels(5, 2, 10, 9, 12, 10));
        var reference = CutoutRaster.Bake(expected, 20, 20, placement, mask, null, angle, flipH, flipV);
        Assert.Equal(reference.Character.Pixels, actual.Character.Pixels);
        Assert.Equal(reference.Background!.Pixels, actual.Background!.Pixels);
        Assert.Contains((byte)255, actual.Character.Pixels);
        Assert.Equal((byte)255, src.GetPixel(3, 5).Alpha);
    }

    [Fact]
    public void CropAndPlacementSurviveConfigAndUndoWithoutReplacingSource()
    {
        var crop = PortraitCrop.FromPixels(17, 11, 230, 211, 320, 240);
        var doc = new DocumentSnapshot(new TemplateId("pass1"))
        {
            PortraitCrop = crop, PortraitCanvasAligned = true, PortraitScale = 4.5f, PortraitY = -41,
            PortraitRotationDeg = 37, PortraitFlipV = true
        };
        var config = System.Text.Json.JsonSerializer.Serialize(doc);
        var restored = System.Text.Json.JsonSerializer.Deserialize<DocumentSnapshot>(config)!;
        Assert.Equal(crop, restored.PortraitCrop);
        Assert.True(restored.PortraitCanvasAligned && restored.PortraitFlipV);
        Assert.Equal(4.5f, restored.PortraitScale);
        Assert.Equal(-41, restored.PortraitY);
        Assert.Equal(37, restored.PortraitRotationDeg);
        var before = new CutoutEditState([], 0, false, 0, new(4.5f, 0, -41), [], PortraitMaskOperation.Add, -1, -1);
        var history = new CutoutHistory();
        history.Push(before);
        var cropped = before with { Crop = crop };
        Assert.Equal(before, history.Undo(cropped));
        Assert.Equal(cropped, history.Redo(before));
        Assert.Null(PortraitCrop.FromPixels(0, 0, 320, 240, 320, 240));
        Assert.Throws<ArgumentOutOfRangeException>(() => PortraitCrop.FromPixels(10, 1, 10, 5, 20, 20));
        Assert.False(new PortraitCrop(0, -0.1, 1, 1).IsValid);
    }

    [Fact]
    public void CanvasHistoryGroupsInputDropsRedoOnBranchAndResetsAtSourceBoundary()
    {
        var h = new CompositionHistory<ImagePlacement>();
        var initial = new ImagePlacement();
        h.Reset(initial);
        var input = new object();
        h.Record(initial with { X = 1 }, input);
        var final = initial with { X = 123 };
        h.Record(final, input);
        h.Record(final);
        Assert.Equal(initial, h.Step(false));
        Assert.False(h.CanUndo);
        Assert.Equal(final, h.Step(true));
        Assert.Equal(initial, h.Step(false));
        h.Record(initial with { Scale = 3 });
        Assert.False(h.CanRedo);
        h.Reset(initial);
        Assert.False(h.CanRedo || h.CanUndo);
        for (int i = 1; i <= 105; i++) h.Record(initial with { X = i });
        for (int i = 0; i < 100; i++) Assert.NotNull(h.Step(false));
        Assert.False(h.CanUndo);
    }

    [Theory]
    [InlineData("ram")]
#if EDITION_FULL
    [InlineData("card")]
#endif
    public void TemplateRenderRestoresAllOriginalPixelsAfterRemovingCrop(string id)
    {
        var doc = new DocumentSnapshot(new TemplateId(id))
        {
            PortraitBytes = MakePng(40, 64, 201, 13, 230), PortraitRevision = 1,
            PortraitFlipH = true, PortraitRotationDeg = 16, PortraitScaleX = 0.83f
        };
        using var renderer = new RenderService();
        byte[] Preview(DocumentSnapshot snapshot) => renderer.RenderPreview(snapshot, CoreTests.Assets, maxPreviewEdge: 480).Preview.Pixels;
        var before = Preview(doc);
        var cropped = doc with { PortraitCrop = new PortraitCrop(0, 0, 0.5, 1) };
        Assert.False(before.AsSpan().SequenceEqual(Preview(cropped)));
        Assert.True(before.AsSpan().SequenceEqual(Preview(cropped with { PortraitCrop = null })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CutoutEscAndClearUndoBothOpenAndClosedPathsInOneStep(bool clearAll)
    {
        var first = new MaskAnchor(5, 6, 1, 2, 9, 10);
        var second = new MaskAnchor(17, 13, 14, 11, 20, 15);
        var shape = new PortraitMaskShape(PortraitMaskOperation.Add, true,
            [first, second, new(8, 24, 8, 24, 8, 24)]);
        var before = new CutoutEditState([shape], 1, true, 2.5f, new(1.3f, 54, -17),
            [first, second], PortraitMaskOperation.Subtract, -1, 1);
        var history = new CutoutHistory();
        history.Push(before);
        var after = clearAll ? before.ClearPaths() : before.DiscardOpenPath();
        Assert.Empty(after.Draft);
        Assert.Equal(-1, after.Selected);
        Assert.Equal(clearAll ? 0 : 1, after.Shapes.Length);
        Assert.Equal(before.Transform, after.Transform);
        var restored = history.Undo(after)!;
        Assert.False(history.CanUndo);
        Assert.Equal(first, restored.Draft[0]);
        Assert.Equal(second, restored.Draft[1]);
        Assert.Equal(shape, Assert.Single(restored.Shapes));
        Assert.Equal(PortraitMaskOperation.Subtract, restored.Operation);
        Assert.Equal(1, restored.Selected);
        Assert.Equal(after, history.Redo(restored));
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void CutoutAnchorEditsPreserveOldHandlesAndInvalidateRedoOnlyOnNewEdit()
    {
        var point = new MaskAnchor(10, 20, 5, 15, 15, 25);
        var a = new CutoutEditState([], 0, false, 0, new(1, 0, 0), [point], PortraitMaskOperation.Add, -1, 0);
        var moved = a with { Draft = a.Draft.SetItem(0, point with { OutX = 99 }) };
        var history = new CutoutHistory();
        history.Push(a);
        var original = history.Undo(moved)!;
        Assert.Equal(point, original.Draft[0]);
        Assert.True(history.CanRedo);
        history.Push(original);
        Assert.False(history.CanRedo);
        Assert.Null(history.Redo(original.DiscardOpenPath()));
        history.Reset();
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
    }

    // --- Item 01 & 19: CutoutSessionGuard re-entry, single apply & version binding ---

    [Fact]
    public void CutoutSessionGuardReusesSameSessionAndBlocksStaleOrDuplicateApply()
    {
        var guard = new CutoutSessionGuard();
        var bindingA = new CutoutSessionBinding("ram", PortraitRevision: 1, ImportRevision: 1, "a.png", 0);
        var bindingB = new CutoutSessionBinding("ram", PortraitRevision: 2, ImportRevision: 2, "b.png", 0);
        var otherTemplate = new CutoutSessionBinding("pass1", PortraitRevision: 1, ImportRevision: 1, "a.png", 0);

        Assert.False(guard.ShouldReuseExisting(bindingA));
        guard.BeginLoad(bindingA);
        Assert.True(guard.ShouldReuseExisting(bindingA)); // Re-click during async load reuses session
        Assert.True(guard.CompleteLoad(bindingA));
        Assert.True(guard.ShouldReuseExisting(bindingA)); // Re-click while open keeps draft intact
        Assert.False(guard.ShouldReuseExisting(bindingB)); // Changed source must NOT reuse stale cutout

        // Item 19: Stale portrait version cannot apply mask OR even cutout-replaced source unless explicitly confirmed!
        Assert.False(guard.TryBeginApply(bindingB, sourceReplacedInCutout: false, out _));
        Assert.False(guard.TryBeginApply(bindingB, sourceReplacedInCutout: true, out _));
        Assert.False(guard.TryBeginApply(otherTemplate, sourceReplacedInCutout: true, out _));

        // Explicit overwrite confirmation still requires matching template
        Assert.False(guard.TryBeginApply(otherTemplate, sourceReplacedInCutout: true, out _, allowOverwriteChangedMainSource: true));
        Assert.True(guard.TryBeginApply(bindingB, sourceReplacedInCutout: true, out _, allowOverwriteChangedMainSource: true));
        guard.CompleteApply(false); // Reset back to Open so we can verify normal bindingA apply below

        // Valid single apply succeeds once and blocks duplicate apply
        Assert.True(guard.TryBeginApply(bindingA, sourceReplacedInCutout: false, out _));
        Assert.False(guard.TryBeginApply(bindingA, sourceReplacedInCutout: false, out _)); // re-entrant apply blocked
        guard.CompleteApply(true);
        Assert.False(guard.TryBeginApply(bindingA, sourceReplacedInCutout: false, out _)); // second apply blocked
    }

    // --- Item 02: PairedExportWriter conflict protection & rollback ---

    [Fact]
    public void PairedExportProtectsExistingFilesAndRollsBackOnSecondCommitFailure()
    {
        string dir = MakeTempDir("paired");
        try
        {
            byte[] png1 = MakePng(8, 8, 220, 40, 40);
            byte[] psd1 = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, new byte[8 * 8 * 4]), true));
            byte[] png2 = MakePng(8, 8, 40, 220, 40);
            byte[] psd2 = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, Enumerable.Repeat((byte)200, 8 * 8 * 4).ToArray()), true));

            // 1. Fresh export writes base names
            var (basePng, basePsd) = PairedExportWriter.CommitPair(dir, "sample", png1, psd1, PairedExportConflictAction.UseNumbered);
            Assert.True(File.Exists(basePng));
            Assert.True(File.Exists(basePsd));
            string origPngHash = Sha256Hex(basePng);
            string origPsdHash = Sha256Hex(basePsd);

            // 2. Conflict plan detects existing files
            var plan = PairedExportWriter.Plan(dir, "sample");
            Assert.True(plan.HasConflict);
            Assert.True(plan.PngExists && plan.PsdExists);

            // 3. Cancel leaves originals untouched
            Assert.Throws<OperationCanceledException>(() =>
                PairedExportWriter.CommitPair(dir, "sample", png2, psd2, PairedExportConflictAction.Cancel));
            Assert.Equal(origPngHash, Sha256Hex(basePng));
            Assert.Equal(origPsdHash, Sha256Hex(basePsd));

            // 4. UseNumbered keeps originals and creates matched numbered pair
            var (numPng, numPsd) = PairedExportWriter.CommitPair(dir, "sample", png2, psd2, PairedExportConflictAction.UseNumbered);
            Assert.EndsWith("sample-2-promo.png", numPng, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("sample-2.psd", numPsd, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(origPngHash, Sha256Hex(basePng));
            Assert.Equal(origPsdHash, Sha256Hex(basePsd));

            // 5. Fault during second commit in UseNumbered rolls back first new file (zero partial pair!)
            Assert.Throws<IOException>(() =>
                PairedExportWriter.CommitPair(dir, "sample", png2, psd2, PairedExportConflictAction.UseNumbered,
                    step => { if (step == "before_second_commit") throw new IOException("Simulated disk full"); }));
            Assert.False(File.Exists(Path.Combine(dir, "sample-3-promo.png")));
            Assert.False(File.Exists(Path.Combine(dir, "sample-3.psd")));

            // 6. Fault during second commit in Overwrite restores BOTH original files (zero mixed versions!)
            Assert.Throws<IOException>(() =>
                PairedExportWriter.CommitPair(dir, "sample", png2, psd2, PairedExportConflictAction.Overwrite,
                    step => { if (step == "before_second_commit") throw new IOException("Simulated second rename failure"); }));
            Assert.Equal(origPngHash, Sha256Hex(basePng));
            Assert.Equal(origPsdHash, Sha256Hex(basePsd));

            // 7. Explicit Overwrite succeeds cleanly and leaves no temp/backup files
            var (ovPng, ovPsd) = PairedExportWriter.CommitPair(dir, "sample", png2, psd2, PairedExportConflictAction.Overwrite);
            Assert.Equal(basePng, ovPng);
            Assert.Equal(basePsd, ovPsd);
            Assert.NotEqual(origPngHash, Sha256Hex(basePng));
            Assert.NotEqual(origPsdHash, Sha256Hex(basePsd));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.Empty(Directory.GetFiles(dir, "*.bak"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PairedExportRejectsUnconfirmedLateTargetTruncatedPayloadsAndSurfacesRollbackLockFailure()
    {
        string dir = MakeTempDir("paired-hardened");
        try
        {
            byte[] png1 = MakePng(8, 8, 220, 40, 40);
            byte[] psd1 = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, new byte[8 * 8 * 4]), true));
            byte[] png2 = MakePng(8, 8, 40, 220, 40);
            byte[] psd2 = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, Enumerable.Repeat((byte)200, 8 * 8 * 4).ToArray()), true));

            // 1. Truncated 8-byte PNG or 4-byte PSD rejected structurally before touching targets
            byte[] truncatedPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            byte[] truncatedPsd = [(byte)'8', (byte)'B', (byte)'P', (byte)'S'];
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "trunc", truncatedPng, psd1, PairedExportConflictAction.UseNumbered));
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "trunc", png1, truncatedPsd, PairedExportConflictAction.UseNumbered));
            Assert.Empty(Directory.GetFiles(dir, "trunc*"));

            // 2. Plan sees ONLY existing PNG; a late PSD appears before Overwrite commits -> MUST refuse overwrite!
            string pngPath = Path.Combine(dir, "late-promo.png");
            string psdPath = Path.Combine(dir, "late.psd");
            File.WriteAllBytes(pngPath, png1);
            var planOnlyPng = PairedExportWriter.Plan(dir, "late");
            Assert.True(planOnlyPng.PngExists && !planOnlyPng.PsdExists);

            File.WriteAllBytes(psdPath, psd1); // Late appearing PSD after user confirmation
            string latePsdHash = Sha256Hex(psdPath);
            Assert.Throws<IOException>(() =>
                PairedExportWriter.CommitPair(dir, "late", png2, psd2, PairedExportConflictAction.Overwrite, confirmedPlan: planOnlyPng));
            Assert.Equal(latePsdHash, Sha256Hex(psdPath)); // Late PSD untouched!

            // 3. Locked PNG during rollback surfaces PairedExportRollbackException and preserves .recovery-*.bak!
            string lockDir = MakeTempDir("paired-lock");
            try
            {
                var (lockPng, lockPsd) = PairedExportWriter.CommitPair(lockDir, "locked", png1, psd1, PairedExportConflictAction.UseNumbered);
                FileStream? blocker = null;
                try
                {
                    var rex = Assert.Throws<PairedExportRollbackException>(() =>
                        PairedExportWriter.CommitPair(lockDir, "locked", png2, psd2, PairedExportConflictAction.Overwrite,
                            step =>
                            {
                                if (step == "before_second_commit")
                                {
                                    // Lock the newly promoted PNG with FileShare.None so rollback restore cannot overwrite it
                                    blocker = new FileStream(lockPng, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                                    throw new IOException("Simulated second rename failure");
                                }
                            }));
                    Assert.NotEmpty(rex.PreservedBackups);
                    Assert.All(rex.PreservedBackups, p => Assert.True(File.Exists(p)));
                }
                finally
                {
                    blocker?.Dispose();
                }
            }
            finally
            {
                try { Directory.Delete(lockDir, recursive: true); } catch { }
            }

            // 4. Same-length + same-mtime external edit after Plan MUST be rejected (content SHA-256 mismatch)
            string sameMetaDir = MakeTempDir("paired-samemeta");
            try
            {
                var (mPng, mPsd) = PairedExportWriter.CommitPair(sameMetaDir, "meta", png1, psd1, PairedExportConflictAction.UseNumbered);
                var confirmed = PairedExportWriter.Plan(sameMetaDir, "meta");
                DateTime origMtime = File.GetLastWriteTimeUtc(mPsd);
                byte[] mutated = File.ReadAllBytes(mPsd);
                mutated[^1] ^= 0xFF; // Same length!
                string mutatedSha = Convert.ToHexString(SHA256.HashData(mutated));
                Assert.Throws<IOException>(() =>
                    PairedExportWriter.CommitPair(sameMetaDir, "meta", png2, psd2, PairedExportConflictAction.Overwrite,
                        faultHook: step =>
                        {
                            if (step == "after_temp_write")
                            {
                                File.WriteAllBytes(mPsd, mutated);
                                File.SetLastWriteTimeUtc(mPsd, origMtime);
                            }
                        },
                        confirmedPlan: confirmed));
                Assert.Equal(mutatedSha, Sha256Hex(mPsd)); // External edit NOT overwritten!
            }
            finally
            {
                try { Directory.Delete(sameMetaDir, recursive: true); } catch { }
            }

            // 5. Third-party PSD appearing during before_second_commit MUST NOT be deleted by rollback!
            string foreignDir = MakeTempDir("paired-foreign");
            try
            {
                var (fPng, fPsd) = PairedExportWriter.CommitPair(foreignDir, "foreign", png1, psd1, PairedExportConflictAction.UseNumbered);
                byte[] foreignBytes = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, Enumerable.Repeat((byte)77, 8 * 8 * 4).ToArray()), true));
                string foreignSha = Convert.ToHexString(SHA256.HashData(foreignBytes));
                var rex = Assert.Throws<PairedExportRollbackException>(() =>
                    PairedExportWriter.CommitPair(foreignDir, "foreign", png2, psd2, PairedExportConflictAction.Overwrite,
                        faultHook: step =>
                        {
                            if (step == "before_second_commit")
                            {
                                File.WriteAllBytes(fPsd, foreignBytes); // Third-party file sneaks into vacated PSD slot
                                throw new IOException("Simulated second commit collision");
                            }
                        }));
                Assert.Equal(foreignSha, Sha256Hex(fPsd)); // Third-party file preserved!
                Assert.NotEmpty(rex.PreservedBackups);     // Original PSD backup also preserved!
            }
            finally
            {
                try { Directory.Delete(foreignDir, recursive: true); } catch { }
            }

            // 5b. Externally replaced same-byte PNG at before_second_commit has a DIFFERENT file index -> MUST NOT be deleted!
            string sameBytesDir = MakeTempDir("paired-samebytes");
            try
            {
                var (sbPng, sbPsd) = PairedExportWriter.CommitPair(sameBytesDir, "samebytes", png1, psd1, PairedExportConflictAction.UseNumbered);
                var rex = Assert.Throws<PairedExportRollbackException>(() =>
                    PairedExportWriter.CommitPair(sameBytesDir, "samebytes", png2, psd2, PairedExportConflictAction.Overwrite,
                        faultHook: step =>
                        {
                            if (step == "before_second_commit")
                            {
                                // Replace newly moved PNG with a brand-new external file containing identical bytes
                                File.Delete(sbPng);
                                File.WriteAllBytes(sbPng, png2);
                                throw new IOException("Simulated second commit failure");
                            }
                        }));
                Assert.True(File.Exists(sbPng));       // External same-byte PNG preserved!
                Assert.NotEmpty(rex.PreservedBackups); // Original PNG backup also preserved!
            }
            finally
            {
                try { Directory.Delete(sameBytesDir, recursive: true); } catch { }
            }

            // 6. Strict payload validation: PNG without IDAT, PNG with bad IHDR CRC, PSD with truncated/bad/noop-RLE composite rejected
            byte[] badCrcPng = (byte[])png1.Clone();
            badCrcPng[29] ^= 0xFF; // Flip IHDR CRC byte
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "badcrc", badCrcPng, psd1, PairedExportConflictAction.UseNumbered));

            // PNG with signature + valid IHDR + valid IEND (NO IDAT)
            byte[] noIdatPng = [.. png1.Take(33), .. png1.TakeLast(12)];
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "noidat", noIdatPng, psd1, PairedExportConflictAction.UseNumbered));

            // PSD truncated right after composite compression flag (no pixel data)
            int compBytes = 8 * 8 * 3; // 3 channels * 8x8 raw composite
            byte[] truncatedCompositePsd = psd1[..(psd1.Length - compBytes)];
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "trunccomp", png1, truncatedCompositePsd, PairedExportConflictAction.UseNumbered));

            // PSD with invalid composite compression flag (e.g. 99)
            byte[] badCompFlagPsd = (byte[])psd1.Clone();
            badCompFlagPsd[psd1.Length - compBytes - 1] = 99;
            Assert.Throws<InvalidDataException>(() =>
                PairedExportWriter.CommitPair(dir, "badcomp", png1, badCompFlagPsd, PairedExportConflictAction.UseNumbered));

            // PSD with PackBits RLE composite where every row is only a 0x80 no-op byte (produces 0 pixels!)
            using (var rleNoop = new MemoryStream())
            {
                rleNoop.Write(psd1, 0, psd1.Length - compBytes - 2);
                rleNoop.WriteByte(0); rleNoop.WriteByte(1); // compression = 1 (PackBits RLE)
                int rows = 8 * 3;
                for (int r = 0; r < rows; r++) { rleNoop.WriteByte(0); rleNoop.WriteByte(1); } // 1 byte per row
                for (int r = 0; r < rows; r++) rleNoop.WriteByte(0x80); // no-op byte -> 0 decoded pixels!
                Assert.Throws<InvalidDataException>(() =>
                    PairedExportWriter.CommitPair(dir, "rlenoop", png1, rleNoop.ToArray(), PairedExportConflictAction.UseNumbered));
            }

            // 7. WriteSingleAtomic keeps target populated (zero empty window) & respects preCommitGuard AT before_commit!
            string singlePath = Path.Combine(dir, "single-promo.png");
            File.WriteAllBytes(singlePath, png1);
            string origSingleSha = Sha256Hex(singlePath);
            bool allowSingle = true;
            Assert.Throws<OperationCanceledException>(() =>
                PairedExportWriter.WriteSingleAtomic(singlePath, png2, isPsd: false,
                    faultHook: step => { if (step == "before_commit") allowSingle = false; },
                    preCommitGuard: () => allowSingle));
            Assert.Equal(origSingleSha, Sha256Hex(singlePath));

            // 8. CommitPair (both Overwrite and UseNumbered) respects preCommitGuard AT before_second_commit!
            string guardDir = MakeTempDir("paired-guard2");
            try
            {
                var (gPng, gPsd) = PairedExportWriter.CommitPair(guardDir, "g", png1, psd1, PairedExportConflictAction.UseNumbered);
                string gPngOrig = Sha256Hex(gPng);
                string gPsdOrig = Sha256Hex(gPsd);
                bool allowPair = true;
                Assert.Throws<OperationCanceledException>(() =>
                    PairedExportWriter.CommitPair(guardDir, "g", png2, psd2, PairedExportConflictAction.Overwrite,
                        faultHook: step => { if (step == "before_second_commit") allowPair = false; },
                        preCommitGuard: () => allowPair));
                Assert.Equal(gPngOrig, Sha256Hex(gPng));
                Assert.Equal(gPsdOrig, Sha256Hex(gPsd));

                bool allowNum = true;
                Assert.Throws<OperationCanceledException>(() =>
                    PairedExportWriter.CommitPair(guardDir, "g", png2, psd2, PairedExportConflictAction.UseNumbered,
                        faultHook: step => { if (step == "before_second_commit") allowNum = false; },
                        preCommitGuard: () => allowNum));
                Assert.False(File.Exists(Path.Combine(guardDir, "g-2-promo.png")));
                Assert.False(File.Exists(Path.Combine(guardDir, "g-2.psd")));
            }
            finally
            {
                try { Directory.Delete(guardDir, recursive: true); } catch { }
            }

            bool existedAtBeforeCommit = false;
            PairedExportWriter.WriteSingleAtomic(singlePath, png2, isPsd: false,
                faultHook: step => { if (step == "before_commit") existedAtBeforeCommit = File.Exists(singlePath); });
            Assert.True(existedAtBeforeCommit); // Target never disappeared before atomic swap!
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // --- Item 03: Missing/corrupted/changed PortraitFilePath never silently renders blank character ---

    [Fact]
    public void MissingOrCorruptedOrModifiedPortraitPathIsNeverSilentlyIgnored()
    {
        string dir = MakeTempDir("portrait-src");
        try
        {
            using var renderer = new RenderService();
            string missingPath = Path.Combine(dir, "does-not-exist.png");
            string tplId =
#if EDITION_FULL
                "skinpass";
#else
                "ram";
#endif
            // 1. Missing path throws PortraitSourceException (both Render & RenderPreview)
            var missingSnap = new DocumentSnapshot(new TemplateId(tplId))
            {
                PortraitFilePath = missingPath,
                PortraitRevision = 1
            };
            var ex1 = Assert.Throws<PortraitSourceException>(() => renderer.Render(missingSnap, CoreTests.Assets));
            Assert.Equal(PortraitSourceFailureReason.Missing, ex1.Reason);
            Assert.Throws<PortraitSourceException>(() => renderer.RenderPreview(missingSnap, CoreTests.Assets));

            // 2. Intentionally empty portrait succeeds cleanly
            var emptySnap = new DocumentSnapshot(new TemplateId(tplId));
            var emptyRes = renderer.Render(emptySnap, CoreTests.Assets);
            Assert.NotNull(emptyRes.Preview);

            // 3. Valid file renders and caches; deleting it afterwards MUST still fail (cache cannot mask missing file!)
            string livePath = Path.Combine(dir, "live.png");
            File.WriteAllBytes(livePath, MakePng(64, 64, 240, 20, 20));
            var liveSnap = new DocumentSnapshot(new TemplateId(tplId))
            {
                PortraitFilePath = livePath,
                PortraitRevision = 2,
                PortraitMaxDecodeEdge = 512
            };
            var redPreview = renderer.RenderPreview(liveSnap, CoreTests.Assets, maxPreviewEdge: 512);

            // 4. Overwriting same path with a DIFFERENT valid image invalidates cache and changes pixels!
            File.WriteAllBytes(livePath, MakePng(64, 64, 20, 40, 240));
            var bluePreview = renderer.RenderPreview(liveSnap, CoreTests.Assets, maxPreviewEdge: 512);
            Assert.False(redPreview.Preview.Pixels.AsSpan().SequenceEqual(bluePreview.Preview.Pixels));

            // 4b. Flipping a single byte right in the middle of a > 12 KiB file with RESTORED mtime still invalidates cache!
            var bigPixels = new byte[128 * 128 * 4];
            new Random(42).NextBytes(bigPixels);
            using (var ms = new MemoryStream())
            {
                PngExport.Write(ms, new RgbaBuffer(128, 128, bigPixels), 300);
                File.WriteAllBytes(livePath, ms.ToArray());
            }
            DateTime savedMtime = File.GetLastWriteTimeUtc(livePath);
            var beforeMidFlip = renderer.Render(liveSnap with { PortraitMaxDecodeEdge = 0 }, CoreTests.Assets);
            Assert.NotNull(beforeMidFlip.Preview);

            byte[] rawMid = File.ReadAllBytes(livePath);
            Assert.True(rawMid.Length > 12 * 1024, $"Expected > 12 KiB PNG, got {rawMid.Length}");
            rawMid[rawMid.Length / 2] ^= 0xFF;
            File.WriteAllBytes(livePath, rawMid);
            File.SetLastWriteTimeUtc(livePath, savedMtime); // Restored exact same mtime AND exact same file length!
            var exMidCorrupt = Assert.Throws<PortraitSourceException>(() => renderer.Render(liveSnap with { PortraitMaxDecodeEdge = 0 }, CoreTests.Assets));
            Assert.Equal(PortraitSourceFailureReason.Corrupted, exMidCorrupt.Reason);

            // 4c. OpenAndStampReadableFile denies concurrent shared write handles while open,
            // AND RenderResult.PortraitSourceStamp always equals the EXACT SHA-256 of the decoded file!
            File.WriteAllBytes(livePath, MakePng(32, 32, 10, 200, 10));
            var (heldStream, expectedStamp) = PortraitSourceValidator.OpenAndStampReadableFile(livePath, requireFullContentHash: true);
            using (heldStream)
            {
                Assert.Throws<IOException>(() =>
                    new FileStream(livePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
            }
            var stampedRender = renderer.Render(liveSnap with { PortraitMaxDecodeEdge = 0 }, CoreTests.Assets);
            Assert.Equal(expectedStamp.CacheToken, stampedRender.PortraitSourceStamp);

            // 5. Overwriting same path with corrupt bytes throws PortraitSourceException(Corrupted)
            File.WriteAllBytes(livePath, [0x01, 0x02, 0x03, 0x04, 0x05]);
            var exCorrupt = Assert.Throws<PortraitSourceException>(() => renderer.Render(liveSnap with { PortraitMaxDecodeEdge = 0 }, CoreTests.Assets));
            Assert.Equal(PortraitSourceFailureReason.Corrupted, exCorrupt.Reason);

            // 6. Deleting file after cache hit throws PortraitSourceException(Missing)
            File.Delete(livePath);
            var exDeleted = Assert.Throws<PortraitSourceException>(() => renderer.RenderPreview(liveSnap, CoreTests.Assets, maxPreviewEdge: 512));
            Assert.Equal(PortraitSourceFailureReason.Missing, exDeleted.Reason);

            // 7. Embedded bytes (e.g. PSD import) render cleanly with PortraitFilePath == null
            var embeddedSnap = new DocumentSnapshot(new TemplateId(tplId))
            {
                PortraitBytes = MakePng(32, 32, 80, 200, 120),
                PortraitRevision = 3
            };
            Assert.NotNull(renderer.Render(embeddedSnap, CoreTests.Assets).Preview);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // --- Item 04: PsdReader.SplitE2 recognizes TerraForge print PSDs and 2-layer cutouts ---

    [Fact]
    public void SplitE2RecognizesPrintedPsdWithoutSelectingTextLayerOrMergingBack()
    {
        using var renderer = new RenderService();
        string tplId =
#if EDITION_FULL
            "skinpass";
#else
            "pass1";
#endif
        var snap = new DocumentSnapshot(new TemplateId(tplId))
        {
            PortraitBytes = MakePng(120, 240, 230, 50, 140)
        };
        var rendered = renderer.Render(snap, CoreTests.Assets);
        using var psdStream = new MemoryStream();
        PsdWriter.Write(psdStream, rendered.Preview, rendered.Layers, rendered.Template.Dpi);
        psdStream.Position = 0;

        var split = PsdReader.SplitE2(psdStream);
        Assert.Equal(PsdSplitRecognition.TerraForgePrintPsd, split.Recognition);
        Assert.Equal("人物层", split.PortraitLayerName);
        Assert.NotNull(split.Portrait);
        Assert.Null(split.Background); // Back & Text layers must NEVER be merged into front background!
        Assert.False(split.IsAmbiguous);
    }

    [Fact]
    public void SplitE2HandlesTwoLayerCutoutAndFlagsAmbiguousUnknownMultiLayerPsd()
    {
        // Two-layer Cutout Studio PSD ("Subject 拷贝" + "Subject")
        var bgBuf = new RgbaBuffer(16, 16, Enumerable.Repeat((byte)200, 16 * 16 * 4).ToArray());
        var charPx = new byte[16 * 16 * 4];
        for (int y = 4; y < 12; y++)
            for (int x = 4; x < 12; x++)
            {
                int idx = (y * 16 + x) * 4;
                charPx[idx] = 250; charPx[idx + 3] = 255;
            }
        var charBuf = new RgbaBuffer(16, 16, charPx);

        using (var ms = new MemoryStream())
        {
            PsdWriter.Write(ms, bgBuf, [
                new RenderedLayer(LayerRole.Back, "阿米娅 拷贝", bgBuf),
                new RenderedLayer(LayerRole.Character, "阿米娅", charBuf)
            ], 600);
            ms.Position = 0;
            var split = PsdReader.SplitE2(ms);
            Assert.Equal(PsdSplitRecognition.TwoLayerCutout, split.Recognition);
            Assert.Equal("阿米娅", split.PortraitLayerName);
            Assert.NotNull(split.Portrait);
            Assert.NotNull(split.Background);
            Assert.False(split.IsAmbiguous);
        }

        // Unknown 3-layer visible PSD with arbitrary names and no mask -> flagged ambiguous for layer picker
        using (var ms = new MemoryStream())
        {
            PsdWriter.Write(ms, bgBuf, [
                new RenderedLayer(LayerRole.Character, "Layer 1", bgBuf),
                new RenderedLayer(LayerRole.Character, "Layer 2", charBuf),
                new RenderedLayer(LayerRole.TextWhite, "Layer 3", charBuf)
            ], 600);
            ms.Position = 0;
            var doc = PsdReader.Read(ms);
            var auto = PsdReader.SplitE2(doc);
            Assert.True(auto.IsAmbiguous);

            // Explicit user selection extracts chosen layer(s) cleanly
            var chosen = PsdReader.SplitE2(doc, explicitPortraitIndex: 1, explicitBackgroundIndices: [0]);
            Assert.Equal(PsdSplitRecognition.ExplicitSelection, chosen.Recognition);
            Assert.Equal("Layer 2", chosen.PortraitLayerName);
            Assert.NotNull(chosen.Portrait);
            Assert.NotNull(chosen.Background);
        }

        // TerraForge print PSD with hidden "人物层" must NEVER fall through to "文字层-白" (must flag IsAmbiguous = true)
        var printDocHiddenChar = new PsdDocument(16, 16, 8, 3, 600, 600, [
            new PsdDecodedLayer("背面白墨", 0, 0, 16, 16, Visible: false, Opacity: 255, HasMask: false, Image: bgBuf),
            new PsdDecodedLayer("背面", 0, 0, 16, 16, Visible: false, Opacity: 255, HasMask: false, Image: bgBuf),
            new PsdDecodedLayer("人物层", 0, 0, 16, 16, Visible: false, Opacity: 255, HasMask: false, Image: charBuf),
            new PsdDecodedLayer("文字层-白", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: false, Image: charBuf)
        ]);
        var hiddenCharSplit = PsdReader.SplitE2(printDocHiddenChar);
        Assert.Equal(PsdSplitRecognition.TerraForgePrintPsd, hiddenCharSplit.Recognition);
        Assert.True(hiddenCharSplit.IsAmbiguous);
        Assert.NotEqual("文字层-白", hiddenCharSplit.PortraitLayerName);

        // Layer picker defaults for hidden-"人物层" print PSD MUST select "人物层" (index 2) and NEVER "文字层-白" or check text/back as BG!
        var (defPortrait, defBgs) = PsdReader.ComputePickerDefaults(printDocHiddenChar, hiddenCharSplit.PortraitLayerName, hiddenCharSplit.Recognition);
        Assert.Equal(2, defPortrait);
        Assert.Empty(defBgs);

        // Text-only PSD ("文字层-彩" + "文字层-白") MUST NOT default to selecting "文字层-白" (must return -1 & empty BG)!
        var textOnlyDoc = new PsdDocument(16, 16, 8, 3, 600, 600, [
            new PsdDecodedLayer("文字层-彩", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: false, Image: bgBuf),
            new PsdDecodedLayer("文字层-白", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: false, Image: charBuf)
        ]);
        var textOnlySplit = PsdReader.SplitE2(textOnlyDoc);
        Assert.True(textOnlySplit.IsAmbiguous);
        Assert.Null(textOnlySplit.PortraitLayerName);
        var (textOnlyDef, textOnlyBgs) = PsdReader.ComputePickerDefaults(textOnlyDoc, textOnlySplit.PortraitLayerName, textOnlySplit.Recognition);
        Assert.Equal(-1, textOnlyDef);
        Assert.Empty(textOnlyBgs);

        // Two competing masked layers in an unknown PSD must be flagged ambiguous
        var twoMaskedDoc = new PsdDocument(16, 16, 8, 3, 600, 600, [
            new PsdDecodedLayer("Bg", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: false, Image: bgBuf),
            new PsdDecodedLayer("MaskedA", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: true, Image: charBuf),
            new PsdDecodedLayer("MaskedB", 0, 0, 16, 16, Visible: true, Opacity: 255, HasMask: true, Image: charBuf)
        ]);
        Assert.True(PsdReader.SplitE2(twoMaskedDoc).IsAmbiguous);
    }

    // --- Item 05 / Logo Matrix Parity: Preview downscale must NOT drift StageLogos pivot or bounds ---

    [Theory]
    [InlineData("ram")]
    [InlineData("pass1")]
    [InlineData("pass2")]
    [InlineData("elite")]
#if EDITION_FULL
    [InlineData("skinpass")]
    [InlineData("card")]
    [InlineData("nameplate")]
    [InlineData("floppy")]
    [InlineData("hangtag")]
#endif
    public void PreviewDownscalePreservesExactStageLogosGeometry(string templateId)
    {
        using var renderer = new RenderService();
        var snap = new DocumentSnapshot(new TemplateId(templateId))
        {
            LogoX = 64f,
            LogoY = -48f,
            LogoScale = 1.2f,
            SkinpassFrontBrand = new ImagePlacement(64f, -48f, 1.2f),
            HangtagBrandTransform = new ImagePlacement(64f, -48f, 1.2f)
        };
        var full = renderer.Render(snap, CoreTests.Assets);
        var prev1280 = renderer.RenderPreview(snap, CoreTests.Assets, maxPreviewEdge: 1280);
        var prev640 = renderer.RenderPreview(snap, CoreTests.Assets, maxPreviewEdge: 640);

        Assert.Equal(full.StageLogos.Count, prev1280.StageLogos.Count);
        Assert.Equal(full.StageLogos.Count, prev640.StageLogos.Count);
        for (int i = 0; i < full.StageLogos.Count; i++)
        {
            var f = full.StageLogos[i];
            foreach (var p in new[] { prev1280.StageLogos[i], prev640.StageLogos[i] })
            {
                Assert.Equal(f.Bounds.OnBackCard, p.Bounds.OnBackCard);
                Assert.InRange(MathF.Abs(f.PivotX - p.PivotX), 0f, 1.5f);
                Assert.InRange(MathF.Abs(f.PivotY - p.PivotY), 0f, 1.5f);
                Assert.InRange(MathF.Abs(f.Bounds.X - p.Bounds.X), 0f, 3.0f);
                Assert.InRange(MathF.Abs(f.Bounds.Y - p.Bounds.Y), 0f, 3.0f);
                Assert.InRange(MathF.Abs(f.Bounds.Width - p.Bounds.Width), 0f, 3.0f);
                Assert.InRange(MathF.Abs(f.Bounds.Height - p.Bounds.Height), 0f, 3.0f);
            }
        }
    }

    // --- Item 05: Back preview sandwich for fast GPU back-portrait dragging ---

    [Theory]
    [InlineData("ram")]
#if EDITION_FULL
    [InlineData("skinpass")]
    [InlineData("card")]
    [InlineData("nameplate")]
    [InlineData("floppy")]
#endif
    public void BackPreviewSandwichProducesValidLayersAndClipMask(string templateId)
    {
        using var renderer = new RenderService();
        var snap = new DocumentSnapshot(new TemplateId(templateId))
        {
            PortraitBytes = MakePng(60, 100, 50, 120, 220),
            BackImageBytes = MakePng(60, 100, 220, 80, 60)
        };
        var backSandwich = renderer.RenderBackPreviewSandwich(snap, CoreTests.Assets);
        Assert.NotNull(backSandwich);
        Assert.True(backSandwich!.Underlay.Width > 0 && backSandwich.Underlay.Height > 0);
        Assert.True(backSandwich.Overlay.Width > 0 && backSandwich.Overlay.Height > 0);
        Assert.NotNull(backSandwich.BackClipMask);
        Assert.Contains(backSandwich.BackClipMask!.Pixels.Where((_, i) => i % 4 == 3), a => a > 0);
    }

    // --- Item 07: ImmutableMediaBytes zero-copy snapshot updates & true sealed immutability ---

    [Fact]
    public void ImmutableMediaBytesAvoidsCopiesAcrossSnapshotEditsAndProtectsExternalArrays()
    {
        // Defensive copy for raw mutable byte[]
        byte[] external = [1, 2, 3, 4, 5, 6, 7, 8];
        var snapRaw = new DocumentSnapshot(new TemplateId("ram")) { BackImageBytes = external };
        external[0] = 99;
        Assert.Equal(1, snapRaw.BackImageAsset[0]);
        Assert.Equal(1, snapRaw.BackImageBytes.Span[0]);

        // Even mutating the ReadOnlyMemory<byte> copy via MemoryMarshal.TryGetArray CANNOT mutate the sealed asset!
        var exposed = snapRaw.BackImageBytes;
        if (MemoryMarshal.TryGetArray(exposed, out var seg) && seg.Array is not null)
            seg.Array[seg.Offset] = 0xAA;
        Assert.Equal(1, snapRaw.BackImageAsset[0]);
        Assert.Equal(1, snapRaw.BackImageBytes.Span[0]);

        // Even a hostile destination Stream mutating every byte[] passed to Write() in CopyTo CANNOT mutate the sealed asset!
        using (var srcStream = snapRaw.BackImageAsset.OpenReadStream())
        using (var hostile = new MutatingSinkStream())
        {
            srcStream.CopyTo(hostile);
        }
        Assert.Equal(1, snapRaw.BackImageAsset[0]);
        Assert.Equal(1, snapRaw.BackImageBytes.Span[0]);

        // Zero-copy across 100 snapshot builds using ImmutableMediaBytes (simulating BuildSnapshot with B+C)
        var blobB = ImmutableMediaBytes.FromCopy(new byte[2 * 1024 * 1024]);
        var blobC = ImmutableMediaBytes.FromCopy(new byte[2 * 1024 * 1024]);
        var baseSnap = new DocumentSnapshot(new TemplateId("ram"))
        {
            BackImageAsset = blobB,
            BackgroundAsset = blobC
        };

        // Warmup
        _ = baseSnap with { BackImageAsset = blobB, BackgroundAsset = blobC, BackImageX = 1 };

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        DocumentSnapshot cur = baseSnap;
        for (int i = 0; i < 100; i++)
        {
            cur = cur with
            {
                BackImageAsset = blobB,
                BackgroundAsset = blobC,
                BackImageX = i * 5f
            };
        }
        long deltaAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
        // Without ImmutableMediaBytes, 100 iterations × 4 MB = 400+ MB; with zero-copy, should be < 256 KB!
        Assert.True(deltaAlloc < 256 * 1024, $"Expected < 256 KB allocated across 100 edits, got {deltaAlloc:N0} bytes.");
        Assert.Equal(blobB.AssetId, cur.BackImageAsset.AssetId);
        Assert.Equal(blobC.AssetId, cur.BackgroundAsset.AssetId);

        // Replacing asset on new snapshot does NOT affect old snapshot
        var blobD = ImmutableMediaBytes.FromCopy([9, 8, 7]);
        var nextSnap = cur with { BackImageAsset = blobD };
        Assert.Equal(2 * 1024 * 1024, cur.BackImageAsset.Length);
        Assert.Equal(3, nextSnap.BackImageAsset.Length);
    }

    // --- Item 15 & 22: ExportStateGuard template switch race & preview failure blocking ---

    [Fact]
    public void ExportStateGuardRejectsStaleTemplateAndBlocksExportOnFailure()
    {
        var guard = new ExportStateGuard();
        guard.OnTemplateChanged("ram", revision: 1);
        Assert.True(guard.TryAcceptRenderSuccess("ram", revision: 1, fullQuality: true, portraitStampToken: "STAMP_A"));
        Assert.False(guard.IsExportBlocked(out _));
        Assert.True(guard.CanReuseCachedResult("ram", 1, hasFullLayers: true, portraitExceedsPreviewEdge: false, currentPortraitStampToken: "STAMP_A"));
        // Different source file stamp MUST prevent reusing cached result even at same revision!
        Assert.False(guard.CanReuseCachedResult("ram", 1, hasFullLayers: true, portraitExceedsPreviewEdge: false, currentPortraitStampToken: "STAMP_B"));
        Assert.True(guard.IsMainStateCurrentForSubTab("ram", 1));
        Assert.True(guard.CanCommitMainExport("ram", 1));

        // Editing rev 1 -> rev 2 immediately blocks sub-tab export bound to rev 1 (even before rev 2 finishes or fails!)
        guard.OnDocumentEdited(revision: 2);
        Assert.True(guard.HasStalePreview);
        Assert.False(guard.IsMainStateCurrentForSubTab("ram", 1));
        Assert.False(guard.CanCommitMainExport("ram", 1));
        Assert.True(guard.CanCommitMainExport("ram", 2));

        // Switch template A -> B: cached A must NOT be reusable, late A render rejected
        guard.OnTemplateChanged("pass1", revision: 3);
        Assert.False(guard.CanReuseCachedResult("pass1", 3, hasFullLayers: true, portraitExceedsPreviewEdge: false));
        Assert.False(guard.TryAcceptRenderSuccess("ram", revision: 1, fullQuality: true));
        Assert.True(guard.TryAcceptRenderSuccess("pass1", revision: 3, fullQuality: false));
        Assert.False(guard.CanReuseCachedResult("pass1", 3, hasFullLayers: false, portraitExceedsPreviewEdge: false));

        // Preview failure on revision 4 blocks export and flags stale preview
        guard.OnDocumentEdited(revision: 4);
        Assert.True(guard.TryAcceptRenderFailure("pass1", revision: 4, "Missing file"));
        Assert.True(guard.IsExportBlocked(out var reason));
        Assert.Equal("Missing file", reason);
        Assert.True(guard.HasStalePreview);
        Assert.False(guard.CanCommitMainExport("pass1", 4));
        Assert.False(guard.IsMainStateCurrentForSubTab("pass1", 3));

        // Recovery on revision 5 unblocks export; late failure from rev 4 is ignored!
        guard.OnDocumentEdited(revision: 5);
        Assert.True(guard.TryAcceptRenderSuccess("pass1", revision: 5, fullQuality: true));
        Assert.False(guard.IsExportBlocked(out _));
        Assert.False(guard.TryAcceptRenderFailure("pass1", revision: 4, "Late stale error"));
        Assert.Equal(PreviewSessionState.Ready, guard.State);
        Assert.True(guard.IsMainStateCurrentForSubTab("pass1", 5));
    }

    private sealed class MutatingSinkStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                buffer[offset + i] ^= 0xFF;
        }
    }

    // --- Item 20: BitmapDecodeCache isolates preview vs full-res cache keys ---

    [Fact]
    public void BitmapDecodeCacheIsolatesPreviewAndFullResolutionKeys()
    {
        var png = ImmutableMediaBytes.FromCopy(MakePng(400, 300, 120, 180, 240));
        using var cache = new BitmapDecodeCache();
        using var previewLease = cache.Decode(png, maxEdge: 100);
        using var fullLease = cache.Decode(png, maxEdge: 0);

        Assert.Equal(100, Math.Max(previewLease.Bitmap.Width, previewLease.Bitmap.Height));
        Assert.Equal(400, fullLease.Bitmap.Width);
        Assert.Equal(300, fullLease.Bitmap.Height);
    }

    // --- Follow-up A (Item 06): Real disk FileStream probe + bounded proxy decode never closes stream ---

    [Fact]
    public void DecodeFileBoundedWithDimensionsPreservesOpenFileStreamForLargeAndSmallFiles()
    {
        string dir = MakeTempDir("cutout-disk-stream");
        try
        {
            // 1. Large PNG (> maxEdge) exercises PngStreamDownsampler streaming path after SKCodec dimension probe
            string largePath = Path.Combine(dir, "large-portrait.png");
            File.WriteAllBytes(largePath, MakePng(600, 400, 210, 80, 140, 255));
            var (largeBmp, largeW, largeH, largeStamp) = BitmapDecodeCache.DecodeFileBoundedWithDimensions(largePath, maxEdge: 200);
            using (largeBmp)
            {
                Assert.Equal(600, largeW);
                Assert.Equal(400, largeH);
                Assert.Equal(200, Math.Max(largeBmp.Width, largeBmp.Height));
                Assert.False(string.IsNullOrWhiteSpace(largeStamp.CacheToken));
                var px = largeBmp.GetPixel(largeBmp.Width / 2, largeBmp.Height / 2);
                Assert.Equal(210, px.Red);
                Assert.Equal(80, px.Green);
                Assert.Equal(140, px.Blue);
            }

            // 2. Small PNG (<= maxEdge) exercises SKCodec fallback path after SKCodec dimension probe on same FileStream
            string smallPath = Path.Combine(dir, "small-portrait.png");
            File.WriteAllBytes(smallPath, MakePng(96, 64, 40, 180, 90, 255));
            using (var fs = new FileStream(smallPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var (smallBmp, smallW, smallH) = BitmapDecodeCache.DecodeStreamBoundedWithDimensions(fs, maxEdge: 256);
                using (smallBmp)
                {
                    Assert.Equal(96, smallW);
                    Assert.Equal(64, smallH);
                    Assert.Equal(96, smallBmp.Width);
                    Assert.Equal(64, smallBmp.Height);
                }
                // Caller-owned FileStream MUST remain open and seekable!
                Assert.True(fs.CanSeek);
                fs.Position = 0;
                Assert.Equal(0x89, fs.ReadByte());
            }

            // 3. Corrupted disk file raises PortraitSourceException(Corrupted)
            string corruptPath = Path.Combine(dir, "corrupt.png");
            File.WriteAllBytes(corruptPath, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02]);
            var ex = Assert.Throws<PortraitSourceException>(() =>
                BitmapDecodeCache.DecodeFileBoundedWithDimensions(corruptPath, maxEdge: 256));
            Assert.Equal(PortraitSourceFailureReason.Corrupted, ex.Reason);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // --- Follow-up B (Items 01 / 19): Picker cancel & failed load do NOT invalidate Cutout session ---

    [Fact]
    public void SlotImportCoordinatorSeparatesPickerCancelFromCommittedFrontPortraitVersion()
    {
        var coordinator = new SlotImportCoordinator();
        coordinator.OnTemplateSwitched("ram");
        coordinator.CommitFrontChange();
        long portraitAssetRev = 1;
        string pathA = "a.png";

        CutoutSessionBinding MakeBinding() => new(
            coordinator.ActiveTemplateId, portraitAssetRev, coordinator.CommittedFrontVersion, pathA, 0);

        var guard = new CutoutSessionGuard();
        var entered = MakeBinding();
        guard.BeginLoad(entered);
        Assert.True(guard.CompleteLoad(entered));

        // 1. User clicks main sidebar front upload -> BeginRequest advances request seq, then presses Esc (Cancel)!
        var canceledTicket = coordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        Assert.True(coordinator.IsRequestCurrent(canceledTicket));
        // No CommitFrontChange() called -> CommittedFrontVersion unchanged -> Cutout re-entry and Apply succeed!
        Assert.True(guard.ShouldReuseExisting(MakeBinding()));

        // 2. User drops/picks a corrupted image -> BeginRequest advances request seq, decode throws (no commit!)
        var failedTicket = coordinator.BeginRequest(ImportSlotKind.FrontPortrait);
        Assert.False(coordinator.IsRequestCurrent(canceledTicket));
        Assert.True(coordinator.IsRequestCurrent(failedTicket));
        Assert.True(guard.ShouldReuseExisting(MakeBinding()));

        // 3. Apply succeeds exactly once, duplicate apply blocked
        Assert.True(guard.TryBeginApply(MakeBinding(), sourceReplacedInCutout: false, out var mismatch));
        Assert.Null(mismatch);
        guard.CompleteApply(true);
        Assert.False(guard.TryBeginApply(MakeBinding(), sourceReplacedInCutout: false, out _));

        // 4. New session where main portrait GENUINELY changes (or is cleared) MUST block stale apply!
        guard.Reset();
        var entered2 = MakeBinding();
        guard.BeginLoad(entered2);
        Assert.True(guard.CompleteLoad(entered2));

        coordinator.CommitFrontChange();
        portraitAssetRev++;
        pathA = "b.png";
        Assert.False(guard.ShouldReuseExisting(MakeBinding()));
        Assert.False(guard.TryBeginApply(MakeBinding(), sourceReplacedInCutout: false, out var reason1));
        Assert.NotNull(reason1);
        Assert.False(guard.TryBeginApply(MakeBinding(), sourceReplacedInCutout: true, out var reason2));
        Assert.NotNull(reason2);

        // Clearing front portrait also advances CommittedFrontVersion and blocks stale apply
        guard.Reset();
        var entered3 = MakeBinding();
        guard.BeginLoad(entered3);
        Assert.True(guard.CompleteLoad(entered3));
        coordinator.InvalidateSlot(ImportSlotKind.FrontPortrait);
        portraitAssetRev++;
        pathA = "";
        Assert.False(guard.TryBeginApply(MakeBinding(), sourceReplacedInCutout: false, out _));
    }

    // --- Follow-up C (Item 09): Unified versioned promo settings & 3-entry pixel consistency ---

    [Fact]
    public void PromoSettingsStateUnifiesValidatedColorAcrossAllExportPathsAndRejectsInvalidDrafts()
    {
        var state = new PromoSettingsState("#282828", 0.7f, initialNameplateHole: true);
        int v1 = state.Version;

        // Rapid valid updates advance version cleanly
        Assert.True(state.TrySetBgDraft("#112233", out bool c1));
        Assert.True(c1);
        Assert.Equal("#112233", state.BgColor);
        Assert.True(state.Version > v1);

        Assert.True(state.TrySetBgDraft("#DA1732", out bool c2));
        Assert.True(c2);
        Assert.Equal("#da1732", state.BgColor);
        Assert.False(state.HasInvalidBgDraft);
        int vRed = state.Version;

        // Invalid draft marks HasInvalidBgDraft without corrupting the last valid color and invalidates pending exports
        Assert.False(state.TrySetBgDraft("#DA173", out bool cBad1));
        Assert.False(cBad1);
        Assert.True(state.HasInvalidBgDraft);
        Assert.Equal("#da1732", state.BgColor);
        Assert.True(state.Version > vRed);
        Assert.False(state.CanCommitExport(vRed));

        Assert.False(state.TrySetBgDraft("#ZZZZZZ", out bool cBad2));
        Assert.False(cBad2);
        Assert.True(state.HasInvalidBgDraft);
        Assert.Equal("#da1732", state.BgColor);

        // Restoring valid hex clears invalid flag
        Assert.True(state.TrySetBgDraft("#DA1732", out bool cRestore));
        Assert.False(cRestore); // Same committed color
        Assert.False(state.HasInvalidBgDraft);

        // Opacity & hole changes advance version
        Assert.True(state.SetPass2Opacity(0.45f, out bool opChanged));
        Assert.True(opChanged);
        Assert.Equal(0.45f, state.Pass2BgOpacity, 3);
        Assert.True(state.SetNameplateHole(false, out bool holeChanged));
        Assert.True(holeChanged);
        Assert.False(state.NameplateHasHole);

        // Render shared template pass2 via the unified PromoSettingsSnapshot -> verify exact RGB #DA1732
        string assetsRoot = Path.Combine(AppContext.BaseDirectory, "assets");
        var snap = state.Snapshot;
        var baseDoc = new DocumentSnapshot(new TemplateId("pass2"))
        {
            PromoBgColor = snap.BgColor,
            Pass2BgOpacity = snap.Pass2BgOpacity,
            NameplateHasHole = snap.NameplateHasHole
        };
        using var renderer = new RenderService();
        var rendered = renderer.Render(baseDoc, assetsRoot);
        var inlinePromo = renderer.RenderPromo(baseDoc, rendered, assetsRoot);
        var topBarPromo = renderer.RenderPromo(baseDoc with { PromoBgColor = state.BgColor, Pass2BgOpacity = state.Pass2BgOpacity }, rendered, assetsRoot);

        Assert.Equal(inlinePromo.Width, topBarPromo.Width);
        Assert.Equal(inlinePromo.Height, topBarPromo.Height);
        Assert.Equal(inlinePromo.Pixels, topBarPromo.Pixels);
        int idx = (95 * inlinePromo.Width + 1250) * 4;
        Assert.Equal((byte)0xDA, inlinePromo.Pixels[idx]);
        Assert.Equal((byte)0x17, inlinePromo.Pixels[idx + 1]);
        Assert.Equal((byte)0x32, inlinePromo.Pixels[idx + 2]);
    }

    [Fact]
    public async Task PromoExportRejectsSettingsCapturedBeforeAsyncValidation()
    {
        var state = new PromoSettingsState();
        var validation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var captured = state.Snapshot;

        async Task<bool> FinishPreparationAsync()
        {
            await validation.Task;
            return state.CanCommitExport(captured.Version);
        }

        Task<bool> export = FinishPreparationAsync();
        Assert.False(export.IsCompleted);
        Assert.True(state.TrySetBgDraft("#DA1732", out _));
        validation.SetResult();

        Assert.False(await export);
        Assert.Equal("#282828", captured.BgColor);
        Assert.True(state.CanCommitExport(state.Snapshot.Version));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PromoEditAtCommitBoundaryPreservesExistingOutput(bool paired)
    {
        string dir = MakeTempDir("promo-commit");
        try
        {
            var settings = new PromoSettingsState();
            int version = settings.Snapshot.Version;
            byte[] oldPng = MakePng(8, 8, 1, 2, 3);
            byte[] newPng = MakePng(8, 8, 4, 5, 6);
            byte[] psd = MakeMinimalPsd(8, 8, ("人物层", new RgbaBuffer(8, 8, new byte[256]), true));
            var (pngPath, psdPath) = PairedExportWriter.CommitPair(
                dir, "sample", oldPng, psd, PairedExportConflictAction.UseNumbered);
            bool CanCommit() => settings.CanCommitExport(version);

            void EditColor(string step)
            {
                if (step == (paired ? "before_second_commit" : "before_commit"))
                    Assert.False(settings.TrySetBgDraft("#ZZZZZZ", out _));
            }

            if (paired)
                Assert.Throws<OperationCanceledException>(() => PairedExportWriter.CommitPair(
                    dir, "sample", newPng, psd, PairedExportConflictAction.Overwrite,
                    EditColor, confirmedPlan: PairedExportWriter.Plan(dir, "sample"), preCommitGuard: CanCommit));
            else
                Assert.Throws<OperationCanceledException>(() => PairedExportWriter.WriteSingleAtomic(
                    pngPath, newPng, isPsd: false, faultHook: EditColor, preCommitGuard: CanCommit));

            Assert.Equal(oldPng, File.ReadAllBytes(pngPath));
            Assert.Equal(psd, File.ReadAllBytes(psdPath));
            Assert.Equal(2, Directory.GetFiles(dir).Length);
            Assert.True(settings.TrySetBgDraft("#282828", out _));
            Assert.False(CanCommit());
            Assert.True(settings.CanCommitExport(settings.Snapshot.Version));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // --- Follow-up E (Item 16): Async out-of-order completion, clear, A->B->A round-trip, PSD split ---

    [Fact]
    public async Task SlotImportCoordinatorHandlesAsyncOutOfOrderClearAndTemplateRoundTrip()
    {
        var coordinator = new SlotImportCoordinator();
        coordinator.OnTemplateSwitched("pass2");
        coordinator.CommitFrontChange();

        // 1. Out-of-order completion: slow request 1 finishes AFTER fast request 2 -> only request 2 commits!
        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? committedBg = null;

        async Task RunBgLoadAsync(string label, Task gate)
        {
            var ticket = coordinator.BeginRequest(ImportSlotKind.Background);
            await gate;
            if (coordinator.IsRequestCurrent(ticket))
                committedBg = label;
        }

        var t1 = RunBgLoadAsync("slow-bg-1", slowGate.Task);
        var t2 = RunBgLoadAsync("fast-bg-2", fastGate.Task);
        fastGate.SetResult();
        await t2;
        Assert.Equal("fast-bg-2", committedBg);
        slowGate.SetResult();
        await t1;
        Assert.Equal("fast-bg-2", committedBg); // Stale slow load MUST NOT overwrite fast load!

        // 2. Clear during in-flight load: slow request finishes after Clear -> must NOT resurrect cleared BG!
        var clearGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var t3 = RunBgLoadAsync("zombie-bg-3", clearGate.Task);
        coordinator.InvalidateSlot(ImportSlotKind.Background);
        committedBg = null;
        clearGate.SetResult();
        await t3;
        Assert.Null(committedBg);

        // 3. Template switch A -> B -> A: ticket captured on first pass2 MUST fail after returning to pass2!
        var ticketA1 = coordinator.BeginRequest(ImportSlotKind.Background);
        coordinator.OnTemplateSwitched("ram");
        Assert.False(coordinator.IsRequestCurrent(ticketA1));
        coordinator.OnTemplateSwitched("pass2");
        Assert.False(coordinator.IsRequestCurrent(ticketA1)); // SwitchSeq changed!

        // 4. Background PSD split guard: canceled front picker allows split, real front commit blocks split!
        var psdBgTicket = coordinator.BeginRequest(ImportSlotKind.Background);
        _ = coordinator.BeginRequest(ImportSlotKind.FrontPortrait); // Esc cancel -> no CommitFrontChange
        Assert.True(coordinator.CanCommitBackgroundPsdSplit(psdBgTicket));

        coordinator.CommitFrontChange(); // Genuine front portrait committed while PSD choice dialog waited!
        Assert.False(coordinator.CanCommitBackgroundPsdSplit(psdBgTicket));
    }
}
