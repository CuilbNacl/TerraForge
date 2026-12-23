using System.Text.Json;

namespace Merch.Core;

public sealed record CustomSubClassEntry(string Value, string Label, string? IconFile = null);
public sealed record CustomRegionEntry(string Value, string Label);
public sealed record CustomFactionEntry(string Id, string Label, string ImageFile, int W, int H);

public sealed record CustomLibraryData
{
    public List<CustomRegionEntry> Regions { get; init; } = [];
    public Dictionary<string, List<CustomSubClassEntry>> SubClasses { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CustomFactionEntry> Factions { get; init; } = [];
}

/// <summary>
/// Portable JSON persistence for user-defined factions, subclasses (branches), and regions.
/// Stored inside &lt;UserData&gt;/custom-library.json (never browser localStorage).
/// Guards against corrupt JSON overwrite, null collections, failed saves, and reparse points.
/// </summary>
public sealed class CustomLibraryStore
{
    private const long MaxJsonBytes = 4 * 1024 * 1024;
    private const long MaxAssetBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _sync = new();
    private string _rootDir = "";
    private bool _loadCorrupt;
    public string? LastError { get; private set; }
    public CustomLibraryData Data { get; private set; } = new();

    private string JsonPath => Path.Combine(_rootDir, "custom-library.json");
    private string AssetsDir => Path.Combine(_rootDir, "custom-library");

