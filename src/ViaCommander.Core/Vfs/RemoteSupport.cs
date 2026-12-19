using System.Collections.Concurrent;
using ViaCommander.Core.Config;

namespace ViaCommander.Core.Vfs;

public sealed record RemoteCredentials(string User, string? Password, string? KeyFile = null, string? Passphrase = null);

public sealed record TrustRequest(string Host, int Port, string Kind, string Fingerprint, bool Changed, string? PreviousFingerprint);

/// <summary>Dialógy, ktoré musí zobraziť používateľské rozhranie (jadro nezobrazuje nič samo).</summary>
public interface IRemotePrompts
{
    /// <summary>Vypýta meno a heslo. Vráti null, ak používateľ zruší.</summary>
    Task<RemoteCredentials?> RequestCredentialsAsync(RemoteLocation location, string? failureMessage, CancellationToken ct);

    /// <summary>Nový alebo zmenený kľúč servera/certifikát. true = dôverovať.</summary>
    Task<bool> ConfirmTrustAsync(TrustRequest request, CancellationToken ct);

    /// <summary>Pripojenie cez nešifrované FTP. true = pokračovať.</summary>
    Task<bool> ConfirmInsecureFtpAsync(RemoteLocation location, CancellationToken ct);
}

/// <summary>Náhrada pre testy a prostredia bez UI: nič nepovolí.</summary>
public sealed class DenyAllPrompts : IRemotePrompts
{
    public Task<RemoteCredentials?> RequestCredentialsAsync(RemoteLocation location, string? failureMessage, CancellationToken ct) =>
        Task.FromResult<RemoteCredentials?>(null);
    public Task<bool> ConfirmTrustAsync(TrustRequest request, CancellationToken ct) => Task.FromResult(false);
    public Task<bool> ConfirmInsecureFtpAsync(RemoteLocation location, CancellationToken ct) => Task.FromResult(false);
}

public sealed class CredentialResolver
{
    private readonly ConnectionStore? _store;
    private readonly IRemotePrompts _prompts;
    private readonly ConcurrentDictionary<string, RemoteCredentials> _session = new();

    public CredentialResolver(ConnectionStore? store, IRemotePrompts prompts)
    {
        _store = store;
        _prompts = prompts;
    }

    public async Task<RemoteCredentials> GetAsync(RemoteLocation loc, string? failure, CancellationToken ct)
    {
        if (failure is null && _session.TryGetValue(loc.ConnectionKey, out var cached)) return cached;

        if (failure is null && _store is not null)
        {
            var profile = _store.Find(loc);
            if (profile is not null)
            {
                var pwd = _store.GetPassword(profile);
                if (pwd is not null || !string.IsNullOrEmpty(profile.KeyFile))
                {
                    var c = new RemoteCredentials(profile.User, pwd, profile.KeyFile, null);
                    _session[loc.ConnectionKey] = c;
                    return c;
                }
            }
        }

        var entered = await _prompts.RequestCredentialsAsync(loc, failure, ct).ConfigureAwait(false);
        if (entered is null) throw new OperationCanceledException("Prihlásenie bolo zrušené.");
        _session[loc.ConnectionKey] = entered;
        return entered;
    }

    public void Forget(RemoteLocation loc) => _session.TryRemove(loc.ConnectionKey, out _);

    public void ForgetAll() => _session.Clear();
}

/// <summary>Malý fond pripojení: jedno pripojenie smie naraz používať jediná operácia.</summary>
internal sealed class ClientPool<T> : IDisposable where T : class, IDisposable
{
    private readonly Func<CancellationToken, Task<T>> _factory;
    private readonly Func<T, bool> _isAlive;
    private readonly SemaphoreSlim _gate;
    private readonly Stack<T> _idle = new();
    private bool _disposed;

    public ClientPool(Func<CancellationToken, Task<T>> factory, Func<T, bool> isAlive, int max = 3)
    {
        _factory = factory;
        _isAlive = isAlive;
        _gate = new SemaphoreSlim(max, max);
    }

    public sealed class Lease : IDisposable
    {
        private readonly ClientPool<T> _pool;
        private int _released;
        public T Client { get; }
        public bool Broken { get; private set; }

        internal Lease(ClientPool<T> pool, T client) { _pool = pool; Client = client; }

        public void MarkBroken() => Broken = true;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) _pool.Return(this);
        }
    }

    public async Task<Lease> LeaseAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_idle)
            {
                while (_idle.Count > 0)
                {
                    var c = _idle.Pop();
                    if (_isAlive(c)) return new Lease(this, c);
                    try { c.Dispose(); } catch { }
                }
            }
            var created = await _factory(ct).ConfigureAwait(false);
            return new Lease(this, created);
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    private void Return(Lease lease)
    {
        try
        {
            if (lease.Broken || _disposed || !_isAlive(lease.Client))
            {
                try { lease.Client.Dispose(); } catch { }
            }
            else
            {
                lock (_idle) _idle.Push(lease.Client);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_idle)
        {
            while (_idle.Count > 0)
            {
                try { _idle.Pop().Dispose(); } catch { }
            }
        }
    }
}
