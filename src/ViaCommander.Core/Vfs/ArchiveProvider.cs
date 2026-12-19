using System.Collections.Concurrent;
using System.IO.Compression;
using SharpCompress.Archives;

namespace ViaCommander.Core.Vfs;

/// <summary>
/// Archívy ako virtuálne priečinky. Čítanie: ZIP, 7z, RAR, TAR (+gz/bz2/xz). Zápis: iba ZIP.
/// Cesta má tvar  C:\dir\subor.zip|/vnutorna/cesta
/// </summary>
public sealed class ArchiveProvider : IVfsProvider
{
    private sealed record Raw(string Path, bool IsDir, long Size, DateTime? Modified);

    private sealed class ArchiveIndex
    {
        public DateTime StampUtc;
        public long Length;
        public readonly Dictionary<string, Raw> ByPath = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Dictionary<string, Raw>> Children = new(StringComparer.Ordinal);
    }

    private sealed class Session
    {
        public required string ArchivePath;
        public bool Writable;
        public bool CreateMode;
        public int Refs;
        public FileStream? Fs;
        public ZipArchive? Zip;
        public IArchive? Sharp;
        public Dictionary<string, IArchiveEntry>? SharpMap;
        /// <summary>Pri tvorbe nového ZIPu: čo sa už zapísalo (názov → je priečinok), aby sa dalo odpovedať bez čítania súboru.</summary>
        public Dictionary<string, bool>? Created;
    }

    private readonly ConcurrentDictionary<string, ArchiveIndex> _indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public string Name => "Archív";
    public bool IsCaseSensitive => true;
    public bool CanHandle(string path) => VfsPath.IsArchivePath(path);

    public bool CanWrite(string path) => ArchiveKinds.IsZipName(VfsPath.SplitArchive(path).Archive);

    public string Combine(string directory, string name)
    {
        var (archive, inner) = VfsPath.SplitArchive(directory);
        return VfsPath.MakeArchivePath(archive, inner == "/" ? "/" + name : inner + "/" + name);
    }

