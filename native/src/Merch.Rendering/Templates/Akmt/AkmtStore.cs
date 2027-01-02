using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Merch.Core;

namespace Merch.Rendering.Templates.Akmt;

public sealed class AkmtStore
{
    private const long MaxArchiveBytes = 256L * 1024 * 1024;
    private const long MaxEntryBytes = 64L * 1024 * 1024;
    private const long MaxTotalDecompressedBytes = 256L * 1024 * 1024;
    private const int MaxEntries = 512;

    private readonly Dictionary<string, AkmtTemplatePackage> _packages = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<AkmtTemplatePackage> Packages => _packages.Values;

    public void LoadAll(PortablePaths paths)
    {
        _packages.Clear();
        ScanFolder(paths.ExternalTemplates, installed: false);
        string installedDir = Path.Combine(paths.UserData, "templates");
        ScanFolder(installedDir, installed: true);
    }

    public AkmtTemplatePackage? TryGet(string id)
    {
        string key = NormalizeId(id);
        return _packages.TryGetValue(key, out var pkg) ? pkg : null;
    }

    public sealed class ImportPlan
    {
        internal ImportPlan(AkmtTemplatePackage candidate, AkmtTemplatePackage? previous) =>
            (Candidate, Previous) = (candidate, previous);

        public AkmtTemplatePackage Candidate { get; }
        public AkmtTemplatePackage? Previous { get; }
        public bool Identical => Previous != null && Previous.ArchiveDigest == Candidate.ArchiveDigest;
        public bool RequiresConfirmation => Previous != null && !Identical;
    }

    public ImportPlan PrepareImport(string sourcePath)
    {
        var candidate = LoadPackageFile(sourcePath);
        return new(candidate, TryGet(candidate.Id));
    }

    public AkmtTemplatePackage ImportPackage(string sourcePath, PortablePaths paths) =>
        CommitImport(PrepareImport(sourcePath), paths);

