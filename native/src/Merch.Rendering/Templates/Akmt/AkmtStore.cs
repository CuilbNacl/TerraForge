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

    public AkmtTemplatePackage ImportPackage(string sourcePath, PortablePaths paths)
    {
        var pkg = LoadPackageFile(sourcePath, installed: true);
        string installedDir = Path.Combine(paths.UserData, "templates");
        Directory.CreateDirectory(installedDir);
        string destPath = Path.Combine(installedDir, BuildUniqueFileName(pkg.Id));
        string tmpPath = destPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(sourcePath, tmpPath, overwrite: true);
            // Re-validate the exact staged copy (eliminates TOCTOU if source changes between parse and copy).
            var validated = LoadPackageFile(tmpPath, installed: true);
            if (!string.Equals(validated.Id, pkg.Id, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Template ID changed during import ('{pkg.Id}' -> '{validated.Id}').");
            if (File.Exists(destPath))
            {
                var existing = LoadPackageFile(destPath, installed: true);
                if (!string.Equals(existing.Id, validated.Id, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Template file collision with existing ID '{existing.Id}'.");
            }
            File.Move(tmpPath, destPath, overwrite: true);
            pkg = validated;
        }
        finally
        {
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);
        }
        var installed = pkg with { SourcePath = destPath, IsInstalled = true };
        _packages[installed.Id] = installed;
        return installed;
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

    public static AkmtTemplatePackage LoadPackageFile(string path, bool installed = false)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException("Template package not found or is a symlink.", path);
        if (info.Length <= 0 || info.Length > MaxArchiveBytes)
            throw new InvalidDataException($"Template package size out of range: {info.Length} bytes.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return LoadPackageStream(stream, path, installed);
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
            if (root.TryGetProperty("sides", out var sides))
            {
                ConvertV1Side(sides, "front", w, h, layers);
                ConvertV1Side(sides, "back", w, h, layers);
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
                Layers = layers, Promo = promo
            };
        }

        return JsonSerializer.Deserialize<AkmtManifest>(jsonBytes)
            ?? throw new InvalidDataException("Invalid manifest.json.");
    }

    private static void ConvertV1Side(JsonElement sides, string sideName, int canvasW, int canvasH, List<AkmtLayerSpec> dest)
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
            dest.Add(new AkmtLayerSpec
            {
                Type = mapped,
                Name = el.TryGetProperty("name", out var nmEl) ? nmEl.GetString() ?? "" : "",
                Side = sideName,
                Src = src,
                Color = el.TryGetProperty("fixedColor", out var fcEl) ? fcEl.GetString() : el.TryGetProperty("tintFixedColor", out var tcEl) ? tcEl.GetString() : null,
                X = x, Y = y, W = w, H = h, Opacity = opacity,
                Font = el.TryGetProperty("fontFamily", out var ffEl) ? ffEl.GetString() : null,
                FontSize = el.TryGetProperty("fontSizePx", out var fsEl) && fsEl.ValueKind == JsonValueKind.Number ? fsEl.GetSingle() : 48f,
                Weight = ReadFontWeight(el),
                Align = el.TryGetProperty("align", out var alEl) ? alEl.GetString() ?? "left" : "left",
                Uppercase = el.TryGetProperty("uppercase", out var ucEl) && ucEl.ValueKind == JsonValueKind.True,
                RotationDeg = el.TryGetProperty("rotationDeg", out var rdEl) && rdEl.ValueKind == JsonValueKind.Number ? rdEl.GetSingle() : 0f,
                MaxWidthPx = el.TryGetProperty("maxWidthPx", out var mwEl) && mwEl.ValueKind == JsonValueKind.Number ? mwEl.GetSingle() : 0f,
                Bind = el.TryGetProperty("textFieldId", out var tfEl) ? tfEl.GetString() : null,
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
