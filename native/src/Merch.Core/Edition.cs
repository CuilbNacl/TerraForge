using System.Text.Json;

namespace Merch.Core;

public enum Edition { Full, Lite }

public sealed class TemplateCatalog
{
#if EDITION_LITE
    public const Edition CurrentEdition = Edition.Lite;
#else
    public const Edition CurrentEdition = Edition.Full;
#endif

    private sealed record Manifest(string[] SharedFonts, TemplateDefinition[] Templates);

    private TemplateCatalog(Edition edition, Manifest manifest)
    {
        Edition = edition;
        Templates = Array.AsReadOnly(manifest.Templates
            .Where(t => t.Editions.Contains(edition.ToString(), StringComparer.OrdinalIgnoreCase)).ToArray());
        RequiredFonts = Array.AsReadOnly(manifest.SharedFonts.Concat(Templates.SelectMany(t => t.PrivateFonts))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }

    public Edition Edition { get; }
    public IReadOnlyList<TemplateDefinition> Templates { get; }
    public IReadOnlyList<string> RequiredFonts { get; }

    public TemplateDefinition Get(TemplateId id) => Templates.SingleOrDefault(t => t.TemplateId == id)
        ?? throw new ArgumentException($"Template '{id}' is unavailable in {Edition}.", nameof(id));

    private static readonly object CacheGate = new();
    private static readonly Dictionary<(string Path, Edition Edition), (long Ticks, long Length, TemplateCatalog Catalog)> Cache = new();

    public static TemplateCatalog Load(string assetsRoot, Edition edition = CurrentEdition)
    {
        string path = Path.GetFullPath(Path.Combine(assetsRoot, "catalog.json"));
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("Template catalog not found.", path);
        var key = (OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path, edition);
        lock (CacheGate)
        {
            if (Cache.TryGetValue(key, out var hit) && hit.Ticks == info.LastWriteTimeUtc.Ticks && hit.Length == info.Length)
                return hit.Catalog;
        }
        using var stream = File.OpenRead(path);
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Empty template catalog.");
        var catalog = new TemplateCatalog(edition, manifest);
        lock (CacheGate)
            Cache[key] = (info.LastWriteTimeUtc.Ticks, info.Length, catalog);
        return catalog;
    }
}
