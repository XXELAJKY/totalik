using ViaCommander.Core.Operations;

namespace ViaCommander.Core.Vfs;

/// <summary>Lokálny súborový systém.</summary>
public sealed class LocalProvider : IVfsProvider
{
    private readonly IRecycleBin _recycleBin;

    public LocalProvider(IRecycleBin? recycleBin = null)
    {
        _recycleBin = recycleBin ?? RecycleBin.CreateDefault();
    }

    public string Name => "Lokálny disk";
    public bool IsCaseSensitive => !OperatingSystem.IsWindows();

    public bool CanHandle(string path) => !VfsPath.IsRemote(path) && !VfsPath.IsArchivePath(path);
    public bool CanWrite(string path) => true;

    public string Combine(string directory, string name) => Path.Combine(directory, name);

    public string? GetParent(string path)
    {
        var trimmed = path.Length > 1 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
        if (trimmed.Length == 0) return null;
        var root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrEmpty(root) && string.Equals(root.TrimEnd('\\', '/'), trimmed.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.GetDirectoryName(trimmed);
    }

    public string GetName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    public static string AttributesToString(FileAttributes a)
    {
        var s = "";
        if ((a & FileAttributes.ReadOnly) != 0) s += "r";
        if ((a & FileAttributes.Archive) != 0) s += "a";
        if ((a & FileAttributes.Hidden) != 0) s += "h";
        if ((a & FileAttributes.System) != 0) s += "s";
        return s;
    }

    private static VfsEntry ToEntry(FileSystemInfo fi)
    {
        var isDir = (fi.Attributes & FileAttributes.Directory) != 0;
        long size = -1;
        if (!isDir && fi is FileInfo f)
        {
            try { size = f.Length; } catch { size = -1; }
        }
        DateTime? modified = null;
        try { modified = fi.LastWriteTime; } catch { }
        return new VfsEntry
        {
            Name = fi.Name,
            FullPath = fi.FullName,
            IsDirectory = isDir,
            Size = size,
            Modified = modified,
            Attributes = AttributesToString(fi.Attributes)
        };
    }

    public Task<IReadOnlyList<VfsEntry>> ListAsync(string directory, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<VfsEntry>>(() =>
        {
            var dir = new DirectoryInfo(directory);
            if (!dir.Exists) throw new DirectoryNotFoundException($"Priečinok neexistuje: {directory}");
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false
            };
            var list = new List<VfsEntry>();
            foreach (var fi in dir.EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                list.Add(ToEntry(fi));
            }
            return list;
        }, ct);

    public Task<VfsEntry?> StatAsync(string path, CancellationToken ct = default) =>
        Task.Run<VfsEntry?>(() =>
        {
            if (Directory.Exists(path)) return ToEntry(new DirectoryInfo(path));
            if (File.Exists(path)) return ToEntry(new FileInfo(path));
            return null;
        }, ct);

    public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) =>
        Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan));

    public Task<Stream> OpenWriteAsync(string path, long? expectedLength, DateTime? modifiedUtc, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Create, FileAccess.Write,
            FileShare.None, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan));
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        Directory.CreateDirectory(path);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, bool recycle, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) return;
            if (recycle && _recycleBin.IsAvailable)
            {
                _recycleBin.MoveToRecycleBin(path, isDir);
                return;
            }
            if (isDir)
            {
                ClearReadOnly(path);
                Directory.Delete(path, true);
            }
            else
            {
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
        }, ct);

    private static void ClearReadOnly(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                var a = File.GetAttributes(f);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
            }
            catch { /* ak sa nepodarí, zlyhá až samotné mazanie so zrozumiteľnou chybou */ }
        }
    }

    public Task RenameAsync(string from, string to, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to, overwrite: true);
        }, ct);

    public Task SetModifiedAsync(string path, DateTime utc, CancellationToken ct = default)
    {
        try
        {
            if (Directory.Exists(path)) Directory.SetLastWriteTimeUtc(path, utc);
            else File.SetLastWriteTimeUtc(path, utc);
        }
        catch { /* čas zmeny nie je kritický */ }
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
