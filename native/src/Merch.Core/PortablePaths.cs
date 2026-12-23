namespace Merch.Core;

public sealed record PortablePaths(string Root, string UserData, string ExternalTemplates, bool IsFallback, string? FallbackReason)
{
    public static PortablePaths Resolve(IEnumerable<string> args, string? executableDirectory = null)
    {
        var root = ResolveRoot(args, executableDirectory ?? AppContext.BaseDirectory,
            OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPIMAGE") : null);
        try
        {
            return Prepare(root, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            string fallbackFolder = TemplateCatalog.CurrentEdition == Edition.Lite ? "ArknightsMerchNative-Lite" : "ArknightsMerchNative-Full";
            return Prepare(Path.Combine(GetUserDataBase(), fallbackFolder), $"{root}: {ex.Message}");
        }
    }

    public static string ResolveRoot(IEnumerable<string> args, string executableDirectory, string? appImage = null)
    {
        using var iterator = args.GetEnumerator();
        string? overridePath = null;
        while (iterator.MoveNext())
        {
            if (iterator.Current != "--portable-root")
                continue;
            if (!iterator.MoveNext() || string.IsNullOrWhiteSpace(iterator.Current) || iterator.Current.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("--portable-root requires a path.", nameof(args));
            overridePath = iterator.Current;
        }

        var root = overridePath is not null ? Path.GetFullPath(overridePath)
            : !string.IsNullOrWhiteSpace(appImage) ? Path.GetDirectoryName(Path.GetFullPath(appImage))!
            : Path.GetFullPath(executableDirectory);

        // Also keep explicit overrides outside an app bundle.
        for (var entry = new DirectoryInfo(root); entry is not null; entry = entry.Parent)
        {
            if (entry.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && entry.Parent is not null)
                return entry.Parent.FullName;
        }

        return Path.TrimEndingDirectorySeparator(root);
    }

    private static PortablePaths Prepare(string root, string? reason)
    {
        AssertNoReparsePointInPath(root);
        var data = Path.Combine(root, "user-data");
        var templates = Path.Combine(root, "external-templates");
        foreach (var directory in new[] { data, templates })
        {
            AssertNoReparsePointInPath(directory);
            Directory.CreateDirectory(directory);
            AssertNoReparsePointInPath(directory);
            using var probe = new FileStream(Path.Combine(directory, $".write-{Guid.NewGuid():N}"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
            probe.WriteByte(1);
        }
        return new PortablePaths(root, data, templates, reason is not null, reason);
    }

    private static void AssertNoReparsePointInPath(string path)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(path)); dir is not null; dir = dir.Parent)
        {
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Refusing to use symlink/reparse point directory: {dir.FullName}");
        }
    }

    private static string GetUserDataBase()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return !string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg) ? xdg : Path.Combine(home, ".local", "share");
    }
}
