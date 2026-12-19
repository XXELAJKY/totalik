using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FluentFTP;
using FluentFTP.Exceptions;
using ViaCommander.Core.Config;

namespace ViaCommander.Core.Vfs;

/// <summary>
/// FTP a FTPS (explicitné TLS, pri porte 990 implicitné). Nešifrované FTP vyžaduje potvrdenie používateľa.
/// Certifikát servera sa overuje voči systému; neznámy certifikát sa musí odsúhlasiť (odtlačok sa zapamätá).
/// </summary>
public sealed class FtpProvider : IVfsProvider
{
    private readonly CredentialResolver _creds;
    private readonly IRemotePrompts _prompts;
    private readonly TrustStore _trust;
    private readonly ConcurrentDictionary<string, ClientPool<AsyncFtpClient>> _pools = new();
    private readonly ConcurrentDictionary<string, bool> _plainConfirmed = new();

    public FtpProvider(CredentialResolver creds, IRemotePrompts prompts, TrustStore trust)
    {
        _creds = creds;
        _prompts = prompts;
        _trust = trust;
    }

    public string Name => "FTP";
    public bool IsCaseSensitive => true;

    public bool CanHandle(string path) =>
        path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("ftps://", StringComparison.OrdinalIgnoreCase);

    public bool CanWrite(string path) => true;

    public string Combine(string directory, string name)
    {
        var loc = RemoteLocation.Parse(directory);
        return loc.WithPath(loc.Path == "/" ? "/" + name : loc.Path + "/" + name).ToString();
    }

    public string? GetParent(string path)
    {
        var loc = RemoteLocation.Parse(path);
        if (loc.Path == "/") return null;
        var i = loc.Path.LastIndexOf('/');
        return loc.WithPath(i <= 0 ? "/" : loc.Path[..i]).ToString();
    }

    public string GetName(string path)
    {
        var loc = RemoteLocation.Parse(path);
        return loc.Path == "/" ? loc.Host : loc.Path[(loc.Path.LastIndexOf('/') + 1)..];
    }

    // ---------- pripojenie ----------

    private static string Fingerprint(X509Certificate certificate)
    {
        using var cert = new X509Certificate2(certificate);
        return "SHA256:" + cert.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
    }

    private void ValidateCertificate(RemoteLocation loc, FtpSslValidationEventArgs e)
    {
        if (e.PolicyErrors == SslPolicyErrors.None)
        {
            e.Accept = true;
            return;
        }
        if (e.Certificate is null)
        {
            e.Accept = false;
            return;
        }
        var fp = Fingerprint(e.Certificate);
        var known = _trust.Get("tls", loc.Host, loc.Port);
        if (known == fp)
        {
            e.Accept = true;
            return;
        }
        var ok = _prompts.ConfirmTrustAsync(
            new TrustRequest(loc.Host, loc.Port, "Certifikát TLS (" + e.PolicyErrors + ")", fp, known is not null, known),
            CancellationToken.None).GetAwaiter().GetResult();
        if (ok) _trust.Set("tls", loc.Host, loc.Port, fp);
        e.Accept = ok;
    }

