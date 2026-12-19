using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using ViaCommander.Core.Config;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tools;

/// <summary>Maska súborov v štýle Total Commandera: "*.txt;*.log|*.tmp" (za znakom | sú vylúčené masky).</summary>
public sealed class WildcardMask
{
    private readonly List<Regex> _include = new();
    private readonly List<Regex> _exclude = new();

    private WildcardMask() { }

    public static WildcardMask Parse(string? text)
    {
        var mask = new WildcardMask();
        text = string.IsNullOrWhiteSpace(text) ? "*" : text.Trim();
        var halves = text.Split('|', 2);
        foreach (var p in Split(halves[0])) mask._include.Add(ToRegex(p));
        if (halves.Length > 1)
            foreach (var p in Split(halves[1])) mask._exclude.Add(ToRegex(p));
        if (mask._include.Count == 0) mask._include.Add(ToRegex("*"));
        return mask;
    }

    private static IEnumerable<string> Split(string s) =>
        s.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Regex ToRegex(string pattern)
    {
        if (pattern == "*.*") pattern = "*";
        var sb = new StringBuilder("^");
        foreach (var ch in pattern)
        {
            sb.Append(ch switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(ch.ToString())
            });
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    public bool IsMatch(string name) =>
        _include.Any(r => r.IsMatch(name)) && !_exclude.Any(r => r.IsMatch(name));
}

/// <summary>Rozpoznanie kódovania textu (BOM, UTF-8, inak Windows-1250 pre slovenčinu/češtinu).</summary>
public static class TextDecoding
{
    static TextDecoding() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding Detect(ReadOnlySpan<byte> sample, out int bomLength)
    {
        bomLength = 0;
        if (sample.Length >= 4 && sample[0] == 0xFF && sample[1] == 0xFE && sample[2] == 0 && sample[3] == 0) { bomLength = 4; return new UTF32Encoding(false, true); }
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF) { bomLength = 3; return new UTF8Encoding(false); }
        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE) { bomLength = 2; return Encoding.Unicode; }
        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF) { bomLength = 2; return Encoding.BigEndianUnicode; }

        // UTF-16 bez BOM: veľa núl na párnych alebo nepárnych pozíciách
        if (sample.Length >= 8)
        {
            int even = 0, odd = 0;
            for (var i = 0; i < sample.Length; i++)
                if (sample[i] == 0) { if ((i & 1) == 0) even++; else odd++; }
            if (odd > sample.Length / 4 && even == 0) return Encoding.Unicode;
            if (even > sample.Length / 4 && odd == 0) return Encoding.BigEndianUnicode;
        }

        // platné UTF-8? (posledné neúplné sekvencie sa odrežú)
        var len = sample.Length;
        var cut = 0;
        while (cut < 3 && len - cut > 0 && (sample[len - cut - 1] & 0xC0) == 0x80) cut++;
        if (cut < 3 && len - cut > 0 && sample[len - cut - 1] >= 0xC0) cut++;
        try
        {
            new UTF8Encoding(false, true).GetCharCount(sample[..(len - cut)]);
            return new UTF8Encoding(false);
        }
        catch (ArgumentException)
        {
            return Encoding.GetEncoding(1250);
        }
    }

    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 2 && ((sample[0] == 0xFF && sample[1] == 0xFE) || (sample[0] == 0xFE && sample[1] == 0xFF)))
            return false; // UTF-16 s BOM
        var enc = Detect(sample, out _);
        if (enc.CodePage is 1200 or 1201 or 12000) return false;
        foreach (var b in sample) if (b == 0) return true;
        return false;
    }
}