    public string? GetParent(string path)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        if (inner == "/") return Path.GetDirectoryName(archive); // z koreňa archívu späť do priečinka s archívom
        var i = inner.LastIndexOf('/');
        return VfsPath.MakeArchivePath(archive, i <= 0 ? "/" : inner[..i]);
    }

    public string GetName(string path)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        if (inner == "/") return Path.GetFileName(archive);
        return inner[(inner.LastIndexOf('/') + 1)..];
    }

    private static string ToEntryName(string inner) => inner.TrimStart('/');

    // ---------- index ----------

    private static string NormalizeName(string raw)
    {
        raw = raw.Replace('\\', '/');
        while (raw.StartsWith("./", StringComparison.Ordinal)) raw = raw[2..];
        return raw.Trim('/');
    }

    private static readonly string[] CompressedTar = { ".tar.gz", ".tgz", ".tar.bz2", ".tbz2", ".tar.xz", ".txz" };
    private readonly Dictionary<string, (string Temp, DateTime Stamp, long Length)> _tarCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _tarLock = new();

    /// <summary>
    /// Komprimované TAR archívy (.tar.gz, .tar.bz2, .tar.xz) sa raz rozbalia do dočasného TAR súboru,
    /// aby sa v nich dalo prechádzať a čítať s náhodným prístupom. Dočasný súbor sa zmaže pri ukončení.
    /// </summary>
    private string ResolvePhysical(string archiveFile)
    {
        var name = Path.GetFileName(archiveFile).ToLowerInvariant();
        if (!CompressedTar.Any(name.EndsWith)) return archiveFile;
        var fi = new FileInfo(archiveFile);
        lock (_tarLock)
        {
            if (_tarCache.TryGetValue(archiveFile, out var c) && c.Stamp == fi.LastWriteTimeUtc && c.Length == fi.Length && File.Exists(c.Temp))
                return c.Temp;
            var dir = Path.Combine(Path.GetTempPath(), "ViaCommander-cache");
            Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tar");
            try
            {
                using var input = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                using Stream dec = name.EndsWith(".gz") || name.EndsWith(".tgz")
                    ? new GZipStream(input, CompressionMode.Decompress)
                    : name.EndsWith(".bz2") || name.EndsWith(".tbz2")
                        ? SharpCompress.Compressors.BZip2.BZip2Stream.Create(input, SharpCompress.Compressors.CompressionMode.Decompress, false, false, false)
                        : new SharpCompress.Compressors.Xz.XZStream(input);
                dec.CopyTo(output);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }
            if (_tarCache.TryGetValue(archiveFile, out var old)) { try { File.Delete(old.Temp); } catch { } }
            _tarCache[archiveFile] = (temp, fi.LastWriteTimeUtc, fi.Length);
            return temp;
        }
    }

    private IEnumerable<Raw> EnumerateRaw(string archiveFile)
    {
        if (ArchiveKinds.IsZipName(archiveFile))
        {
            using var fs = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var za = new ZipArchive(fs, ZipArchiveMode.Read);
            foreach (var e in za.Entries)
            {
                var isDir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                yield return new Raw(NormalizeName(e.FullName), isDir, isDir ? -1 : e.Length, e.LastWriteTime.LocalDateTime);
            }
        }
        else
        {
            using var fs = new FileStream(ResolvePhysical(archiveFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var arc = ArchiveFactory.OpenArchive(fs);
            foreach (var e in arc.Entries)
            {
                if (e.Key is null) continue;
                yield return new Raw(NormalizeName(e.Key), e.IsDirectory, e.IsDirectory ? -1 : e.Size, e.LastModifiedTime);
            }
        }
    }

    private ArchiveIndex GetIndex(string archiveFile)
    {
        var fi = new FileInfo(archiveFile);
        if (!fi.Exists) throw new FileNotFoundException("Archív neexistuje.", archiveFile);
        if (_indexes.TryGetValue(archiveFile, out var cached) &&
            cached.StampUtc == fi.LastWriteTimeUtc && cached.Length == fi.Length)
            return cached;

        var idx = new ArchiveIndex { StampUtc = fi.LastWriteTimeUtc, Length = fi.Length };
        idx.Children[""] = new Dictionary<string, Raw>(StringComparer.Ordinal);

        void AddDir(string dirPath, DateTime? modified)
        {
            if (dirPath.Length == 0 || idx.ByPath.ContainsKey(dirPath)) return;
            var slash = dirPath.LastIndexOf('/');
            var parent = slash < 0 ? "" : dirPath[..slash];
            AddDir(parent, null);
            var raw = new Raw(dirPath, true, -1, modified);
            idx.ByPath[dirPath] = raw;
            if (!idx.Children.TryGetValue(parent, out var list))
                idx.Children[parent] = list = new Dictionary<string, Raw>(StringComparer.Ordinal);
            list[dirPath[(slash + 1)..]] = raw;
            if (!idx.Children.ContainsKey(dirPath))
                idx.Children[dirPath] = new Dictionary<string, Raw>(StringComparer.Ordinal);
        }

        try
        {
            foreach (var r in EnumerateRaw(archiveFile))
            {
                if (r.Path.Length == 0) continue;
                if (r.IsDir) { AddDir(r.Path, r.Modified); continue; }
                var slash = r.Path.LastIndexOf('/');
                var parent = slash < 0 ? "" : r.Path[..slash];
                AddDir(parent, null);
                idx.ByPath[r.Path] = r;
                idx.Children[parent][r.Path[(slash + 1)..]] = r;
            }
        }
        catch (InvalidDataException ex)
        {
            throw new IOException("Archív je poškodený alebo ho nie je možné prečítať: " + ex.Message, ex);
        }

        _indexes[archiveFile] = idx;
        return idx;
    }

    private void Invalidate(string archiveFile) => _indexes.TryRemove(archiveFile, out _);

    private VfsEntry ToEntry(string archive, Raw r) => new()
    {
        Name = r.Path[(r.Path.LastIndexOf('/') + 1)..],
        FullPath = VfsPath.MakeArchivePath(archive, "/" + r.Path),
        IsDirectory = r.IsDir,
        Size = r.IsDir ? -1 : r.Size,
        Modified = r.Modified,
        Attributes = ""
    };

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string directory, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<VfsEntry>>(() =>
        {
            var (archive, inner) = VfsPath.SplitArchive(directory);
            lock (_lock)
            {
                if (_sessions.TryGetValue(archive, out var ws) && ws.CreateMode)
                    throw new IOException("Archív sa práve vytvára, počkajte na dokončenie operácie.");
            }
            var idx = GetIndex(archive);
            var key = ToEntryName(inner);
            if (!idx.Children.TryGetValue(key, out var children))
                throw new DirectoryNotFoundException("Priečinok v archíve neexistuje: " + inner);
            return children.Values.Select(r => ToEntry(archive, r)).ToList();
        }, ct);

    private static VfsEntry? StatFromSession(Session s, string archive, string fullPath, string name)
    {
        var leaf = name[(name.LastIndexOf('/') + 1)..];
        if (s.CreateMode)
        {
            return s.Created!.TryGetValue(name, out var isDir)
                ? new VfsEntry { Name = leaf, FullPath = fullPath, IsDirectory = isDir, Size = -1, Modified = DateTime.Now }
                : null;
        }
        var e = s.Zip!.GetEntry(name);
        if (e is not null) return new VfsEntry { Name = leaf, FullPath = fullPath, IsDirectory = false, Size = e.Length, Modified = e.LastWriteTime.LocalDateTime };
        var prefix = name + "/";
        if (s.Zip.Entries.Any(x => x.FullName.StartsWith(prefix, StringComparison.Ordinal)))
            return new VfsEntry { Name = leaf, FullPath = fullPath, IsDirectory = true };
        return null;
    }

    private static void RememberCreated(Session s, string name, bool isDir)
    {
        if (s.Created is null) return;
        s.Created[name] = isDir;
        var i = name.LastIndexOf('/');
        while (i > 0)
        {
            name = name[..i];
            s.Created.TryAdd(name, true);
            i = name.LastIndexOf('/');
        }
    }

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default) =>
        Task.Run<VfsEntry?>(() =>
        {
            var (archive, inner) = VfsPath.SplitArchive(path);
            if (!File.Exists(archive)) return null;
            if (inner == "/")
                return new VfsEntry { Name = Path.GetFileName(archive), FullPath = path, IsDirectory = true };
            Session? ws;
            lock (_lock) _sessions.TryGetValue(archive, out ws);
            if (ws is { Writable: true }) return StatFromSession(ws, archive, path, ToEntryName(inner));
            var idx = GetIndex(archive);
            return idx.ByPath.TryGetValue(ToEntryName(inner), out var r) ? ToEntry(archive, r) : null;
        }, ct);

    // ---------- relácie (otvorený archív počas dávky) ----------

    private Session Acquire(string archiveFile, bool write)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(archiveFile, out var existing))
            {
                if (write && !existing.Writable)
                    throw new InvalidOperationException("Archív je práve otvorený iba na čítanie.");
                if (!write && existing.CreateMode)
                    throw new NotSupportedException("Z práve vytváraného archívu sa nedá čítať.");
                existing.Refs++;
                return existing;
            }

            var s = new Session { ArchivePath = archiveFile, Writable = write, Refs = 1 };
            if (write)
            {
                if (!ArchiveKinds.IsZipName(archiveFile))
                    throw new NotSupportedException("Zápis je podporovaný iba do ZIP archívov.");
                var fi = new FileInfo(archiveFile);
                if (fi.Exists && fi.Length > 0)
                {
                    s.Fs = new FileStream(archiveFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                    s.Zip = new ZipArchive(s.Fs, ZipArchiveMode.Update);
                }
                else
                {
                    var dir = Path.GetDirectoryName(archiveFile);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    s.CreateMode = true;
                    s.Created = new Dictionary<string, bool>(StringComparer.Ordinal);
                    s.Fs = new FileStream(archiveFile, FileMode.Create, FileAccess.Write, FileShare.None);
                    s.Zip = new ZipArchive(s.Fs, ZipArchiveMode.Create);
                }
            }
            else if (ArchiveKinds.IsZipName(archiveFile))
            {
                s.Fs = new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                s.Zip = new ZipArchive(s.Fs, ZipArchiveMode.Read);
            }
            else
            {
                s.Fs = new FileStream(ResolvePhysical(archiveFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                s.Sharp = ArchiveFactory.OpenArchive(s.Fs);
                s.SharpMap = new Dictionary<string, IArchiveEntry>(StringComparer.Ordinal);
                foreach (var e in s.Sharp.Entries)
                    if (!e.IsDirectory && e.Key is not null)
                        s.SharpMap[NormalizeName(e.Key)] = e;
            }
            _sessions[archiveFile] = s;
            return s;
        }
    }

    private void Release(Session s)
    {
        lock (_lock)
        {
            if (--s.Refs > 0) return;
            _sessions.Remove(s.ArchivePath);
        }
        try { s.Zip?.Dispose(); } finally
        {
            try { s.Sharp?.Dispose(); } finally { s.Fs?.Dispose(); }
        }
        if (s.Writable) Invalidate(s.ArchivePath);
    }

    private sealed class Releaser : IDisposable
    {
        private readonly ArchiveProvider _owner;
        private Session? _session;
        public Releaser(ArchiveProvider owner, Session s) { _owner = owner; _session = s; }
        public void Dispose()
        {
            var s = Interlocked.Exchange(ref _session, null);
            if (s is not null) _owner.Release(s);
        }
    }

    public IDisposable BeginBatch(string path, bool write)
    {
        var (archive, _) = VfsPath.SplitArchive(path);
        return new Releaser(this, Acquire(archive, write));
    }

    // ---------- čítanie / zápis ----------

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        var name = ToEntryName(inner);
        var session = Acquire(archive, false);
        try
        {
            Stream stream;
            if (session.Zip is not null)
            {
                var entry = session.Zip.GetEntry(name) ?? throw new FileNotFoundException("Súbor v archíve neexistuje.", inner);
                stream = entry.Open();
            }
            else
            {
                if (session.SharpMap is null || !session.SharpMap.TryGetValue(name, out var e))
                    throw new FileNotFoundException("Súbor v archíve neexistuje.", inner);
                stream = e.OpenEntryStream();
            }
            return Task.FromResult<Stream>(new OwnedStream(stream, new Releaser(this, session)));
        }
        catch (InvalidDataException ex)
        {
            Release(session);
            throw new IOException("Súbor v archíve sa nedá prečítať (heslo alebo poškodenie): " + ex.Message, ex);
        }
        catch
        {
            Release(session);
            throw;
        }
    }

    private static DateTimeOffset ClampZipTime(DateTime utc)
    {
        var local = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var min = new DateTime(1980, 1, 1);
        var max = new DateTime(2107, 12, 31);
        if (local < min) local = min;
        if (local > max) local = max;
        return new DateTimeOffset(local);
    }

    public Task<Stream> OpenWriteAsync(string path, long? expectedLength, DateTime? modifiedUtc, CancellationToken ct = default)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        var name = ToEntryName(inner);
        var session = Acquire(archive, true);
        try
        {
            if (!session.CreateMode) session.Zip!.GetEntry(name)?.Delete(); // prepísanie
            var entry = session.Zip!.CreateEntry(name, CompressionLevel.Optimal);
            RememberCreated(session, name, false);
            if (modifiedUtc is { } m) entry.LastWriteTime = ClampZipTime(m);
            return Task.FromResult<Stream>(new OwnedStream(entry.Open(), new Releaser(this, session)));
        }
        catch
        {
            Release(session);
            throw;
        }
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        var name = ToEntryName(inner);
        if (name.Length == 0) return Task.CompletedTask;
        var session = Acquire(archive, true);
        try
        {
            if (session.CreateMode || session.Zip!.GetEntry(name + "/") is null)
                session.Zip!.CreateEntry(name + "/");
            RememberCreated(session, name, true);
        }
        finally { Release(session); }
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, bool recycle, CancellationToken ct = default)
    {
        var (archive, inner) = VfsPath.SplitArchive(path);
        var name = ToEntryName(inner);
        if (name.Length == 0) throw new NotSupportedException("Koreň archívu sa nedá zmazať.");
        var session = Acquire(archive, true);
        try
        {
            if (session.CreateMode) throw new NotSupportedException("Z práve vytváraného archívu sa nedá mazať.");
            var victims = session.Zip!.Entries
                .Where(e => e.FullName == name || e.FullName == name + "/" || e.FullName.StartsWith(name + "/", StringComparison.Ordinal))
                .ToList();
            foreach (var e in victims) e.Delete();
        }
        finally { Release(session); }
        return Task.CompletedTask;
    }

    public Task RenameAsync(string from, string to, CancellationToken ct = default) =>
        throw new NotSupportedException("Premenovanie priamo v archíve nie je podporované. Použite kopírovanie.");

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct = default) => Task.CompletedTask;

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var s in _sessions.Values)
            {
                try { s.Zip?.Dispose(); } catch { }
                try { s.Sharp?.Dispose(); } catch { }
                try { s.Fs?.Dispose(); } catch { }
            }
            _sessions.Clear();
        }
        lock (_tarLock)
        {
            foreach (var c in _tarCache.Values)
            {
                try { File.Delete(c.Temp); } catch { }
            }
            _tarCache.Clear();
        }
    }
}