    private async Task<AsyncFtpClient> ConnectAsync(RemoteLocation loc, CancellationToken ct)
    {
        if (loc.Scheme == "ftp" && !_plainConfirmed.ContainsKey(loc.ConnectionKey))
        {
            var ok = await _prompts.ConfirmInsecureFtpAsync(loc, ct).ConfigureAwait(false);
            if (!ok) throw new OperationCanceledException("Pripojenie cez nešifrované FTP bolo zamietnuté.");
            _plainConfirmed[loc.ConnectionKey] = true;
        }

        string? failure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var cred = await _creds.GetAsync(loc, failure, ct).ConfigureAwait(false);
            var client = new AsyncFtpClient(loc.Host, cred.User, cred.Password ?? "", loc.Port);
            client.Config.ConnectTimeout = 20000;
            client.Config.DataConnectionType = FtpDataConnectionType.AutoPassive;
            client.Config.ValidateAnyCertificate = false;
            client.Config.EncryptionMode = loc.Scheme == "ftps"
                ? (loc.Port == 990 ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit)
                : FtpEncryptionMode.None;
            // TLS 1.2: pri TLS 1.3 server posiela session tickets, ktoré klient pri zatvorení dátového kanála nečíta;
            // zatvorenie potom spôsobí RST a server stratí koniec nahrávaného súboru (nameraná čiastočná veľkosť).
            client.Config.SslProtocols = SslProtocols.Tls12;
            client.ValidateCertificate += (_, e) => ValidateCertificate(loc, e);
            try
            {
                await client.Connect(ct).ConfigureAwait(false);
                return client;
            }
            catch (FtpAuthenticationException ex)
            {
                client.Dispose();
                _creds.Forget(loc);
                failure = "Prihlásenie zlyhalo: " + ex.Message;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        throw new IOException("Prihlásenie na FTP server zlyhalo.");
    }

    private Task<ClientPool<AsyncFtpClient>.Lease> LeaseAsync(RemoteLocation loc, CancellationToken ct)
    {
        var root = loc.WithPath("/");
        var pool = _pools.GetOrAdd(loc.ConnectionKey, _ =>
            new ClientPool<AsyncFtpClient>(c => ConnectAsync(root, c), cl => cl.IsConnected));
        return pool.LeaseAsync(ct);
    }

    private async Task<T> RunAsync<T>(string path, Func<AsyncFtpClient, RemoteLocation, Task<T>> work, CancellationToken ct)
    {
        var loc = RemoteLocation.Parse(path);
        using var lease = await LeaseAsync(loc, ct).ConfigureAwait(false);
        try
        {
            return await work(lease.Client, loc).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FtpException or IOException or ObjectDisposedException or TimeoutException)
        {
            if (!lease.Client.IsConnected) lease.MarkBroken();
            throw;
        }
    }

    // ---------- operácie ----------

    private static VfsEntry ToEntry(RemoteLocation loc, FtpListItem f)
    {
        var isDir = f.Type == FtpObjectType.Directory ||
                    (f.Type == FtpObjectType.Link && f.LinkObject?.Type == FtpObjectType.Directory);
        return new VfsEntry
        {
            Name = f.Name,
            FullPath = loc.WithPath(f.FullName).ToString(),
            IsDirectory = isDir,
            Size = isDir ? -1 : f.Size,
            Modified = f.Modified == DateTime.MinValue ? null : f.Modified,
            Attributes = ""
        };
    }

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string directory, CancellationToken ct = default) =>
        RunAsync<IReadOnlyList<VfsEntry>>(directory, async (c, loc) =>
        {
            var items = await c.GetListing(loc.Path, FtpListOption.Auto, ct).ConfigureAwait(false);
            return items
                .Where(i => i.Name is not ("." or ".."))
                .Select(i => ToEntry(loc, i))
                .ToList();
        }, ct);

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default) =>
        RunAsync<VfsEntry?>(path, async (c, loc) =>
        {
            if (loc.Path == "/") return new VfsEntry { Name = loc.Host, FullPath = path, IsDirectory = true };
            var info = await c.GetObjectInfo(loc.Path, true, ct).ConfigureAwait(false);
            return info is null ? null : ToEntry(loc, info);
        }, ct);

    /// <summary>
    /// Dátový tok sa musí zatvoriť cez CloseAsync: až ten počká na záverečnú odpoveď servera (226).
    /// Bez toho by sa ďalší príkaz mohol vykonať, kým server ešte dopisuje súbor.
    /// </summary>
    private static async ValueTask CloseDataStreamAsync(Stream stream, ClientPool<AsyncFtpClient>.Lease lease)
    {
        try
        {
            if (stream is FtpDataStream fds) await fds.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            else await stream.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            lease.MarkBroken();
            throw;
        }
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var loc = RemoteLocation.Parse(path);
        var lease = await LeaseAsync(loc, ct).ConfigureAwait(false);
        try
        {
            var stream = await lease.Client.OpenRead(loc.Path, FtpDataType.Binary, 0, false, ct).ConfigureAwait(false);
            return new OwnedStream(stream, () => CloseDataStreamAsync(stream, lease), lease);
        }
        catch
        {
            lease.MarkBroken();
            lease.Dispose();
            throw;
        }
    }

    public async Task<Stream> OpenWriteAsync(string path, long? expectedLength, DateTime? modifiedUtc, CancellationToken ct = default)
    {
        var loc = RemoteLocation.Parse(path);
        var lease = await LeaseAsync(loc, ct).ConfigureAwait(false);
        try
        {
            var stream = await lease.Client.OpenWrite(loc.Path, FtpDataType.Binary, false, ct).ConfigureAwait(false);
            return new OwnedStream(stream, () => CloseDataStreamAsync(stream, lease), lease);
        }
        catch
        {
            lease.MarkBroken();
            lease.Dispose();
            throw;
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        RunAsync(path, async (c, loc) =>
        {
            await c.CreateDirectory(loc.Path, true, ct).ConfigureAwait(false);
            return true;
        }, ct);

    public Task DeleteAsync(string path, bool recycle, CancellationToken ct = default) =>
        RunAsync(path, async (c, loc) =>
        {
            if (await c.DirectoryExists(loc.Path, ct).ConfigureAwait(false))
                await c.DeleteDirectory(loc.Path, ct).ConfigureAwait(false);
            else if (await c.FileExists(loc.Path, ct).ConfigureAwait(false))
                await c.DeleteFile(loc.Path, ct).ConfigureAwait(false);
            return true;
        }, ct);

    public Task RenameAsync(string from, string to, CancellationToken ct = default)
    {
        var target = RemoteLocation.Parse(to);
        return RunAsync(from, async (c, loc) =>
        {
            if (await c.FileExists(target.Path, ct).ConfigureAwait(false))
                await c.DeleteFile(target.Path, ct).ConfigureAwait(false);
            await c.Rename(loc.Path, target.Path, ct).ConfigureAwait(false);
            return true;
        }, ct);
    }

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct = default) =>
        RunAsync(path, async (c, loc) =>
        {
            try { await c.SetModifiedTime(loc.Path, utc, ct).ConfigureAwait(false); }
            catch (FtpException) { /* server nepodporuje MFMT */ }
            return true;
        }, ct);

    public void Dispose()
    {
        foreach (var p in _pools.Values) p.Dispose();
        _pools.Clear();
    }
}
