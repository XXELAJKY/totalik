using ViaCommander.Core.Config;
using ViaCommander.Core.Operations;

namespace ViaCommander.Core.Vfs;

/// <summary>Podľa tvaru cesty vyberie správneho providera (lokálny disk, archív, FTP/FTPS, SFTP).</summary>
public sealed class VfsRouter : IDisposable
{
    private readonly IReadOnlyList<IVfsProvider> _providers;

    public VfsRouter(IEnumerable<IVfsProvider> providers) => _providers = providers.ToList();

    public CredentialResolver? Credentials { get; private set; }

    public static VfsRouter CreateDefault(IRemotePrompts prompts, ConnectionStore? store, TrustStore trust, IRecycleBin? recycleBin = null)
    {
        var creds = new CredentialResolver(store, prompts);
        var router = new VfsRouter(new IVfsProvider[]
        {
            new SftpProvider(creds, prompts, trust),
            new FtpProvider(creds, prompts, trust),
            new ArchiveProvider(),
            new LocalProvider(recycleBin)
        })
        { Credentials = creds };
        return router;
    }

    public IVfsProvider For(string path) =>
        _providers.FirstOrDefault(p => p.CanHandle(path))
        ?? throw new NotSupportedException("Nepodporovaný typ cesty: " + path);

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string path, CancellationToken ct = default) => For(path).ListAsync(path, ct);
    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default) => For(path).StatAsync(path, ct);
    public string Combine(string dir, string name) => For(dir).Combine(dir, name);
    public string? GetParent(string path) => For(path).GetParent(path);
    public string GetName(string path) => For(path).GetName(path);

    /// <summary>Rovnaký zdroj = rovnaký provider a rovnaký archív/server (pre rýchle premenovanie namiesto kopírovania).</summary>
    public bool IsSameStorage(string a, string b)
    {
        var pa = For(a);
        if (!ReferenceEquals(pa, For(b))) return false;
        if (pa is LocalProvider)
        {
            var ra = Path.GetPathRoot(Path.GetFullPath(a)) ?? "";
            var rb = Path.GetPathRoot(Path.GetFullPath(b)) ?? "";
            return string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
        }
        if (pa is ArchiveProvider)
            return string.Equals(VfsPath.SplitArchive(a).Archive, VfsPath.SplitArchive(b).Archive, StringComparison.OrdinalIgnoreCase);
        return RemoteLocation.Parse(a).ConnectionKey == RemoteLocation.Parse(b).ConnectionKey;
    }

    public void Dispose()
    {
        foreach (var p in _providers)
        {
            try { p.Dispose(); } catch { }
        }
    }
}