    public AkmtTemplatePackage CommitImport(ImportPlan plan, PortablePaths paths, bool confirmReplacement = false)
    {
        var candidate = plan.Candidate;
        var previous = plan.Previous;
        if (!ReferenceEquals(TryGet(candidate.Id), previous))
            throw new IOException("模板已变化，请重新导入。 / Template changed. Retry the import.");
        if (plan.RequiresConfirmation && !confirmReplacement)
            throw new InvalidOperationException("Template replacement requires confirmation.");
        if (plan.Identical && previous is { IsInstalled: true } && File.Exists(previous.SourcePath))
        {
            VerifyInstalled(previous);
            return previous;
        }

        string installedDir = Path.Combine(paths.UserData, "templates");
        Directory.CreateDirectory(installedDir);
        // A scanned installation may have a nonstandard name. Replace that exact file
        // so a second copy cannot win the next startup scan.
        string destPath = previous is { IsInstalled: true } ? previous.SourcePath
            : Path.Combine(installedDir, BuildUniqueFileName(candidate.Id));
        string tmpPath = destPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(candidate.SourcePath, tmpPath);
            var validated = LoadPackageFile(tmpPath, installed: true);
            if (validated.ArchiveDigest != candidate.ArchiveDigest || validated.Id != candidate.Id)
                throw new IOException("导入文件已变化，请重试。 / The import file changed. Please retry.");
            if (previous is { IsInstalled: true } && !plan.Identical)
            {
                VerifyInstalled(previous);
                string backups = Path.Combine(paths.UserData, "template-backups");
                Directory.CreateDirectory(backups);
                string backup = Path.Combine(backups, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}-{BuildUniqueFileName(previous.Id)}");
                File.Replace(tmpPath, destPath, backup);
            }
            else
            {
                // A new install or a missing identical copy. Do not clobber a file
                // that appeared after inspection.
                File.Move(tmpPath, destPath);
            }
            var installed = validated with { Id = previous?.Id ?? validated.Id, SourcePath = destPath };
            _packages[installed.Id] = installed;
            return installed;
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    public bool RemoveInstalled(string id)
    {
        string key = NormalizeId(id);
        if (!_packages.TryGetValue(key, out var pkg) || !pkg.IsInstalled)
            return false;
        if (File.Exists(pkg.SourcePath))
        {
            var existing = LoadPackageFile(pkg.SourcePath, installed: true);
            if (!string.Equals(existing.Id, pkg.Id, StringComparison.OrdinalIgnoreCase))
                return false;
            File.Delete(pkg.SourcePath);
        }
        return _packages.Remove(key);
    }

    private void ScanFolder(string folder, bool installed)
    {
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
            return;
        var opts = new EnumerationOptions { AttributesToSkip = FileAttributes.Directory | FileAttributes.ReparsePoint };
        foreach (var file in dir.EnumerateFiles("*", opts).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (!file.Extension.Equals(".akmt", StringComparison.OrdinalIgnoreCase) &&
                !file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var pkg = LoadPackageFile(file.FullName, installed);
                if (installed || !_packages.ContainsKey(pkg.Id))
                    _packages[pkg.Id] = pkg;
            }
            catch
            {
                // Skip malformed packages during passive scan; ImportPackage throws exact diagnostics.
            }
        }
    }

    // Compare against the loaded bytes without decompressing another full package.
    private static void VerifyInstalled(AkmtTemplatePackage previous)
    {
        using var stream = OpenPackageFile(previous.SourcePath);
        if (Convert.ToHexString(SHA256.HashData(stream)) != previous.ArchiveDigest)
            throw new IOException("已安装的模板已变化，请重新加载。 / Installed template changed. Reload it first.");
    }

    private static FileStream OpenPackageFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException("Template package not found or is a symlink.", path);
        if (info.Length <= 0 || info.Length > MaxArchiveBytes)
            throw new InvalidDataException($"Template package size out of range: {info.Length} bytes.");

        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public static AkmtTemplatePackage LoadPackageFile(string path, bool installed = false)
    {
        using var stream = OpenPackageFile(path);
        var package = LoadPackageStream(stream, path, installed);
        stream.Position = 0;
        return package with { ArchiveDigest = Convert.ToHexString(SHA256.HashData(stream)) };
    }

    public static AkmtTemplatePackage LoadPackageStream(Stream stream, string sourcePath, bool installed = false)
    {
        Stream zipSource = stream;
        MemoryStream? buffered = null;
        if (stream.CanSeek)
        {
            if (stream.Length > MaxArchiveBytes)
                throw new InvalidDataException($"Template package size out of range: {stream.Length} bytes.");
        }
        else
        {
            buffered = new MemoryStream();
            byte[] copyBuf = new byte[16384];
            long totalRead = 0;
            int n;
            while ((n = stream.Read(copyBuf, 0, copyBuf.Length)) > 0)
            {
                totalRead += n;
                if (totalRead > MaxArchiveBytes)
                    throw new InvalidDataException("Template package stream exceeds maximum allowed size.");
                buffered.Write(copyBuf, 0, n);
            }
            buffered.Position = 0;
            zipSource = buffered;
        }
        using var _ = buffered;
        using var zip = new ZipArchive(zipSource, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaxEntries)
            throw new InvalidDataException("Template archive contains too many entries.");

        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AkmtManifest? manifest = null;
        long totalDecompressed = 0;

        foreach (var entry in zip.Entries)
        {
            string key = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (key.Contains("..", StringComparison.Ordinal) || key.Contains(':') || key.StartsWith('/'))
                throw new InvalidDataException($"Unsafe entry path in template package: {key}");
            if (!seenEntries.Add(key.TrimEnd('/')))
                throw new InvalidDataException($"Duplicate entry in template package: {key}");
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (entry.Length < 0 || entry.Length > MaxEntryBytes)
                throw new InvalidDataException($"Entry too large in template package: {key}");

            using var es = entry.Open();
            using var ms = new MemoryStream();
            byte[] buf = new byte[16384];
            long entryTotal = 0;
            int read;
            while ((read = es.Read(buf, 0, buf.Length)) > 0)
            {
                entryTotal += read;
                totalDecompressed += read;
                if (entryTotal > MaxEntryBytes || totalDecompressed > MaxTotalDecompressedBytes)
                    throw new InvalidDataException($"Archive exceeded decompressed size limit at: {key}");
                ms.Write(buf, 0, read);
            }
            var bytes = ms.ToArray();
            if (key.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                manifest = ParseManifest(bytes);
            else
                assets[key] = bytes;
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
            throw new InvalidDataException("Template package is missing manifest.json or manifest id.");
        if (manifest.Layers is null)
            throw new InvalidDataException("manifest.json 'layers' cannot be null.");
        if (manifest.Width is < 64 or > 8192 || manifest.Height is < 64 or > 8192)
            throw new InvalidDataException($"Invalid manifest dimensions: {manifest.Width}x{manifest.Height}.");

        string id = NormalizeId(manifest.Id);
        return new AkmtTemplatePackage(id, sourcePath, installed, manifest, assets);
    }

    public static string BuildUniqueFileName(string normalizedId)
    {
        string raw = normalizedId.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? normalizedId[4..] : normalizedId;
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new(raw.Select(ch => invalid.Contains(ch) ? '_' : ch).Take(48).ToArray());
        if (string.IsNullOrWhiteSpace(safe)) safe = "template";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedId.ToLowerInvariant())))[..12].ToLowerInvariant();
        return $"{safe}-{hash}.akmt";
    }

