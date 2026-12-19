using System.Text;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

public class SearchTests
{
    private static async Task<List<SearchHit>> Run(VfsRouter vfs, SearchCriteria c)
    {
        var list = new List<SearchHit>();
        await foreach (var h in new FileSearcher(vfs).SearchAsync(c)) list.Add(h);
        return list;
    }

    private static TempDir Fixture()
    {
        var t = new TempDir();
        t.File("a/report.txt", "Pacient: Novák\nDiagnóza: kontrola\n");
        t.File("a/b/note.log", "nič zaujímavé\nNovák sa vrátil\n");
        t.File("a/b/old.txt", "Žltý koník, Ľudovít\n", Encoding.GetEncoding(1250));
        t.File("a/wide.txt", "Unicode Novák text\n", Encoding.Unicode);
        t.Bytes("a/data.bin", 4000, 2);
        t.File("a/big.dat", new string('x', 5000));
        t.File("a/b/c/deep.txt", "hlboko");
        return t;
    }

    [Fact]
    public async Task Search_by_mask_recursive()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var hits = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), NameMask = "*.txt" });
        Assert.Equal(new[] { "deep.txt", "old.txt", "report.txt", "wide.txt" }, hits.Select(h => h.Entry.Name).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task Search_non_recursive()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var hits = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), NameMask = "*.txt", Recursive = false });
        Assert.DoesNotContain(hits, h => h.Entry.Name == "deep.txt");
        Assert.Contains(hits, h => h.Entry.Name == "report.txt");
    }

    [Fact]
    public async Task Search_text_across_encodings_case_insensitive()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var hits = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), Text = "novák" });
        var names = hits.Select(h => h.Entry.Name).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "note.log", "report.txt", "wide.txt" }, names);
        var rep = hits.Single(h => h.Entry.Name == "report.txt");
        Assert.Equal(1, rep.LineNumber);
        Assert.Contains("Novák", rep.Snippet);
        Assert.Equal(2, hits.Single(h => h.Entry.Name == "note.log").LineNumber);
    }

    [Fact]
    public async Task Search_text_in_windows1250_file()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var hits = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), Text = "Ľudovít" });
        Assert.Equal("old.txt", Assert.Single(hits).Entry.Name);
    }

    [Fact]
    public async Task Search_text_case_sensitive_and_skips_binary()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var cs = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), Text = "novák", TextCaseSensitive = true });
        Assert.Empty(cs);
        var none = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), Text = "\u0001\u0002" });
        Assert.DoesNotContain(none, h => h.Entry.Name == "data.bin");
    }

    [Fact]
    public async Task Search_size_and_date_filters()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        var big = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), MinSize = 4500 });
        Assert.Equal("big.dat", Assert.Single(big).Entry.Name);
        File.SetLastWriteTime(t.P("a/report.txt"), new DateTime(2019, 1, 1));
        var old = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), ModifiedTo = new DateTime(2020, 1, 1), NameMask = "*.txt" });
        Assert.Equal("report.txt", Assert.Single(old).Entry.Name);
    }

    [Fact]
    public async Task Search_inside_archives_when_enabled()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        await Env.Run(vfs, Env.Copy(new[] { t.P("a/b") }, VfsPath.MakeArchivePath(t.P("a/balik.zip"), "/")));
        var without = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), NameMask = "note.log" });
        Assert.Single(without);
        var with = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), NameMask = "note.log", SearchInArchives = true });
        Assert.Equal(2, with.Count);
        Assert.Contains(with, h => h.Entry.FullPath.Contains("balik.zip|/"));
        var text = await Run(vfs, new SearchCriteria { RootPath = t.P("a"), Text = "vrátil", SearchInArchives = true });
        Assert.Equal(2, text.Count);
    }

    [Fact]
    public async Task Search_can_be_cancelled()
    {
        using var t = Fixture();
        using var vfs = Env.Router();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in new FileSearcher(vfs).SearchAsync(new SearchCriteria { RootPath = t.P("a") }, null, cts.Token)) { }
        });
    }

    [Fact]
    public void Directory_compare_marks_unique_and_newer()
    {
        VfsEntry E(string n, long size, int day) => new() { Name = n, FullPath = n, Size = size, Modified = new DateTime(2026, 1, day, 12, 0, 0) };
        var left = new[] { E("jen-vlavo.txt", 1, 1), E("rovnake.txt", 5, 3), E("vlavo-novsie.txt", 5, 9), E("vpravo-novsie.txt", 5, 2), E("ina-velkost.txt", 7, 4) };
        var right = new[] { E("rovnake.txt", 5, 3), E("vlavo-novsie.txt", 5, 5), E("vpravo-novsie.txt", 5, 8), E("ina-velkost.txt", 9, 4), E("jen-vpravo.txt", 1, 1) };
        var (l, r) = DirectoryComparer.Compare(left, right);
        Assert.Equal(new[] { "ina-velkost.txt", "jen-vlavo.txt", "vlavo-novsie.txt" }, l.OrderBy(x => x).ToArray());
        Assert.Equal(new[] { "ina-velkost.txt", "jen-vpravo.txt", "vpravo-novsie.txt" }, r.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task Directory_size_sums_recursively()
    {
        using var t = new TempDir();
        t.Bytes("a/x.bin", 1000); t.Bytes("a/b/y.bin", 2500); t.Dir("a/empty");
        using var vfs = Env.Router();
        Assert.Equal(3500, await DirectorySizeCalculator.ComputeAsync(vfs, t.P("a"), null, CancellationToken.None));
    }
}
