namespace ViaCommander.Core.Vfs;

public interface IVfsProvider : IDisposable
{
    string Name { get; }
    bool CanHandle(string path);
    bool IsCaseSensitive { get; }

    string Combine(string directory, string name);
    /// <summary>Nadradený priečinok, alebo null ak ide o koreň.</summary>
    string? GetParent(string path);
    string GetName(string path);

    bool CanWrite(string path);

    Task<IReadOnlyList<VfsEntry>> ListAsync(string directory, CancellationToken ct = default);
    Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default);
    Task<Stream> OpenReadAsync(string path, CancellationToken ct = default);

    /// <summary>Vytvorí (alebo prepíše) súbor. Stream sa MUSÍ zatvoriť (await using).</summary>
    Task<Stream> OpenWriteAsync(string path, long? expectedLength, DateTime? modifiedUtc, CancellationToken ct = default);

    Task CreateDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>Zmaže súbor alebo celý priečinok. recycle = presun do koša (iba lokálne).</summary>
    Task DeleteAsync(string path, bool recycle, CancellationToken ct = default);

    /// <summary>Premenovanie/presun v rámci jedného providera.</summary>
    Task RenameAsync(string from, string to, CancellationToken ct = default);

    Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct = default);

    /// <summary>
    /// Označí začiatok dávky operácií nad jedným archívom/spojením, aby sa držalo otvorené.
    /// </summary>
    IDisposable BeginBatch(string path, bool write) => NullDisposable.Instance;
}

internal sealed class NullDisposable : IDisposable
{
    public static readonly NullDisposable Instance = new();
    public void Dispose() { }
}

/// <summary>Stream, ktorý po zatvorení uvoľní pridružené zdroje (archív, pripojenie…).</summary>
public sealed class OwnedStream : Stream
{
    private readonly Stream _inner;
    private readonly Func<ValueTask>? _closeAsync;
    private IDisposable[]? _owners;

    public OwnedStream(Stream inner, params IDisposable[] owners)
    {
        _inner = inner;
        _owners = owners;
    }

    /// <summary>closeAsync: vlastné asynchrónne zatvorenie (napr. FTP musí počkať na odpoveď servera).</summary>
    public OwnedStream(Stream inner, Func<ValueTask> closeAsync, params IDisposable[] owners) : this(inner, owners)
    {
        _closeAsync = closeAsync;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => _inner.Read(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.ReadAsync(buffer, offset, count, ct);
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);

    private void ReleaseOwners()
    {
        var owners = Interlocked.Exchange(ref _owners, null);
        if (owners is null) return;
        foreach (var o in Enumerable.Reverse(owners))
        {
            try { o.Dispose(); } catch { /* uvoľnenie nesmie zhodiť operáciu */ }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _inner.Dispose(); }
            finally { ReleaseOwners(); }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (_closeAsync is not null) await _closeAsync().ConfigureAwait(false);
            else await _inner.DisposeAsync().ConfigureAwait(false);
        }
        finally { ReleaseOwners(); }
        GC.SuppressFinalize(this);
    }
}
