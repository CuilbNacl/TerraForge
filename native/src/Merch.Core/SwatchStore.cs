using System.Text.Json;

namespace Merch.Core;

/// <summary>
/// Portable persistent color swatches stored at &lt;UserData&gt;/swatches.json.
/// </summary>
public sealed class SwatchStore
{
    public const int MaxSwatches = 64;

    private static readonly string[] DefaultSwatches =
    [
        "#dce16a", "#5b9028", "#0eb1f4", "#5066a0", "#22d3ee", "#0284c7",
        "#94a3b8", "#475569", "#f43f5e", "#9f1239", "#fbbf24", "#b45309",
        "#c084fc", "#6b21a8", "#ffffff", "#111318"
    ];

    private const long MaxJsonBytes = 256 * 1024;
    private readonly List<string> _colors = [];
    private string? _filePath;
    public string? LastError { get; private set; }

    public IReadOnlyList<string> Colors => _colors;

    public void Load(string userDataDir)
    {
        _filePath = Path.Combine(userDataDir, "swatches.json");
        _colors.Clear();
        LastError = null;
        try
        {
            if (IsReparsePoint(userDataDir) || IsReparsePoint(_filePath))
            {
                LastError = "Swatch path is a symlink/reparse point.";
                _colors.AddRange(DefaultSwatches);
                return;
            }
            if (File.Exists(_filePath))
            {
                var info = new FileInfo(_filePath);
                if (info.Length <= MaxJsonBytes)
                {
                    var loaded = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_filePath));
                    if (loaded is not null)
                    {
                        foreach (var raw in loaded)
                        {
                            var norm = Normalize(raw);
                            if (norm is not null && !_colors.Contains(norm, StringComparer.OrdinalIgnoreCase))
                                _colors.Add(norm);
                            if (_colors.Count >= MaxSwatches) break;
                        }
                        // Preserve intentional empty array; only fall back to defaults when every entry was invalid.
                        if (loaded.Length == 0 || _colors.Count > 0)
                            return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        _colors.AddRange(DefaultSwatches);
    }

    public bool Add(string hex)
    {
        var norm = Normalize(hex);
        if (norm is null) return false;
        var backup = _colors.ToList();
        _colors.RemoveAll(c => string.Equals(c, norm, StringComparison.OrdinalIgnoreCase));
        _colors.Insert(0, norm);
        while (_colors.Count > MaxSwatches) _colors.RemoveAt(_colors.Count - 1);
        if (!TrySave())
        {
            _colors.Clear();
            _colors.AddRange(backup);
            return false;
        }
        return true;
    }

    public bool Remove(string hex)
    {
        var norm = Normalize(hex);
        if (norm is null) return false;
        var backup = _colors.ToList();
        int removed = _colors.RemoveAll(c => string.Equals(c, norm, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;
        if (!TrySave())
        {
            _colors.Clear();
            _colors.AddRange(backup);
            return false;
        }
        return true;
    }

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3 && s.All(Uri.IsHexDigit))
            s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return null;
        return "#" + s.ToLowerInvariant();
    }

    private bool TrySave()
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(_filePath)) return true;
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (IsReparsePoint(dir))
                {
                    LastError = "Refusing to write swatches through a symlink/reparse point.";
                    return false;
                }
                Directory.CreateDirectory(dir);
            }
            if (IsReparsePoint(_filePath))
            {
                LastError = "Refusing to overwrite symlink/reparse point swatches.json.";
                return false;
            }
            string tmp = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(_colors));
                File.Move(tmp, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}

public sealed record GradientSwatch(string Top, string Bottom);

/// <summary>
/// Portable persistent gradient swatches stored at &lt;UserData&gt;/gradient-swatches.json.
/// Default contains only the signature #dce16a → #5b9028 pair; grows automatically as the user uses new gradients.
/// </summary>
public sealed class GradientSwatchStore
{
    public const int MaxSwatches = 24;
    private const long MaxJsonBytes = 64 * 1024;
    private static readonly GradientSwatch[] DefaultGradients = [new("#dce16a", "#5b9028")];

    private readonly List<GradientSwatch> _items = [];
    private string? _filePath;
    public string? LastError { get; private set; }

    public IReadOnlyList<GradientSwatch> Items => _items;

    public void Load(string userDataDir)
    {
        _filePath = Path.Combine(userDataDir, "gradient-swatches.json");
        _items.Clear();
        LastError = null;
        try
        {
            if (IsReparsePoint(userDataDir) || IsReparsePoint(_filePath))
            {
                LastError = "Gradient swatch path is a symlink/reparse point.";
                _items.AddRange(DefaultGradients);
                return;
            }
            if (File.Exists(_filePath) && new FileInfo(_filePath).Length <= MaxJsonBytes)
            {
                var loaded = JsonSerializer.Deserialize<GradientSwatch[]>(File.ReadAllText(_filePath));
                if (loaded is not null)
                {
                    foreach (var g in loaded)
                    {
                        var top = SwatchStore.Normalize(g?.Top);
                        var bot = SwatchStore.Normalize(g?.Bottom);
                        if (top is null || bot is null) continue;
                        if (_items.Any(x => Same(x, top, bot))) continue;
                        _items.Add(new GradientSwatch(top, bot));
                        if (_items.Count >= MaxSwatches) break;
                    }
                    if (_items.Count > 0) return;
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        _items.AddRange(DefaultGradients);
    }

    public bool Add(string topHex, string bottomHex)
    {
        var top = SwatchStore.Normalize(topHex);
        var bot = SwatchStore.Normalize(bottomHex);
        if (top is null || bot is null) return false;
        // Skip unchanged front item to avoid redundant disk writes.
        if (_items.Count > 0 && Same(_items[0], top, bot)) return false;
        var backup = _items.ToList();
        _items.RemoveAll(x => Same(x, top, bot));
        _items.Insert(0, new GradientSwatch(top, bot));
        while (_items.Count > MaxSwatches) _items.RemoveAt(_items.Count - 1);
        if (!TrySave())
        {
            _items.Clear();
            _items.AddRange(backup);
            return false;
        }
        return true;
    }

    public bool Remove(string topHex, string bottomHex)
    {
        var top = SwatchStore.Normalize(topHex);
        var bot = SwatchStore.Normalize(bottomHex);
        if (top is null || bot is null) return false;
        var backup = _items.ToList();
        int removed = _items.RemoveAll(x => Same(x, top, bot));
        if (removed == 0) return false;
        if (!TrySave())
        {
            _items.Clear();
            _items.AddRange(backup);
            return false;
        }
        return true;
    }

    private static bool Same(GradientSwatch a, string top, string bot) =>
        string.Equals(a.Top, top, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Bottom, bot, StringComparison.OrdinalIgnoreCase);

    private bool TrySave()
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(_filePath)) return true;
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (IsReparsePoint(dir))
                {
                    LastError = "Refusing to write gradient swatches through a symlink/reparse point.";
                    return false;
                }
                Directory.CreateDirectory(dir);
            }
            if (IsReparsePoint(_filePath))
            {
                LastError = "Refusing to overwrite symlink/reparse point gradient-swatches.json.";
                return false;
            }
            string tmp = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(_items));
                File.Move(tmp, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
