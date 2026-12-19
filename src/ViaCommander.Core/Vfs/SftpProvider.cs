using System.Collections.Concurrent;
using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using ViaCommander.Core.Config;

namespace ViaCommander.Core.Vfs;

/// <summary>SFTP (SSH). Odtlačok kľúča servera sa overuje a pri zmene sa pripojenie vyžaduje potvrdiť.</summary>
public sealed class SftpProvider : IVfsProvider
{
    private readonly CredentialResolver _creds;
    private readonly IRemotePrompts _prompts;
    private readonly TrustStore _trust;
    private readonly ConcurrentDictionary<string, ClientPool<SftpClient>> _pools = new();

    public SftpProvider(CredentialResolver creds, IRemotePrompts prompts, TrustStore trust)
    {
        _creds = creds;
        _prompts = prompts;
        _trust = trust;
    }

    public string Name => "SFTP";
    public bool IsCaseSensitive => true;
    public bool CanHandle(string path) => path.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase);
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

    private bool CheckHostKey(RemoteLocation loc, HostKeyEventArgs e)
    {
        var fp = e.FingerPrintSHA256.StartsWith("SHA256:", StringComparison.Ordinal) ? e.FingerPrintSHA256 : "SHA256:" + e.FingerPrintSHA256;
        var known = _trust.Get("ssh", loc.Host, loc.Port);
        if (known == fp) return true;
        var ok = _prompts.ConfirmTrustAsync(
            new TrustRequest(loc.Host, loc.Port, "Kľúč servera SSH (" + e.HostKeyName + ")", fp, known is not null, known),
            CancellationToken.None).GetAwaiter().GetResult();
        if (ok) _trust.Set("ssh", loc.Host, loc.Port, fp);
        return ok;
    }

    private async Task<SftpClient> ConnectAsync(RemoteLocation loc, CancellationToken ct)
    {
        string? failure = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var cred = await _creds.GetAsync(loc, failure, ct).ConfigureAwait(false);
            var methods = new List<AuthenticationMethod>();
            if (!string.IsNullOrEmpty(cred.KeyFile))
            {
                var key = string.IsNullOrEmpty(cred.Passphrase)
                    ? new PrivateKeyFile(cred.KeyFile)
                    : new PrivateKeyFile(cred.KeyFile, cred.Passphrase);
                methods.Add(new PrivateKeyAuthenticationMethod(cred.User, key));
            }
            if (cred.Password is not null)
            {
                methods.Add(new PasswordAuthenticationMethod(cred.User, cred.Password));
                var kbd = new KeyboardInteractiveAuthenticationMethod(cred.User);
                kbd.AuthenticationPrompt += (_, e) =>
                {
                    foreach (var p in e.Prompts) p.Response = cred.Password;
                };
                methods.Add(kbd);
            }
            if (methods.Count == 0)
            {
                failure = "Chýba heslo alebo kľúč.";
                _creds.Forget(loc);
                continue;
            }

            var info = new ConnectionInfo(loc.Host, loc.Port, cred.User, methods.ToArray())
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            var client = new SftpClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            client.HostKeyReceived += (_, e) => e.CanTrust = CheckHostKey(loc, e);
            try
            {
                await Task.Run(client.Connect, ct).ConfigureAwait(false);
                return client;
            }
            catch (SshAuthenticationException ex)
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
        throw new IOException("Prihlásenie na SFTP server zlyhalo.");
    }

    private Task<ClientPool<SftpClient>.Lease> LeaseAsync(RemoteLocation loc, CancellationToken ct)
    {
        var root = loc.WithPath("/");
        var pool = _pools.GetOrAdd(loc.ConnectionKey, _ =>
            new ClientPool<SftpClient>(c => ConnectAsync(root, c), cl => cl.IsConnected));
        return pool.LeaseAsync(ct);
    }

    private static bool IsConnectionError(Exception ex) =>
        ex is SshConnectionException or SocketException or ObjectDisposedException or SshOperationTimeoutException
        || (ex is InvalidOperationException ioe && ioe.Message.Contains("connect", StringComparison.OrdinalIgnoreCase));

    private async Task<T> RunAsync<T>(string path, Func<SftpClient, RemoteLocation, T> work, CancellationToken ct)
    {
        var loc = RemoteLocation.Parse(path);
        using var lease = await LeaseAsync(loc, ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => work(lease.Client, loc), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionError(ex))
        {
            lease.MarkBroken();
            throw;
        }
    }

    // ---------- operácie ----------

    private static string PermString(SftpFileAttributes a) =>
        (a.OwnerCanRead ? "r" : "-") + (a.OwnerCanWrite ? "w" : "-");

    private static VfsEntry ToEntry(RemoteLocation loc, SftpClient client, ISftpFile f)
    {
        var isDir = f.IsDirectory;
        if (f.IsSymbolicLink)
        {
            try { isDir = client.GetAttributes(f.FullName).IsDirectory; } catch { isDir = false; }
        }
        return new VfsEntry
        {
            Name = f.Name,
            FullPath = loc.WithPath(f.FullName).ToString(),
            IsDirectory = isDir,
            Size = isDir ? -1 : f.Length,
            Modified = f.LastWriteTime,
            Attributes = PermString(f.Attributes)
        };
    }

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string directory, CancellationToken ct = default) =>
        RunAsync<IReadOnlyList<VfsEntry>>(directory, (c, loc) =>
            c.ListDirectory(loc.Path)
                .Where(f => f.Name != "." && f.Name != "..")
                .Select(f => ToEntry(loc, c, f))
                .ToList(), ct);

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default) =>
        RunAsync<VfsEntry?>(path, (c, loc) => c.Exists(loc.Path) ? ToEntry(loc, c, c.Get(loc.Path)) : null, ct);

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var loc = RemoteLocation.Parse(path);
        var lease = await LeaseAsync(loc, ct).ConfigureAwait(false);
        try
        {
            var stream = await Task.Run(() => lease.Client.OpenRead(loc.Path), ct).ConfigureAwait(false);
            return new OwnedStream(stream, lease);
        }
        catch (Exception ex)
        {
            if (IsConnectionError(ex)) lease.MarkBroken();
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
            var stream = await Task.Run(() => lease.Client.Open(loc.Path, FileMode.Create, FileAccess.Write), ct).ConfigureAwait(false);
            return new OwnedStream(stream, lease);
        }
        catch (Exception ex)
        {
            if (IsConnectionError(ex)) lease.MarkBroken();
            lease.Dispose();
            throw;
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        RunAsync(path, (c, loc) =>
        {
            // vytvorí aj chýbajúce nadradené priečinky
            var current = "";
            foreach (var part in loc.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                current += "/" + part;
                if (!c.Exists(current)) c.CreateDirectory(current);
            }
            return true;
        }, ct);

    private static void DeleteRecursive(SftpClient c, string path)
    {
        var item = c.Get(path);
        if (!item.IsDirectory || item.IsSymbolicLink)
        {
            c.DeleteFile(path);
            return;
        }
        foreach (var f in c.ListDirectory(path))
        {
            if (f.Name is "." or "..") continue;
            if (f.IsDirectory && !f.IsSymbolicLink) DeleteRecursive(c, f.FullName);
            else c.DeleteFile(f.FullName);
        }
        c.DeleteDirectory(path);
    }

    public Task DeleteAsync(string path, bool recycle, CancellationToken ct = default) =>
        RunAsync(path, (c, loc) =>
        {
            if (c.Exists(loc.Path)) DeleteRecursive(c, loc.Path);
            return true;
        }, ct);

    public Task RenameAsync(string from, string to, CancellationToken ct = default)
    {
        var target = RemoteLocation.Parse(to);
        return RunAsync(from, (c, loc) =>
        {
            if (c.Exists(target.Path)) c.DeleteFile(target.Path);
            c.RenameFile(loc.Path, target.Path);
            return true;
        }, ct);
    }

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct = default) =>
        RunAsync(path, (c, loc) =>
        {
            try { c.SetLastWriteTimeUtc(loc.Path, utc); } catch { /* server nemusí podporovať */ }
            return true;
        }, ct);

    public void Dispose()
    {
        foreach (var p in _pools.Values) p.Dispose();
        _pools.Clear();
    }
}
