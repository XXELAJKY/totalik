using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

public class ArchiveTests
{
    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    private static TempDir Tree()
    {
        var t = new TempDir();
        t.File("src/a.txt", "Ahoj svet");
        t.File("src/dir/b.txt", "B");
        t.Bytes("src/dir/sub/c.bin", 200_000, 11);
        t.File("src/dir/Žltý koník.txt", "ľščťžýáíé");
        t.Dir("src/prazdny");
        return t;
    }

    [Fact]
    public async Task Pack_to_new_zip_and_unpack_roundtrip()
    {
        using var t = Tree();
        using var vfs = Env.Router();
        var zip = t.P("out/balik.zip");
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("src") }, VfsPath.MakeArchivePath(zip, "/")));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        Assert.True(File.Exists(zip));

        var root = await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/"));
        Assert.Single(root);
        Assert.Equal("src", root[0].Name);
        var dir = await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/src/dir"));
        Assert.Contains(dir, e => e.Name == "Žltý koník.txt");
        Assert.Contains(dir, e => e.Name == "sub" && e.IsDirectory);
        Assert.Contains((await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/src"))), e => e.Name == "prazdny" && e.IsDirectory);

        var unpack = t.Dir("unpacked");
        var res2 = await Env.Run(vfs, Env.Copy(new[] { VfsPath.MakeArchivePath(zip, "/src") }, unpack));
        Assert.True(res2.Success, string.Join(";", res2.Failures.Select(f => f.Message)));
        Assert.Equal(Hashing.HashTree(t.P("src")), Hashing.HashTree(t.P("unpacked/src")));
    }

    [Fact]
    public async Task Add_to_existing_zip_and_delete_entry()
    {
        using var t = Tree();
        using var vfs = Env.Router();
        var zip = t.P("a.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("src/a.txt") }, VfsPath.MakeArchivePath(zip, "/")));
        t.File("extra/novy.txt", "novy");
        var res = await Env.Run(vfs, Env.Copy(new[] { t.P("extra/novy.txt") }, VfsPath.MakeArchivePath(zip, "/")));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        var names = (await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/"))).Select(e => e.Name).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "a.txt", "novy.txt" }, names);

        var del = await Env.Run(vfs, Env.Delete(new[] { VfsPath.MakeArchivePath(zip, "/a.txt") }, false));
        Assert.True(del.Success, string.Join(";", del.Failures.Select(f => f.Message)));
        names = (await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/"))).Select(e => e.Name).ToArray();
        Assert.Equal(new[] { "novy.txt" }, names);
    }

    [Fact]
    public async Task Overwrite_entry_in_zip()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "stary"); t.File("s2/x.txt", "novy");
        using var vfs = Env.Router();
        var zip = t.P("z.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("s/x.txt") }, VfsPath.MakeArchivePath(zip, "/")));
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Overwrite, true) };
        await Env.Run(vfs, Env.Copy(new[] { t.P("s2/x.txt") }, VfsPath.MakeArchivePath(zip, "/")), ui);
        await Env.Run(vfs, Env.Copy(new[] { VfsPath.MakeArchivePath(zip, "/x.txt") }, t.Dir("out")));
        Assert.Equal("novy", File.ReadAllText(t.P("out/x.txt")));
    }

    [Fact]
    public async Task Create_directory_in_zip()
    {
        using var t = new TempDir();
        using var vfs = Env.Router();
        var zip = t.P("z.zip");
        var inner = VfsPath.MakeArchivePath(zip, "/nova/zlozka");
        await vfs.For(inner).CreateDirectoryAsync(inner);
        var root = await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/nova"));
        Assert.Contains(root, e => e.Name == "zlozka" && e.IsDirectory);
    }

    [Theory]
    [InlineData("sample.7z")]
    [InlineData("sample.tar")]
    [InlineData("sample.tar.gz")]
    public async Task Reads_other_archive_formats(string file)
    {
        using var t = new TempDir();
        File.Copy(Data(file), t.P(file));
        using var vfs = Env.Router();
        var rootPath = VfsPath.MakeArchivePath(t.P(file), "/");
        var root = (await vfs.ListAsync(rootPath)).Select(e => e.Name).OrderBy(x => x).ToArray();
        Assert.Contains("a.txt", root);
        Assert.Contains("dir", root);
        var sub = await vfs.ListAsync(VfsPath.MakeArchivePath(t.P(file), "/dir/sub"));
        Assert.Contains(sub, e => e.Name == "c.bin" && e.Size == 5000);

        var res = await Env.Run(vfs, Env.Copy(new[] { VfsPath.MakeArchivePath(t.P(file), "/dir"), VfsPath.MakeArchivePath(t.P(file), "/a.txt") }, t.Dir("out")));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        var h = Hashing.HashTree(t.P("out"));
        Assert.Equal("61138D8025745DA4976A975B7DEB227C2E927832D0E26EE68A513A7436EEE5F3", h["a.txt"]);
        Assert.Equal("6D8ACED4301B60DE891C8F038A7CFC2BACEC77E573D2B65F63773ED5F1B61677", h["dir/b.txt"]);
        Assert.Equal("87D7FD07B89425A3CA26B5B42539FE8C6873CFC9BFF8151FB9FAAB647097CF12", h["dir/sub/c.bin"]);
    }

    [Fact]
    public async Task Unsupported_write_to_non_zip_archive_is_rejected()
    {
        using var t = new TempDir();
        File.Copy(Data("sample.tar"), t.P("s.tar"));
        t.File("x.txt", "1");
        using var vfs = Env.Router();
        await Assert.ThrowsAsync<NotSupportedException>(() => Env.Run(vfs,
            Env.Copy(new[] { t.P("x.txt") }, VfsPath.MakeArchivePath(t.P("s.tar"), "/"))));
    }

    [Fact]
    public async Task Copy_within_same_archive_is_not_supported()
    {
        using var t = Tree();
        using var vfs = Env.Router();
        var zip = t.P("a.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("src") }, VfsPath.MakeArchivePath(zip, "/")));
        await Assert.ThrowsAsync<NotSupportedException>(() => Env.Run(vfs,
            Env.Copy(new[] { VfsPath.MakeArchivePath(zip, "/src/a.txt") }, VfsPath.MakeArchivePath(zip, "/src/dir"))));
    }

    [Fact]
    public async Task Parent_of_archive_root_is_folder_with_archive_and_names()
    {
        using var t = Tree();
        using var vfs = Env.Router();
        var zip = t.P("a.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("src") }, VfsPath.MakeArchivePath(zip, "/")));
        Assert.Equal(t.Path, vfs.GetParent(VfsPath.MakeArchivePath(zip, "/")));
        Assert.Equal(VfsPath.MakeArchivePath(zip, "/src"), vfs.GetParent(VfsPath.MakeArchivePath(zip, "/src/dir")));
        Assert.Equal("a.zip", vfs.GetName(VfsPath.MakeArchivePath(zip, "/")));
        Assert.Equal("dir", vfs.GetName(VfsPath.MakeArchivePath(zip, "/src/dir")));
        Assert.Equal(VfsPath.MakeArchivePath(zip, "/src/dir/x"), vfs.Combine(VfsPath.MakeArchivePath(zip, "/src/dir"), "x"));
        var st = await vfs.StatAsync(VfsPath.MakeArchivePath(zip, "/src/dir/sub/c.bin"));
        Assert.Equal(200_000, st!.Size);
        Assert.Null(await vfs.StatAsync(VfsPath.MakeArchivePath(zip, "/neexistuje")));
    }

    [Fact]
    public async Task Index_refreshes_after_archive_changes()
    {
        using var t = new TempDir();
        t.File("a.txt", "1"); t.File("b.txt", "2");
        using var vfs = Env.Router();
        var zip = t.P("z.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("a.txt") }, VfsPath.MakeArchivePath(zip, "/")));
        Assert.Single(await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/")));
        await Env.Run(vfs, Env.Copy(new[] { t.P("b.txt") }, VfsPath.MakeArchivePath(zip, "/")));
        Assert.Equal(2, (await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/"))).Count);
    }

    [Fact]
    public async Task Corrupt_archive_gives_readable_error()
    {
        using var t = new TempDir();
        t.File("bad.zip", "toto nie je zip");
        using var vfs = Env.Router();
        var ex = await Assert.ThrowsAnyAsync<IOException>(() => vfs.ListAsync(VfsPath.MakeArchivePath(t.P("bad.zip"), "/")));
        Assert.Contains("Archív", ex.Message);
    }

    [Fact]
    public async Task Move_out_of_zip_removes_entries()
    {
        using var t = new TempDir();
        t.File("s/x.txt", "1"); t.File("s/y.txt", "2");
        using var vfs = Env.Router();
        var zip = t.P("z.zip");
        await Env.Run(vfs, Env.Copy(new[] { t.P("s") }, VfsPath.MakeArchivePath(zip, "/")));
        var res = await Env.Run(vfs, Env.Move(new[] { VfsPath.MakeArchivePath(zip, "/s/x.txt") }, t.Dir("out")));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(f => f.Message)));
        Assert.Equal("1", File.ReadAllText(t.P("out/x.txt")));
        var left = (await vfs.ListAsync(VfsPath.MakeArchivePath(zip, "/s"))).Select(e => e.Name).ToArray();
        Assert.Equal(new[] { "y.txt" }, left);
    }
}
