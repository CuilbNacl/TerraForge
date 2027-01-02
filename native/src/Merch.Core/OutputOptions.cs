namespace Merch.Core;

internal enum OutputKind { Both, Promo, Print }
internal enum OutputName { Template, Project, Custom }

internal sealed record OutputOptions(OutputKind Kind = OutputKind.Both, OutputName Naming = OutputName.Template,
    string Custom = "", string? Folder = null)
{
    public OutputOptions Normalize() => new(Enum.IsDefined(Kind) ? Kind : OutputKind.Both,
        Enum.IsDefined(Naming) ? Naming : OutputName.Template, Custom ?? "",
        !string.IsNullOrWhiteSpace(Folder) && Path.IsPathFullyQualified(Folder) && Folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 ? Folder : null);

    public string Stem(string template, string? projectPath) => Naming switch
    {
        OutputName.Custom => Custom.Trim(),
        OutputName.Project when !string.IsNullOrEmpty(projectPath) => Path.GetFileNameWithoutExtension(projectPath),
        _ => template
    };

    public static bool ValidStem(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 150 || name.EndsWith('.') || char.IsWhiteSpace(name[^1]) ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c))) return false;
        string prefix = name.Split('.')[0].Trim().ToUpperInvariant();
        if (prefix is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(prefix.Length == 4 && (prefix.StartsWith("COM", StringComparison.Ordinal) ||
            prefix.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(prefix[3]));
    }

    public string[] Files(string stem) => Kind switch
    {
        OutputKind.Promo => [stem + "-promo.png"],
        OutputKind.Print => [stem + ".psd"],
        _ => [stem + "-promo.png", stem + ".psd"]
    };
}