    private static AkmtManifest ParseManifest(byte[] jsonBytes)
    {
        ReadOnlySpan<byte> payload = jsonBytes;
        if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
            payload = payload[3..];
        using var doc = JsonDocument.Parse(payload.ToArray());
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("manifest.json root must be an object.");

        var fonts = ReadFontDeclarations(root);

        // Support v1.6 schemaVersion:1 manifests (meta / canvas / sides / fields / outputs.promo).
        if (root.TryGetProperty("meta", out var meta) && root.TryGetProperty("canvas", out var canvas))
        {
            string id = meta.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            string name = meta.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? id : id;
            string ver = meta.TryGetProperty("version", out var vEl) ? vEl.GetString() ?? "1.0.0" : "1.0.0";
            int w = canvas.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 1275;
            int h = canvas.TryGetProperty("height", out var hEl) ? hEl.GetInt32() : 2457;
            int dpi = canvas.TryGetProperty("dpi", out var dEl) ? dEl.GetInt32() : 600;
            float thick = canvas.TryGetProperty("thicknessMm", out var tEl) ? tEl.GetSingle() : 4f;

            var layers = new List<AkmtLayerSpec>();
            var fields = ReadV1Fields(root);
            if (root.TryGetProperty("sides", out var sides))
            {
                ConvertV1Side(sides, "front", w, h, fields, layers);
                ConvertV1Side(sides, "back", w, h, fields, layers);
            }

            AkmtPromoSpec? promo = null;
            if (root.TryGetProperty("outputs", out var outputs) && outputs.TryGetProperty("promo", out var pEl))
            {
                promo = new AkmtPromoSpec
                {
                    Layout = pEl.TryGetProperty("layout", out var lEl) ? lEl.GetString() ?? "side-by-side" : "side-by-side",
                    GapPx = pEl.TryGetProperty("gapPx", out var gEl) && gEl.ValueKind == JsonValueKind.Number ? Math.Clamp(gEl.GetInt32(), 0, 500) : 0,
                    MaskAsset = pEl.TryGetProperty("maskAsset", out var mEl) ? mEl.GetString() : null,
                    OverlayAsset = pEl.TryGetProperty("overlayAsset", out var oEl) ? oEl.GetString() : null
                };
            }

            return new AkmtManifest
            {
                Id = id, Name = name, Version = ver, Width = w, Height = h, Dpi = dpi, ThicknessMm = thick,
                StudioPreset = root.TryGetProperty("cutline", out var cutline)
                    && string.Equals(ReadString(cutline, "mode")?.Trim(), "preset", StringComparison.OrdinalIgnoreCase)
                    ? ReadString(cutline, "presetId")?.Trim().ToLowerInvariant() ?? "pass1" : null,
                Fonts = fonts, Layers = layers, Promo = promo
            };
        }

        var legacy = JsonSerializer.Deserialize<AkmtManifest>(jsonBytes)
            ?? throw new InvalidDataException("Invalid manifest.json.");
        return legacy with { Fonts = fonts };
    }

    private static IReadOnlyList<AkmtFontSpec> ReadFontDeclarations(JsonElement root)
    {
        var result = new List<AkmtFontSpec>();
        if (!root.TryGetProperty("fonts", out var fonts) || fonts.ValueKind != JsonValueKind.Array) return result;
        foreach (var font in fonts.EnumerateArray())
        {
            string? family = ReadString(font, "family")?.Trim();
            string? asset = ReadString(font, "asset")?.Trim();
            if (string.IsNullOrEmpty(family) || string.IsNullOrEmpty(asset)) continue;
            result.Add(new(family, asset, ReadString(font, "weight"), ReadString(font, "stretch")));
        }
        return result;
    }

