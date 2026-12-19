namespace ViaCommander.Core.Vfs;

/// <summary>Jedna položka vo výpise priečinka (súbor, priečinok alebo odkaz „..“).</summary>
public sealed class VfsEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsParentLink { get; init; }

    /// <summary>Veľkosť v bajtoch, -1 ak nie je známa (priečinky).</summary>
    public long Size { get; init; } = -1;
    public DateTime? Modified { get; init; }

    /// <summary>Atribúty ako písmená: r (iba čítanie), a (archív), h (skrytý), s (systémový).</summary>
    public string Attributes { get; init; } = "";

    public string Extension
    {
        get
        {
            if (IsDirectory || IsParentLink) return "";
            var i = Name.LastIndexOf('.');
            return i > 0 ? Name[(i + 1)..] : "";
        }
    }

    public string BaseName
    {
        get
        {
            if (IsDirectory || IsParentLink) return Name;
            var i = Name.LastIndexOf('.');
            return i > 0 ? Name[..i] : Name;
        }
    }

    public bool IsArchive => !IsDirectory && !IsParentLink && ArchiveKinds.IsArchiveName(Name);

    public override string ToString() => FullPath;
}

/// <summary>Rozpoznávanie archívov podľa názvu súboru.</summary>
public static class ArchiveKinds
{
    private static readonly string[] Readable =
    {
        ".zip", ".7z", ".rar", ".tar", ".tgz", ".tar.gz", ".tar.bz2", ".tbz2", ".tar.xz", ".txz"
    };

    public static bool IsArchiveName(string name)
    {
        foreach (var ext in Readable)
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && name.Length > ext.Length)
                return true;
        return false;
    }

    /// <summary>Do archívu vieme zapisovať iba pri ZIP.</summary>
    public static bool IsZipName(string name) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}
