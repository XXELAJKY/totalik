using System.Text;
using ViaCommander.Core.Config;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

public class PathTests
{
    [Theory]
    [InlineData("sftp://host/data/x", "sftp", null, "host", 22, "/data/x")]
    [InlineData("sftp://marek@host:2222/", "sftp", "marek", "host", 2222, "/")]
    [InlineData("ftp://u@10.0.0.5/a/b/", "ftp", "u", "10.0.0.5", 21, "/a/b")]
    [InlineData("ftps://srv.local:990/x y/z", "ftps", null, "srv.local", 990, "/x y/z")]
    [InlineData("FTP://HOST", "ftp", null, "HOST", 21, "/")]
    public void Remote_location_parses(string text, string scheme, string? user, string host, int port, string path)
    {
        Assert.True(RemoteLocation.TryParse(text, out var l));
        Assert.Equal(scheme, l!.Scheme);
        Assert.Equal(user, l.User);
        Assert.Equal(host, l.Host);
        Assert.Equal(port, l.Port);
        Assert.Equal(path, l.Path);
    }

    [Theory]
    [InlineData("http://x/y")]
    [InlineData("C:\\temp")]
    [InlineData("sftp:/x")]
    public void Remote_location_rejects_garbage(string text) => Assert.False(RemoteLocation.TryParse(text, out _));

    [Fact]
    public void Remote_location_roundtrip_hides_default_port_and_escapes_user()
    {
        var l = RemoteLocation.Parse("sftp://a%40b@host/x");
        Assert.Equal("a@b", l.User);
        Assert.Equal("sftp://a%40b@host/x", l.ToString());
        Assert.Equal("sftp://a%40b@host:2200/y", (l with { Port = 2200 }).WithPath("y").ToString());
    }

    [Fact]
    public void Archive_path_helpers()
    {
        var p = VfsPath.MakeArchivePath("C:\\d\\a.zip", "x\\y/");
        Assert.Equal("C:\\d\\a.zip|/x/y", p);
        var (a, inner) = VfsPath.SplitArchive(p);
        Assert.Equal("C:\\d\\a.zip", a);
        Assert.Equal("/x/y", inner);
        Assert.True(VfsPath.IsArchivePath(p));
        Assert.False(VfsPath.IsArchivePath("sftp://h/a|b"));
        Assert.Equal("/", VfsPath.NormalizeInner(""));
    }

    [Theory]
    [InlineData("a.zip", true)] [InlineData("A.7Z", true)] [InlineData("b.tar.gz", true)]
    [InlineData("c.rar", true)] [InlineData(".zip", false)] [InlineData("d.txt", false)] [InlineData("e.docx", false)]
    public void Archive_names(string name, bool expected) => Assert.Equal(expected, ArchiveKinds.IsArchiveName(name));

    [Fact]
    public void Entry_name_parts()
    {
        var e = new VfsEntry { Name = "report.final.pdf", FullPath = "x" };
        Assert.Equal("pdf", e.Extension);
        Assert.Equal("report.final", e.BaseName);
        var d = new VfsEntry { Name = "dir.v2", FullPath = "x", IsDirectory = true };
        Assert.Equal("", d.Extension);
        Assert.Equal("dir.v2", d.BaseName);
        var h = new VfsEntry { Name = ".gitignore", FullPath = "x" };
        Assert.Equal("", h.Extension);
    }

    [Fact]
    public void Local_provider_parent_and_name()
    {
        using var t = new TempDir();
        var lp = new LocalProvider();
        var child = t.Dir("a/b");
        Assert.Equal(t.P("a"), lp.GetParent(child));
        Assert.Equal("b", lp.GetName(child));
        Assert.Null(lp.GetParent(Path.GetPathRoot(child)!));
    }
}

public class MaskAndTextTests
{
    [Theory]
    [InlineData("*.txt", "a.txt", true)]
    [InlineData("*.txt", "a.TXT", true)]
    [InlineData("*.txt", "a.txt.bak", false)]
    [InlineData("*.txt;*.log", "x.log", true)]
    [InlineData("*.*", "noext", true)]
    [InlineData("a?c.*", "abc.dat", true)]
    [InlineData("a?c.*", "abbc.dat", false)]
    [InlineData("*|*.tmp", "x.tmp", false)]
    [InlineData("*|*.tmp", "x.txt", true)]
    [InlineData("", "anything", true)]
    [InlineData("report (1).pdf", "report (1).pdf", true)]
    public void Wildcards(string mask, string name, bool expected) =>
        Assert.Equal(expected, WildcardMask.Parse(mask).IsMatch(name));

    [Fact]
    public void Detects_encodings()
    {
        var text = "Ľúbezný príbeh o žltom koníkovi";
        Assert.Equal(65001, TextDecoding.Detect(Encoding.UTF8.GetBytes(text), out _).CodePage);
        Assert.Equal(1250, TextDecoding.Detect(Encoding.GetEncoding(1250).GetBytes(text), out _).CodePage);
        var bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        Assert.Equal(65001, TextDecoding.Detect(bom, out var l1).CodePage);
        Assert.Equal(3, l1);
        Assert.Equal(1200, TextDecoding.Detect(Encoding.Unicode.GetBytes(text), out _).CodePage);
        var u16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        Assert.Equal(1200, TextDecoding.Detect(u16, out var l2).CodePage);
        Assert.Equal(2, l2);
    }

