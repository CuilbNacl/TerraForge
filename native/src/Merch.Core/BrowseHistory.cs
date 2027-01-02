namespace Merch.Core;

internal enum TemplateFilter { All, Favorites, Recent, BuiltIn, External }
internal sealed record RecentAsset(string Path, ImportSlotKind Slot);
internal sealed record TemplateEntry(TemplateDefinition Template, string Tags)
{
    public bool External => Template.Id.StartsWith("ext:", StringComparison.OrdinalIgnoreCase);
    public string Pixels => $"{Template.Width} × {Template.Height} px · {Template.Dpi} DPI";
    public string Size => $"{Template.ArtboardW * 25.4 / 72:0.##} × {Template.ArtboardH * 25.4 / 72:0.##} mm";

    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string source = $"{Template.Id} {Template.ChineseName} {Template.EnglishName} {Template.ContourId} {Tags} " +
            $"{Template.Width}x{Template.Height} px {Template.Dpi}dpi {Size} " + (External ? "外部 AKMT external" : "内置 built-in");
        return query.Replace('×','x').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => source.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}

// Personal navigation state stays out of the document, its undo stack and exported configuration.
internal sealed class BrowseHistory
{
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private readonly HashSet<string> _favorites = new(Ids);
    private readonly List<string> _recent = [];
    private readonly List<RecentAsset> _assets = [];
    public IEnumerable<string> Favorites => _favorites;
    public IReadOnlyList<string> Recent => _recent;
    public IReadOnlyList<RecentAsset> Assets => _assets;

    public BrowseHistory(IEnumerable<string>? favorites = null, IEnumerable<string>? recent = null,
        IEnumerable<RecentAsset>? assets = null)
    {
        foreach (var id in favorites ?? []) if (!string.IsNullOrWhiteSpace(id)) _favorites.Add(id);
        foreach (var id in (recent ?? []).Reverse()) if (!string.IsNullOrWhiteSpace(id)) Visit(id);
        foreach (var asset in (assets ?? []).Reverse()) if (asset != null) Remember(asset.Path,asset.Slot);
    }

    public bool Favorite(string id) => _favorites.Contains(id);
    public void Toggle(string id) { if (!_favorites.Remove(id)) _favorites.Add(id); }
    public void Visit(string id)
    {
        _recent.RemoveAll(item => Ids.Equals(item,id));
        _recent.Insert(0,id);
        if (_recent.Count > 12) _recent.RemoveAt(12);
    }
    public void RemoveTemplate(string id)
    {
        _favorites.Remove(id);
        _recent.RemoveAll(item => Ids.Equals(item,id));
    }

    public IEnumerable<TemplateEntry> Filter(IEnumerable<TemplateEntry> entries, TemplateFilter filter, string? query)
    {
        var matches = entries.Where(item => item.Matches(query));
        return filter switch
        {
            TemplateFilter.Favorites => matches.Where(e => Favorite(e.Template.Id)),
            TemplateFilter.Recent => _recent.Join(matches,id=>id,e=>e.Template.Id,(_,e)=>e,Ids),
            TemplateFilter.BuiltIn => matches.Where(e => !e.External),
            TemplateFilter.External => matches.Where(e => e.External),
            _ => matches
        };
    }

    public static bool Accepts(string? path, ImportSlotKind slot)
    {
        if (string.IsNullOrWhiteSpace(path) || !Enum.IsDefined(slot)) return false;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" or ".webp" or ".jpg" or ".jpeg" => true,
            ".bmp" => slot == ImportSlotKind.FrontPortrait,
            ".psd" => slot != ImportSlotKind.CustomLogo,
            ".svg" => slot == ImportSlotKind.CustomLogo,
            _ => false
        };
    }
    public void Remember(string path, ImportSlotKind slot)
    {
        if (!Accepts(path, slot) || !Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return;
        try { path = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        Forget(new(path, slot));
        _assets.Insert(0,new(path,slot));
        if (_assets.Count > 12) _assets.RemoveAt(12);
    }
    public void Forget(RecentAsset asset) => _assets.RemoveAll(item => item.Slot == asset.Slot && Ids.Equals(item.Path, asset.Path));
    public void ClearAssets() => _assets.Clear();
}