public static class HexFormatter
{
    /// <summary>Hexadecimálny výpis po 16 bajtoch: adresa, bajty, ASCII.</summary>
    public static string Format(ReadOnlySpan<byte> data, long startOffset = 0)
    {
        var sb = new StringBuilder(data.Length * 4);
        for (var i = 0; i < data.Length; i += 16)
        {
            sb.Append((startOffset + i).ToString("X8")).Append("  ");
            var n = Math.Min(16, data.Length - i);
            for (var j = 0; j < 16; j++)
            {
                if (j < n) sb.Append(data[i + j].ToString("X2")).Append(' ');
                else sb.Append("   ");
                if (j == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (var j = 0; j < n; j++)
            {
                var b = data[i + j];
                sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            }
            sb.Append('|').Append('\n');
        }
        return sb.ToString();
    }
}

public sealed class SearchCriteria
{
    public required string RootPath { get; init; }
    public string NameMask { get; init; } = "*";
    public string? Text { get; init; }
    public bool TextCaseSensitive { get; init; }
    public bool Recursive { get; init; } = true;
    public bool SearchInArchives { get; init; }
    public bool SearchBinaryFiles { get; init; }
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTime? ModifiedFrom { get; init; }
    public DateTime? ModifiedTo { get; init; }
    public long MaxTextFileBytes { get; init; } = 512L * 1024 * 1024;
}

public sealed record SearchHit(VfsEntry Entry, int? LineNumber, string? Snippet);

public sealed class FileSearcher
{
    private readonly VfsRouter _vfs;
    public FileSearcher(VfsRouter vfs) => _vfs = vfs;

    public async IAsyncEnumerable<SearchHit> SearchAsync(SearchCriteria c, IProgress<string>? currentDirectory = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var mask = WildcardMask.Parse(c.NameMask);
        var stack = new Stack<string>();
        stack.Push(c.RootPath);
        var hasText = !string.IsNullOrEmpty(c.Text);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            currentDirectory?.Report(dir);
            IReadOnlyList<VfsEntry> entries;
            try { entries = await _vfs.ListAsync(dir, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { continue; } // nedostupný priečinok sa preskočí

            foreach (var e in entries.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (e.IsDirectory)
                {
                    if (c.Recursive) stack.Push(e.FullPath);
                    if (!hasText && mask.IsMatch(e.Name) && PassesFilters(e, c, isDir: true))
                        yield return new SearchHit(e, null, null);
                    continue;
                }

                if (c.SearchInArchives && c.Recursive && e.IsArchive && !VfsPath.IsRemote(e.FullPath) && !VfsPath.IsArchivePath(e.FullPath))
                    stack.Push(VfsPath.MakeArchivePath(e.FullPath, "/"));

                if (!mask.IsMatch(e.Name) || !PassesFilters(e, c, isDir: false)) continue;
                if (!hasText)
                {
                    yield return new SearchHit(e, null, null);
                    continue;
                }
                if (e.Size > c.MaxTextFileBytes) continue;
                (int Line, string Snippet)? match = null;
                try { match = await FindTextAsync(e, c, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch { /* nečitateľný súbor sa preskočí */ }
                if (match is { } m) yield return new SearchHit(e, m.Line, m.Snippet);
            }
        }
    }

    private static bool PassesFilters(VfsEntry e, SearchCriteria c, bool isDir)
    {
        if (isDir && (c.MinSize is not null || c.MaxSize is not null)) return false;
        if (!isDir)
        {
            if (c.MinSize is { } min && e.Size >= 0 && e.Size < min) return false;
            if (c.MaxSize is { } max && e.Size > max) return false;
        }
        if (c.ModifiedFrom is { } from && e.Modified is { } m1 && m1 < from) return false;
        if (c.ModifiedTo is { } to && e.Modified is { } m2 && m2 > to) return false;
        return true;
    }

    private static bool Analyze(byte[] head, int read, bool searchBinary, out Encoding encoding, out int bom)
    {
        var sample = head.AsSpan(0, read);
        encoding = TextDecoding.Detect(sample, out bom);
        return searchBinary || !TextDecoding.LooksBinary(sample);
    }

    private async Task<(int, string)?> FindTextAsync(VfsEntry e, SearchCriteria c, CancellationToken ct)
    {
        var provider = _vfs.For(e.FullPath);
        using var batch = provider.BeginBatch(e.FullPath, false);
        await using var stream = await provider.OpenReadAsync(e.FullPath, ct).ConfigureAwait(false);

        var head = new byte[8192];
        var read = 0;
        while (read < head.Length)
        {
            var n = await stream.ReadAsync(head.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        if (!Analyze(head, read, c.SearchBinaryFiles, out var encoding, out var bom)) return null;

        // zvyšok čítame ako pokračovanie: najprv už načítaná hlavička, potom zvyšok streamu
        using var combined = new ConcatStream(new MemoryStream(head, bom, read - bom, false), stream);
        using var reader = new StreamReader(combined, encoding, false, 1 << 16);
        var cmp = c.TextCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var lineNo = 0;
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            lineNo++;
            if (line.Contains(c.Text!, cmp))
                return (lineNo, line.Length > 200 ? line[..200] : line);
        }
        return null;
    }

    private sealed class ConcatStream : Stream
    {
        private readonly Stream _first;
        private readonly Stream _second;
        private bool _firstDone;
        public ConcatStream(Stream first, Stream second) { _first = first; _second = second; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_firstDone)
            {
                var n = _first.Read(buffer, offset, count);
                if (n > 0) return n;
                _firstDone = true;
            }
            return _second.Read(buffer, offset, count);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_firstDone)
            {
                var n = await _first.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n > 0) return n;
                _firstDone = true;
            }
            return await _second.ReadAsync(buffer, ct).ConfigureAwait(false);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _first.Dispose(); // druhý stream vlastní volajúci
            base.Dispose(disposing);
        }
    }
}

public static class DirectoryComparer
{
    /// <summary>
    /// Označí súbory, ktoré v druhom paneli chýbajú alebo sú novšie (ako „Porovnať adresáre“ v Total Commanderi).
    /// Pri rovnakom čase a odlišnej veľkosti sa označia oba.
    /// </summary>
    public static (HashSet<string> Left, HashSet<string> Right) Compare(IEnumerable<VfsEntry> left, IEnumerable<VfsEntry> right)
    {
        var l = left.Where(e => !e.IsDirectory && !e.IsParentLink).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var r = right.Where(e => !e.IsDirectory && !e.IsParentLink).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var markL = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var markR = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, le) in l)
        {
            if (!r.TryGetValue(name, out var re)) { markL.Add(name); continue; }
            if (le.Modified is { } lm && re.Modified is { } rm)
            {
                var diff = (lm - rm).TotalSeconds;
                if (diff > 2) markL.Add(name);
                else if (diff < -2) markR.Add(name);
                else if (le.Size != re.Size) { markL.Add(name); markR.Add(name); }
            }
            else if (le.Size != re.Size) { markL.Add(name); markR.Add(name); }
        }
        foreach (var name in r.Keys)
            if (!l.ContainsKey(name)) markR.Add(name);
        return (markL, markR);
    }
}

public static class DirectorySizeCalculator
{
    public static async Task<long> ComputeAsync(VfsRouter vfs, string path, IProgress<long>? progress, CancellationToken ct)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            IReadOnlyList<VfsEntry> entries;
            try { entries = await vfs.ListAsync(dir, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { continue; }
            foreach (var e in entries)
            {
                if (e.IsDirectory) stack.Push(e.FullPath);
                else if (e.Size > 0) total += e.Size;
            }
            progress?.Report(total);
        }
        return total;
    }
}

public static class SizeFormatter
{
    public static string Format(long bytes)
    {
        if (bytes < 0) return "";
        string[] units = { "B", "kB", "MB", "GB", "TB" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        var culture = new System.Globalization.CultureInfo("sk-SK");
        return i == 0 ? $"{bytes} B" : v.ToString(v >= 100 ? "0" : "0.##", culture) + " " + units[i];
    }
}

public static class ErrorLog
{
    public static void Write(Exception ex, string? context = null)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(AppPaths.ErrorLog,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}\n{ex}\n\n", Encoding.UTF8);
        }
        catch { /* logovanie nesmie spôsobiť ďalšiu chybu */ }
    }
}