    [Fact]
    public void Truncated_utf8_sample_is_still_utf8()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('a', 100) + "ž");
        Assert.Equal(65001, TextDecoding.Detect(bytes.AsSpan(0, bytes.Length - 1), out _).CodePage);
    }

    [Fact]
    public void Binary_detection()
    {
        Assert.True(TextDecoding.LooksBinary(new byte[] { 1, 2, 0, 3, 4 }));
        Assert.False(TextDecoding.LooksBinary(Encoding.UTF8.GetBytes("obyčajný text")));
        Assert.False(TextDecoding.LooksBinary(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("text")).ToArray()));
    }

    [Fact]
    public void Hex_dump_format()
    {
        var s = HexFormatter.Format(Encoding.ASCII.GetBytes("ABC\n"), 0x10);
        Assert.StartsWith("00000010  41 42 43 0A", s);
        Assert.Contains("|ABC.|", s);
    }

    [Theory]
    [InlineData(0, "0 B")] [InlineData(1023, "1023 B")] [InlineData(1024, "1 kB")]
    [InlineData(1536, "1,5 kB")] [InlineData(5L * 1024 * 1024 * 1024, "5 GB")]
    public void Size_format(long b, string expected) => Assert.Equal(expected, SizeFormatter.Format(b));
}

public class ConfigTests
{
    private sealed class FakeProtector : ISecretProtector
    {
        public bool CanProtect => true;
        public string Protect(string plain) => "ENC:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(plain.Reverse().ToArray())));
        public string? Unprotect(string p) => p.StartsWith("ENC:") ? new string(Encoding.UTF8.GetString(Convert.FromBase64String(p[4..])).Reverse().ToArray()) : null;
    }

    [Fact]
    public void Settings_roundtrip_and_corrupt_file_recovery()
    {
        using var t = new TempDir();
        var store = new JsonStore<AppSettings>(t.P("s.json"));
        var s = new AppSettings { Theme = "dark", ConfirmDelete = false };
        s.Left.Tabs.Add(new TabState { Path = "C:\\x", SortColumn = "size", SortAscending = false });
        store.Save(s);
        var back = store.Load();
        Assert.Equal("dark", back.Theme);
        Assert.False(back.ConfirmDelete);
        Assert.Equal("size", back.Left.Tabs[0].SortColumn);

        File.WriteAllText(t.P("s.json"), "{ nie je json");
        var recovered = store.Load();
        Assert.Equal("system", recovered.Theme);
        Assert.Equal("via", recovered.Style);
        Assert.Equal(14, recovered.FontSize);
        Assert.True(File.Exists(t.P("s.json.bad")));
    }

    [Fact]
    public void Connection_passwords_are_never_stored_in_plain_text()
    {
        using var t = new TempDir();
        var cs = new ConnectionStore(t.P("c.json"), new FakeProtector());
        var p = new ConnectionProfile { Name = "PACS", Protocol = RemoteProtocol.Sftp, Host = "pacs.local", User = "admin" };
        cs.Upsert(p, "tajne-heslo-123");
        Assert.DoesNotContain("tajne-heslo-123", File.ReadAllText(t.P("c.json")));

        var again = new ConnectionStore(t.P("c.json"), new FakeProtector());
        var loaded = again.Profiles.Single();
        Assert.Equal("tajne-heslo-123", again.GetPassword(loaded));
        Assert.Equal(p.Id, again.Find(RemoteLocation.Parse("sftp://admin@pacs.local/x"))!.Id);
        Assert.Null(again.Find(RemoteLocation.Parse("ftp://admin@pacs.local/x")));
        again.Remove(p.Id);
        Assert.Empty(again.Profiles);
    }

    [Fact]
    public void Unavailable_protector_refuses_to_store()
    {
        var u = new UnavailableProtector();
        Assert.False(u.CanProtect);
        Assert.Throws<PlatformNotSupportedException>(() => u.Protect("x"));
    }

    [Fact]
    public void Trust_store_persists()
    {
        using var t = new TempDir();
        var a = new TrustStore(t.P("t.json"));
        a.Set("ssh", "Host", 22, "SHA256:abc");
        var b = new TrustStore(t.P("t.json"));
        Assert.Equal("SHA256:abc", b.Get("ssh", "host", 22));
        Assert.Null(b.Get("ssh", "host", 23));
    }

    [Fact]
    public void Profile_builds_location()
    {
        var p = new ConnectionProfile { Protocol = RemoteProtocol.Ftps, Host = "h", Port = 990, User = "u", InitialPath = "dir/x" };
        Assert.Equal("ftps://u@h:990/dir/x", p.ToLocation().ToString());
    }
}
