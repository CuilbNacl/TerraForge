using System.Globalization;
using System.Text;
using Merch.Core;
using Merch.Psd;
using Merch.Rendering;
using Merch.Rendering.Fonts;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string assets = Path.Combine(AppContext.BaseDirectory, "assets");

try
{
    switch (args)
    {
        case ["catalog"]:
            var catalog = TemplateCatalog.Load(assets);
            Console.WriteLine(catalog.Edition);
            foreach (var t in catalog.Templates)
                Console.WriteLine($"{t.Id,-10} {t.ChineseName} / {t.EnglishName}   {t.Width} × {t.Height} @ {t.Dpi} DPI");
            Console.WriteLine("Fonts");
            foreach (var file in catalog.RequiredFonts)
                Console.WriteLine($"  {file}");
            break;

        case ["font", "inspect", var fontPath]:
            using (var fonts = new FontEngine())
            {
                var info = fonts.InspectFont(fontPath);
                Console.WriteLine($"{info.FamilyName}\nSHA-256 {info.Sha256}");
                foreach (var axis in info.Axes)
                    Console.WriteLine($"{axis.Tag}  min={axis.Minimum}  default={axis.Default}  max={axis.Maximum}");
            }
            break;

        case ["font", "compare", var comparePath, var sample, var size]:
            using (var fonts = new FontEngine())
            {
                float sizePx = float.Parse(size, CultureInfo.InvariantCulture);
                foreach (var (width, weight) in new[] { (50f, 800f), (100f, 800f), (50f, 400f) })
                {
                    var run = fonts.ShapeAndMeasure(sample, comparePath, sizePx, [new("wdth", width), new("wght", weight)]);
                    Console.WriteLine($"wdth={width}, wght={weight}: {run.Width:F4} px");
                    foreach (var g in run.Glyphs)
                        Console.WriteLine($"  glyph={g.GlyphId} cluster={g.Cluster} advance={g.XAdvance:F4} offset=({g.XOffset:F4}, {g.YOffset:F4})");
                }
            }
            break;

        case ["render", .. var options]:
            var values = RenderOptions(options);
            var snapshot = new DocumentSnapshot(new TemplateId(values["--template"])) { EnglishName = values["--name"] };
            var paths = values.Where(option => option.Key is "--out-png" or "--out-psd" or "--out-back-png" or "--dark-sheet" or "--out-promo")
                .ToDictionary(option => option.Key, option => option.Value);
            var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            if (paths.Values.Select(Path.GetFullPath).Distinct(pathComparer).Count() != paths.Count)
                throw new ArgumentException("Each render output requires a different path.");
            using (var renderer = new RenderService())
            {
                var result = renderer.Render(snapshot, assets);
                if (result.Diagnostic is not null)
                    throw new ArgumentException($"Template {snapshot.TemplateId} is not implemented.");
                var back = result.BackPreview;
                if (back is null && (paths.ContainsKey("--out-back-png") || paths.ContainsKey("--dark-sheet")))
                    throw new ArgumentException($"Template {snapshot.TemplateId} has no back preview.");
                int dpi = result.Template.Dpi;
                List<(string Path, Action<Stream> Write)> outputs =
                [
                    (paths["--out-png"], s => PngExport.Write(s, result.Preview, dpi)),
                    (paths["--out-psd"], s => PsdWriter.Write(s, result.Preview, result.Layers, dpi))
                ];
                if (paths.TryGetValue("--out-back-png", out var backPath))
                    outputs.Add((backPath, s => PngExport.Write(s, back!, dpi)));
                if (paths.TryGetValue("--dark-sheet", out var sheetPath))
                    outputs.Add((sheetPath, s => PngExport.Write(s, PngExport.DarkSheet(result.Preview, back!), dpi)));
                if (paths.TryGetValue("--out-promo", out var promoPath))
                    outputs.Add((promoPath, s => PngExport.Write(s, renderer.RenderPromo(snapshot, result, assets), dpi)));
                PairedExportWriter.WriteBatch(outputs);
            }
            foreach (string path in paths.Values)
                Console.WriteLine(Path.GetFullPath(path));
            break;

        case ["psd", "inspect", var psdFile]:
            using (var stream = File.OpenRead(psdFile))
            {
                var info = PsdInspector.Read(stream);
                Console.WriteLine($"8BPS v{info.Version}   {info.Width} × {info.Height}   {info.BitDepth}-bit {(info.ColorMode == 3 ? "RGB" : $"mode {info.ColorMode}")}");
                Console.WriteLine($"{info.ChannelCount} channels   {info.HorizontalPpi} × {info.VerticalPpi} PPI   composite {info.CompositeCompression}");
                foreach (var layer in info.Layers)
                    Console.WriteLine($"{layer.Name}  L{layer.Left} T{layer.Top} R{layer.Right} B{layer.Bottom}  {string.Join(", ", layer.Channels.Select(c => $"{c.Id}:{c.Compression}"))}");
            }
            break;

        case ["psd", "split", var psdFile, var outDir]:
            Directory.CreateDirectory(outDir);
            using (var stream = File.OpenRead(psdFile))
            {
                var doc = PsdReader.Read(stream);
                var outputs = new List<(string Path, Action<Stream> Write)>();
                void AddPng(string name, RgbaBuffer image)
                {
                    var path = Path.Combine(outDir, name);
                    PairedExportWriter.GuardSource(path, psdFile);
                    outputs.Add((path, s => PngExport.Write(s, image, (int)Math.Round(doc.HorizontalPpi ?? 600))));
                }
                Console.WriteLine($"READ {doc.Width}x{doc.Height} {doc.BitDepth}-bit PPI={doc.HorizontalPpi:F1}x{doc.VerticalPpi:F1} layers={doc.Layers.Count}");
                for (int i = 0; i < doc.Layers.Count; i++)
                {
                    var l = doc.Layers[i];
                    Console.WriteLine($"  [{i}] {l.Name}  ({l.Left},{l.Top})-({l.Right},{l.Bottom})  vis={l.Visible} op={l.Opacity} mask={l.HasMask}");
                    if (l.Width > 0 && l.Height > 0)
                        AddPng($"layer-{i:D2}.png", l.Image);
                }
                var split = PsdReader.SplitE2(doc);
                Console.WriteLine($"SPLIT layers={split.LayerCount} subject={split.PortraitLayerName ?? "none"}");
                if (split.Portrait is not null)
                    AddPng("split-portrait.png", split.Portrait);
                if (split.Background is not null)
                    AddPng("split-background.png", split.Background);
                PairedExportWriter.WriteBatch(outputs);
            }
            break;

        default:
            Console.Error.WriteLine("""
                catalog
                font inspect <fontPath>
                font compare <fontPath> <text> <sizePx>
                render --template <id> --name <name> --out-png <path> --out-psd <path>
                    [--out-back-png <path>] [--dark-sheet <path>]
                psd inspect <psdPath>
                psd split <psdPath> <outDir>
                """);
            return args.Length == 0 || args is ["--help"] ? 0 : 2;
    }
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or System.Text.Json.JsonException
    or UnauthorizedAccessException or FormatException or OverflowException or InvalidOperationException
    or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException)
{
    Console.Error.WriteLine(ex is PairedExportRollbackException ? ex.Message : ex.GetBaseException().Message);
    return 1;
}

static Dictionary<string, string> RenderOptions(string[] options)
{
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 0; i < options.Length; i += 2)
    {
        if (i + 1 == options.Length || options[i] is not ("--template" or "--name" or "--out-png" or "--out-psd" or "--out-back-png" or "--dark-sheet" or "--out-promo")
            || options[i + 1].StartsWith("--", StringComparison.Ordinal) || !result.TryAdd(options[i], options[i + 1]))
            throw new ArgumentException("Invalid or repeated render option.");
    }
    if (!result.ContainsKey("--template")
        || !result.ContainsKey("--name") || !result.ContainsKey("--out-png") || !result.ContainsKey("--out-psd"))
        throw new ArgumentException("render requires --template <id>, --name, --out-png and --out-psd.");
    return result;
}