    private static Dictionary<string, JsonElement> ReadV1Fields(JsonElement root)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (!root.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array) return result;
        foreach (var field in fields.EnumerateArray())
        {
            if (ReadString(field, "id") is { Length: > 0 } id) result.TryAdd(id, field);
        }
        return result;
    }

    private static string? ReadString(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static float ReadNumber(JsonElement el, string key, float fallback) =>
        el.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float n) && float.IsFinite(n)
            ? n : fallback;

    private static void ConvertV1Side(JsonElement sides, string sideName, int canvasW, int canvasH,
        Dictionary<string, JsonElement> fields, List<AkmtLayerSpec> dest)
    {
        if (!sides.TryGetProperty(sideName, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.TryGetProperty("visible", out var visEl) && visEl.ValueKind == JsonValueKind.False)
                continue;
            string type = el.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "";
            float x = 0, y = 0, w = canvasW, h = canvasH;
            if (el.TryGetProperty("bounds", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                if (b.TryGetProperty("x", out var bx)) x = bx.GetSingle();
                if (b.TryGetProperty("y", out var by)) y = by.GetSingle();
                if (b.TryGetProperty("w", out var bw)) w = bw.GetSingle();
                if (b.TryGetProperty("h", out var bh)) h = bh.GetSingle();
            }
            float opacity = el.TryGetProperty("opacity", out var opEl) ? opEl.GetSingle() : 1f;
            string mapped = type.ToLowerInvariant() switch
            {
                "static" or "solidtint" => "image",
                "imageslot" => "portrait",
                "gradientfill" or "rect" => "rect",
                "text" => "text",
                "barcode" => "barcode",
                _ => "image"
            };
            AkmtAutoRuleSpec? autoRule = null;
            if (el.TryGetProperty("autoRule", out var arEl) && arEl.ValueKind == JsonValueKind.Object)
            {
                autoRule = new AkmtAutoRuleSpec
                {
                    Enabled = arEl.TryGetProperty("enabled", out var en) && en.GetBoolean(),
                    Position = arEl.TryGetProperty("position", out var pos) ? pos.GetString() ?? "bottom" : "bottom",
                    GapPx = arEl.TryGetProperty("gapPx", out var gap) ? gap.GetSingle() : 12f,
                    ThicknessPx = arEl.TryGetProperty("thicknessPx", out var th) ? th.GetSingle() : 4f,
                    ExtraWidthPx = arEl.TryGetProperty("extraWidthPx", out var ew) ? ew.GetSingle() : 0f,
                    Color = arEl.TryGetProperty("color", out var col) ? col.GetString() : null
                };
            }
            string? src = el.TryGetProperty("asset", out var aEl) ? aEl.GetString()
                : el.TryGetProperty("src", out var sEl) ? sEl.GetString() : null;
            string? textFieldId = ReadString(el, "textFieldId");
            var field = textFieldId is not null ? fields.GetValueOrDefault(textFieldId) : default;
            string? colorFieldId = mapped == "text" ? ReadString(el, "colorFieldId") : null;
            var colorField = colorFieldId is not null ? fields.GetValueOrDefault(colorFieldId) : default;
            float fontSize = ReadNumber(el, "fontSizePx", 48f);
            dest.Add(new AkmtLayerSpec
            {
                Type = mapped,
                Name = el.TryGetProperty("name", out var nmEl) ? nmEl.GetString() ?? "" : "",
                Side = sideName,
                Src = src,
                Color = ReadString(colorField, "defaultValue") ?? ReadString(el, "fixedColor") ?? ReadString(el, "tintFixedColor"),
                X = x, Y = y, W = w, H = h, Opacity = opacity,
                Font = ReadString(field, "defaultFont") ?? ReadString(el, "fontFamily"),
                DefaultText = mapped == "text" ? ReadString(field, "defaultValue") : null,
                FontSize = fontSize,
                Weight = ReadFontWeight(el),
                WidthAxis = AkmtFontAxes.ReadStretch(ReadString(el, "fontStretch")),
                TrackingEm = mapped == "text" && fontSize > 0 ? ReadNumber(el, "letterSpacingPx", 0f) / fontSize : 0f,
                TextBoxLineHeight = mapped == "text" ? ReadNumber(el, "lineHeight", 1.15f) : null,
                Align = el.TryGetProperty("align", out var alEl) ? alEl.GetString() ?? "left" : "left",
                Uppercase = el.TryGetProperty("uppercase", out var ucEl) && ucEl.ValueKind == JsonValueKind.True,
                RotationDeg = el.TryGetProperty("rotationDeg", out var rdEl) && rdEl.ValueKind == JsonValueKind.Number ? rdEl.GetSingle() : 0f,
                MaxWidthPx = el.TryGetProperty("maxWidthPx", out var mwEl) && mwEl.ValueKind == JsonValueKind.Number ? mwEl.GetSingle() : 0f,
                Bind = textFieldId,
                AutoRule = autoRule
            });
        }
    }

    private static float ReadFontWeight(JsonElement el)
    {
        if (!el.TryGetProperty("fontWeight", out var fwEl)) return 700f;
        if (fwEl.ValueKind == JsonValueKind.Number) return fwEl.GetSingle();
        if (fwEl.ValueKind == JsonValueKind.String)
        {
            string s = (fwEl.GetString() ?? "").Trim().ToLowerInvariant();
            if (float.TryParse(s, out float n)) return n;
            return s switch { "bold" => 700f, "semibold" => 600f, "medium" => 500f, "normal" or "regular" => 400f, "light" => 300f, _ => 700f };
        }
        return 700f;
    }

    private static string NormalizeId(string id) =>
        id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ? "ext:" + id[4..] : "ext:" + id;
}
