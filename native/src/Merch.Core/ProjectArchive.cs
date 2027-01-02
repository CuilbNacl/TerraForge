using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Merch.Core;

internal sealed class ProjectConflictException() : IOException("Project changed on disk. Save a copy under a different name.");

// Only named entries are read. Projects never resolve disk paths from the manifest.
internal static class ProjectArchive
{
    private const long MaxAsset = 512L << 20;
    private const long MaxTotal = 1536L << 20;
    private const int MaxManifest = 32 << 20;
    private sealed record Entry(string Name, long Length, string Digest);
    private sealed record Manifest<T>(int Version, T Data, List<Entry> Media);

    public static void Save<T>(string path, T data, IReadOnlyDictionary<string, ImmutableMediaBytes> assets)
    {
        SaveVersioned(path, data, assets, null);
    }

    // A revision covers the exact manifest read or written, including every embedded asset digest.
    public static string SaveVersioned<T>(string path, T data, IReadOnlyDictionary<string, ImmutableMediaBytes> assets, string? expectedRevision)
    {
        bool replace = File.Exists(path);
        string revision;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    var entries = new List<Entry>();
                    long total = 0;
                    foreach (var (id, asset) in assets)
                    {
                        if (asset.IsEmpty) continue;
                        if (!ValidName(id) || asset.Length > MaxAsset || (total += asset.Length) > MaxTotal || entries.Count >= 256)
                            throw new InvalidDataException("Project media limit exceeded.");
                        using var target = zip.CreateEntry(id, CompressionLevel.NoCompression).Open();
                        target.Write(asset.InternalSpan);
                        entries.Add(new(id,asset.Length,Convert.ToHexString(SHA256.HashData(asset.InternalSpan))));
                    }
                    var json = JsonSerializer.SerializeToUtf8Bytes(new Manifest<T>(1,data,entries));
                    if (json.Length > MaxManifest) throw new InvalidDataException("Project metadata limit exceeded.");
                    revision = Convert.ToHexString(SHA256.HashData(json));
                    using var manifest = zip.CreateEntry("project.json",CompressionLevel.Fastest).Open();
                    manifest.Write(json);
                }
                output.Flush(true);
            }
            Commit(path, temp, expectedRevision, replace);
            return revision;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // Only serialize the final check and atomic replacement, never the render or zip work.
    private static void Commit(string path, string temp, string? expectedRevision, bool replace)
    {
        var key = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        using var gate = new Mutex(false, "TerraForge.Project." + id);
        try { if (!gate.WaitOne(0)) throw new ProjectConflictException(); }
        catch (AbandonedMutexException) { /* We own the mutex. Recheck the actual file below. */ }
        try
        {
            if (expectedRevision != null)
            {
                if (!replace) throw new ProjectConflictException();
                using var archive = ZipFile.OpenRead(path);
                if (Convert.ToHexString(SHA256.HashData(ReadManifest(archive))) != expectedRevision)
                    throw new ProjectConflictException();
            }
            if (replace) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static bool ValidName(string name) => name is { Length: >0 and <64 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public static (T Data, Dictionary<string, ImmutableMediaBytes> Assets) Load<T>(string path)
    {
        var (data, assets, _) = LoadVersioned<T>(path);
        return (data, assets);
    }

    private static byte[] ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry("project.json");
        if (entry == null || entry.Length > MaxManifest || zip.Entries.Count > 257) throw new InvalidDataException("Invalid project manifest.");
        using var file = entry.Open();
        var json = new byte[(int)entry.Length];
        file.ReadExactly(json);
        return json;
    }

    public static (T Data, Dictionary<string, ImmutableMediaBytes> Assets, string Revision) LoadVersioned<T>(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var json = ReadManifest(zip);
        var manifest = JsonSerializer.Deserialize<Manifest<T>>(json);
        if (manifest is not { Version: 1, Data: not null, Media: not null } || manifest.Media.Count + 1 != zip.Entries.Count)
            throw new InvalidDataException("Unsupported project version or missing assets.");
        var assets = new Dictionary<string, ImmutableMediaBytes>();
        long total = 0;
        foreach (var info in manifest.Media)
        {
            if (!ValidName(info.Name) || info.Length is <= 0 or > MaxAsset || (total += info.Length) > MaxTotal ||
                zip.GetEntry(info.Name) is not { } source || source.Length != info.Length)
                throw new InvalidDataException("Invalid media entry.");
            using var stream = source.Open();
            var bytes = new byte[(int)info.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(bytes)) != info.Digest)
                throw new InvalidDataException("Project asset checksum mismatch.");
            assets.Add(info.Name,ImmutableMediaBytes.FromCopy(bytes));
        }
        return (manifest.Data, assets, Convert.ToHexString(SHA256.HashData(json)));
    }
}