    public void Load(string userDataDir)
    {
        lock (_sync)
        {
            string nextRoot = userDataDir;
            string nextJson = Path.Combine(nextRoot, "custom-library.json");
            var nextData = new CustomLibraryData();
            bool nextCorrupt = false;
            string? nextError = null;
            try
            {
                if (IsReparsePoint(nextRoot) || IsReparsePoint(nextJson))
                {
                    nextCorrupt = true;
                    nextError = "Custom library path is a symlink/reparse point.";
                }
                else if (File.Exists(nextJson))
                {
                    var info = new FileInfo(nextJson);
                    if (info.Length > MaxJsonBytes)
                        throw new InvalidDataException($"custom-library.json exceeds {MaxJsonBytes / (1024 * 1024)} MB.");
                    var parsed = JsonSerializer.Deserialize<CustomLibraryData>(File.ReadAllText(nextJson), JsonOptions);
                    if (parsed is not null)
                    {
                        nextData = new CustomLibraryData
                        {
                            Regions = parsed.Regions?.Where(r => r is not null).ToList() ?? [],
                            SubClasses = NormalizeSubClasses(parsed.SubClasses),
                            Factions = parsed.Factions?.Where(f => f is not null).ToList() ?? []
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                nextCorrupt = true;
                nextError = $"Failed to load custom-library.json (preserved on disk): {ex.Message}";
                nextData = new();
            }

            _rootDir = nextRoot;
            Data = nextData;
            _loadCorrupt = nextCorrupt;
            LastError = nextError;
        }
    }

    public void Save()
    {
        lock (_sync)
        {
            SaveUnlocked();
        }
    }

    private void SaveUnlocked()
    {
        if (string.IsNullOrWhiteSpace(_rootDir)) return;
        if (IsReparsePoint(_rootDir) || IsReparsePoint(JsonPath))
            throw new IOException("Refusing to write custom library through a symlink/reparse point.");
        Directory.CreateDirectory(_rootDir);
        if (_loadCorrupt && File.Exists(JsonPath))
        {
            string backup = $"{JsonPath}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(JsonPath, backup, overwrite: true);
            _loadCorrupt = false;
            LastError = $"Previous corrupt JSON backed up to {Path.GetFileName(backup)}.";
        }
        string tmp = JsonPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOptions));
            File.Move(tmp, JsonPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public CustomFactionEntry AddFaction(string label, byte[] imageBytes, int w, int h, string ext = ".png")
    {
        lock (_sync)
        {
            if (imageBytes.LongLength > MaxAssetBytes)
                throw new InvalidDataException($"Asset exceeds {MaxAssetBytes / (1024 * 1024)} MB.");
            EnsureSafeAssetsDir();
            string id = $"user-faction-{Guid.NewGuid():N}";
            string safeExt = ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" ? ext : ".png";
            string fileName = $"{id}{safeExt}";
            string full = Path.Combine(AssetsDir, fileName);
            WriteNewAsset(full, imageBytes);
            var entry = new CustomFactionEntry(id, label.Trim(), fileName, Math.Max(1, w), Math.Max(1, h));
            Data.Factions.Add(entry);
            try { SaveUnlocked(); }
            catch
            {
                Data.Factions.Remove(entry);
                TryDeleteFileQuiet(full);
                throw;
            }
            return entry;
        }
    }

    public bool RemoveFaction(string id)
    {
        lock (_sync)
        {
            var idx = Data.Factions.FindIndex(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var entry = Data.Factions[idx];
            Data.Factions.RemoveAt(idx);
            try { SaveUnlocked(); }
            catch
            {
                Data.Factions.Insert(idx, entry);
                throw;
            }
            if (!IsAssetReferenced(entry.ImageFile))
                TryDeleteAssetQuiet(entry.ImageFile);
            return true;
        }
    }

    public byte[]? TryReadFactionBytes(string id)
    {
        lock (_sync)
        {
            var entry = Data.Factions.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
            return entry is null ? null : TryReadAsset(entry.ImageFile);
        }
    }

    public CustomSubClassEntry AddSubClass(string classKey, string value, string label, byte[]? iconBytes = null, string iconExt = ".png")
    {
        lock (_sync)
        {
            string key = classKey.Trim().ToUpperInvariant();
            string normVal = value.Trim().ToUpperInvariant();
            string? iconFile = null;
            string? fullIcon = null;
            if (iconBytes is { Length: > 0 })
            {
                if (iconBytes.LongLength > MaxAssetBytes)
                    throw new InvalidDataException($"Icon exceeds {MaxAssetBytes / (1024 * 1024)} MB.");
                EnsureSafeAssetsDir();
                string safeExt = iconExt is ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" ? iconExt : ".png";
                iconFile = $"branch-{Guid.NewGuid():N}{safeExt}";
                fullIcon = Path.Combine(AssetsDir, iconFile);
                WriteNewAsset(fullIcon, iconBytes);
            }
            var entry = new CustomSubClassEntry(normVal, string.IsNullOrWhiteSpace(label) ? normVal : label.Trim(), iconFile);
            if (!Data.SubClasses.TryGetValue(key, out var list))
                Data.SubClasses[key] = list = [];
            var backup = list.ToList();
            var oldIcons = list.Where(s => string.Equals(s.Value, normVal, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s.IconFile))
                .Select(s => s.IconFile!).ToList();
            list.RemoveAll(s => string.Equals(s.Value, normVal, StringComparison.OrdinalIgnoreCase));
            list.Add(entry);
            try { SaveUnlocked(); }
            catch
            {
                Data.SubClasses[key] = backup;
                if (fullIcon is not null) TryDeleteFileQuiet(fullIcon);
                throw;
            }
            foreach (var old in oldIcons)
                if (!IsAssetReferenced(old))
                    TryDeleteAssetQuiet(old);
            return entry;
        }
    }

    public bool RemoveSubClass(string classKey, string value)
    {
        lock (_sync)
        {
            string key = classKey.Trim().ToUpperInvariant();
            if (!Data.SubClasses.TryGetValue(key, out var list)) return false;
            int idx = list.FindIndex(s => string.Equals(s.Value, value.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var item = list[idx];
            list.RemoveAt(idx);
            try { SaveUnlocked(); }
            catch
            {
                list.Insert(idx, item);
                throw;
            }
            if (!string.IsNullOrWhiteSpace(item.IconFile) && !IsAssetReferenced(item.IconFile))
                TryDeleteAssetQuiet(item.IconFile);
            return true;
        }
    }

    public byte[]? TryReadSubClassIcon(string branchValue)
    {
        lock (_sync)
        {
            string key = branchValue.Trim().ToUpperInvariant();
            foreach (var list in Data.SubClasses.Values)
                foreach (var item in list)
                    if (string.Equals(item.Value, key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(item.IconFile))
                        return TryReadAsset(item.IconFile);
            return null;
        }
    }

    public void AddRegion(string value, string label)
    {
        lock (_sync)
        {
            string norm = value.Trim();
            if (string.IsNullOrWhiteSpace(norm)) return;
            var backup = Data.Regions.ToList();
            Data.Regions.RemoveAll(r => string.Equals(r.Value, norm, StringComparison.OrdinalIgnoreCase));
            Data.Regions.Add(new CustomRegionEntry(norm, string.IsNullOrWhiteSpace(label) ? norm : label.Trim()));
            try { SaveUnlocked(); }
            catch
            {
                Data.Regions.Clear();
                Data.Regions.AddRange(backup);
                throw;
            }
        }
    }

    public bool RemoveRegion(string value)
    {
        lock (_sync)
        {
            var backup = Data.Regions.ToList();
            int removed = Data.Regions.RemoveAll(r => string.Equals(r.Value, value.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;
            try { SaveUnlocked(); }
            catch
            {
                Data.Regions.Clear();
                Data.Regions.AddRange(backup);
                throw;
            }
            return true;
        }
    }

    private void WriteNewAsset(string fullPath, byte[] bytes)
    {
        using var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        fs.Write(bytes, 0, bytes.Length);
    }

    private bool IsAssetReferenced(string fileName)
    {
        string target = Path.GetFileName(fileName);
        if (Data.Factions.Any(f => string.Equals(Path.GetFileName(f.ImageFile), target, StringComparison.OrdinalIgnoreCase)))
            return true;
        foreach (var list in Data.SubClasses.Values)
            if (list.Any(s => !string.IsNullOrWhiteSpace(s.IconFile) && string.Equals(Path.GetFileName(s.IconFile), target, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    private void EnsureSafeAssetsDir()
    {
        if (IsReparsePoint(_rootDir) || IsReparsePoint(AssetsDir))
            throw new IOException("Refusing to write custom library assets through a symlink/reparse point.");
        Directory.CreateDirectory(AssetsDir);
    }

    private byte[]? TryReadAsset(string fileName)
    {
        if (string.IsNullOrWhiteSpace(_rootDir) || string.IsNullOrWhiteSpace(fileName)) return null;
        if (IsReparsePoint(_rootDir) || IsReparsePoint(AssetsDir)) return null;
        string full = Path.Combine(AssetsDir, Path.GetFileName(fileName));
        if (IsReparsePoint(full) || !File.Exists(full)) return null;
        var info = new FileInfo(full);
        if (info.Length > MaxAssetBytes) return null;
        return File.ReadAllBytes(full);
    }

    private void TryDeleteAssetQuiet(string fileName)
    {
        if (string.IsNullOrWhiteSpace(_rootDir) || string.IsNullOrWhiteSpace(fileName)) return;
        if (IsReparsePoint(_rootDir) || IsReparsePoint(AssetsDir)) return;
        string full = Path.Combine(AssetsDir, Path.GetFileName(fileName));
        TryDeleteFileQuiet(full);
    }

    private static void TryDeleteFileQuiet(string fullPath)
    {
        try
        {
            if (!IsReparsePoint(fullPath) && File.Exists(fullPath))
                File.Delete(fullPath);
        }
        catch { }
    }

    private static Dictionary<string, List<CustomSubClassEntry>> NormalizeSubClasses(Dictionary<string, List<CustomSubClassEntry>>? raw)
    {
        var result = new Dictionary<string, List<CustomSubClassEntry>>(StringComparer.OrdinalIgnoreCase);
        if (raw is null) return result;
        foreach (var (k, v) in raw)
            result[k] = v?.Where(e => e is not null).ToList() ?? [];
        return result;
    }

    private static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
