using System.Text.RegularExpressions;

namespace ViaCommander.Core.Vfs;

/// <summary>
/// Pomocník pre cesty vo virtuálnom súborovom systéme.
///  • lokálna cesta:   C:\Data\x   (alebo /tmp/x pri testoch na Linuxe)
///  • v archíve:       C:\Data\x.zip|/priecinok/podpriecinok
///  • vzdialená:       sftp://pouzivatel@server:22/cesta   (ftp://, ftps://)
/// </summary>
public static class VfsPath
{
    public const char ArchiveSeparator = '|';

    public static bool IsRemote(string path) =>
        path.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);

    public static bool IsArchivePath(string path) => !IsRemote(path) && path.IndexOf(ArchiveSeparator) >= 0;

    public static (string Archive, string Inner) SplitArchive(string path)
    {
        var i = path.IndexOf(ArchiveSeparator);
        if (i < 0) return (path, "/");
        return (path[..i], NormalizeInner(path[(i + 1)..]));
    }

    public static string MakeArchivePath(string archiveFile, string inner) =>
        archiveFile + ArchiveSeparator + NormalizeInner(inner);

    /// <summary>Vnútorná cesta v archíve: vždy lomky „/“, začína „/“, bez koncovej lomky (okrem koreňa).</summary>
    public static string NormalizeInner(string inner)
    {
        inner = inner.Replace('\\', '/');
        var parts = inner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', parts);
    }

    /// <summary>Pre zobrazenie používateľovi (heslá sa v ceste nikdy nenachádzajú).</summary>
    public static string ForDisplay(string path) => path;
}

/// <summary>Rozložená vzdialená adresa.</summary>
public sealed record RemoteLocation(string Scheme, string? User, string Host, int Port, string Path)
{
    private static readonly Regex Pattern = new(
        @"^(?<scheme>sftp|ftps|ftp)://(?:(?<user>[^@/]+)@)?(?<host>\[[^\]]+\]|[^:/]+)(?::(?<port>\d+))?(?<path>/.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static int DefaultPort(string scheme) => scheme.ToLowerInvariant() switch
    {
        "sftp" => 22,
        _ => 21
    };

    public static bool TryParse(string text, out RemoteLocation? location)
    {
        location = null;
        var m = Pattern.Match(text);
        if (!m.Success) return false;
        var scheme = m.Groups["scheme"].Value.ToLowerInvariant();
        var port = m.Groups["port"].Success ? int.Parse(m.Groups["port"].Value) : DefaultPort(scheme);
        var path = m.Groups["path"].Success ? NormalizePath(m.Groups["path"].Value) : "/";
        var user = m.Groups["user"].Success ? Uri.UnescapeDataString(m.Groups["user"].Value) : null;
        location = new RemoteLocation(scheme, user, m.Groups["host"].Value, port, path);
        return true;
    }

    public static RemoteLocation Parse(string text) =>
        TryParse(text, out var l) ? l! : throw new FormatException($"Neplatná vzdialená adresa: {text}");

    public static string NormalizePath(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', parts);
    }

    /// <summary>Kľúč spojenia: rovnaký server, port a používateľ.</summary>
    public string ConnectionKey => $"{Scheme}://{User}@{Host}:{Port}".ToLowerInvariant();

    public RemoteLocation WithPath(string path) => this with { Path = NormalizePath(path) };

    public RemoteLocation WithUser(string? user) => this with { User = user };

    public override string ToString()
    {
        var auth = User is null ? "" : Uri.EscapeDataString(User) + "@";
        var port = Port == DefaultPort(Scheme) ? "" : ":" + Port;
        return $"{Scheme}://{auth}{Host}{port}{Path}";
    }
}
