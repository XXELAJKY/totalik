using ViaCommander.Core.Config;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

/// <summary>Skutočné protokoly proti lokálnym testovacím serverom (FTP, FTPS, SFTP).</summary>
[Collection("servers")]
public class RemoteTests
{
    private readonly ServerFixture _fx;
    public RemoteTests(ServerFixture fx) => _fx = fx;

    private static TempDir Local()
    {
        var t = new TempDir();
        t.File("up/a.txt", "Ahoj");
        t.File("up/dir/b.txt", "B");
        t.Bytes("up/dir/big.bin", 3_000_000, 4);
        t.Dir("up/empty");
        return t;
    }

    private async Task Roundtrip(string baseUrl, string serverRoot, VfsRouter vfs)
    {
        using var t = Local();
        // nahratie
        var up = await Env.Run(vfs, Env.Copy(new[] { t.P("up") }, baseUrl + "/", VerifyMode.Size));
        Assert.True(up.Success, string.Join(";", up.Failures.Select(f => f.Message)));
        Assert.Equal(Hashing.HashTree(t.P("up")), Hashing.HashTree(Path.Combine(serverRoot, "up")));

        // výpis a stat
        var list = await vfs.ListAsync(baseUrl + "/up");
        Assert.Contains(list, e => e.Name == "a.txt" && e.Size == 4 && !e.IsDirectory);
        Assert.Contains(list, e => e.Name == "dir" && e.IsDirectory);
        var st = await vfs.StatAsync(baseUrl + "/up/dir/big.bin");
        Assert.Equal(3_000_000, st!.Size);
        Assert.Null(await vfs.StatAsync(baseUrl + "/up/neexistuje"));
        Assert.Equal(baseUrl + "/up", vfs.GetParent(baseUrl + "/up/dir"));
        Assert.Null(vfs.GetParent(baseUrl + "/"));

        // sťahovanie
        var down = await Env.Run(vfs, Env.Copy(new[] { baseUrl + "/up" }, t.Dir("down"), VerifyMode.Hash));
        Assert.True(down.Success, string.Join(";", down.Failures.Select(f => f.Message)));
        Assert.Equal(Hashing.HashTree(t.P("up")), Hashing.HashTree(t.P("down/up")));

        // priečinok, premenovanie (presun v rámci servera), prepis
        await vfs.For(baseUrl + "/x").CreateDirectoryAsync(baseUrl + "/novy/vnoreny");
        Assert.True(Directory.Exists(Path.Combine(serverRoot, "novy", "vnoreny")));
        var mv = await Env.Run(vfs, Env.Move(new[] { baseUrl + "/up/a.txt" }, baseUrl + "/novy"));
        Assert.True(mv.Success, string.Join(";", mv.Failures.Select(f => f.Message)));
        Assert.False(File.Exists(Path.Combine(serverRoot, "up", "a.txt")));
        Assert.Equal("Ahoj", File.ReadAllText(Path.Combine(serverRoot, "novy", "a.txt")));

        t.File("up/a.txt", "PREPISANE");
        var ui = new RecordingUi { Conflict = new(ConflictChoice.Overwrite, true) };
        await Env.Run(vfs, Env.Copy(new[] { t.P("up/a.txt") }, baseUrl + "/novy"), ui);
        Assert.Equal(1, ui.ConflictCount);
        Assert.Equal("PREPISANE", File.ReadAllText(Path.Combine(serverRoot, "novy", "a.txt")));

        // mazanie súboru aj celého stromu
        var del = await Env.Run(vfs, Env.Delete(new[] { baseUrl + "/novy/a.txt", baseUrl + "/up" }, false));
        Assert.True(del.Success, string.Join(";", del.Failures.Select(f => f.Message)));
        Assert.False(File.Exists(Path.Combine(serverRoot, "novy", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(serverRoot, "up")));
    }

    [Fact]
    public async Task Ftp_plain_roundtrip_requires_confirmation_once()
    {
        if (!_fx.Available) return;
        var prompts = new TestPrompts();
        using var vfs = Env.Router(prompts);
        await Roundtrip($"ftp://tester@127.0.0.1:{_fx.FtpPort}", _fx.FtpRoot, vfs);
        Assert.Equal(1, prompts.InsecureRequests);
        Assert.Equal(1, prompts.CredentialRequests);
    }

    [Fact]
    public async Task Ftp_plain_is_refused_when_user_declines()
    {
        if (!_fx.Available) return;
        var prompts = new TestPrompts { AllowPlainFtp = false };
        using var vfs = Env.Router(prompts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vfs.ListAsync($"ftp://tester@127.0.0.1:{_fx.FtpPort}/"));
        Assert.Equal(0, prompts.CredentialRequests);
    }

    [Fact]
    public async Task Ftps_self_signed_certificate_needs_trust_and_is_remembered()
    {
        if (!_fx.Available) return;
        using var tmp = new TempDir();
        var trustFile = tmp.P("trust.json");
        var prompts = new TestPrompts();
        using (var vfs = Env.Router(prompts, trust: new TrustStore(trustFile)))
        {
            await Roundtrip($"ftps://tester@127.0.0.1:{_fx.FtpsPort}", _fx.FtpsRoot, vfs);
        }
        Assert.NotEmpty(prompts.TrustRequests);
        Assert.All(prompts.TrustRequests, r => Assert.False(r.Changed));
        Assert.Equal(0, prompts.InsecureRequests);
        Assert.NotNull(new TrustStore(trustFile).Get("tls", "127.0.0.1", _fx.FtpsPort));

        // druhé spustenie: odtlačok je známy, už sa nepýta
        var prompts2 = new TestPrompts();
        using var vfs2 = Env.Router(prompts2, trust: new TrustStore(trustFile));
        await vfs2.ListAsync($"ftps://tester@127.0.0.1:{_fx.FtpsPort}/");
        Assert.Empty(prompts2.TrustRequests);
    }

    [Fact]
    public async Task Ftps_untrusted_certificate_is_refused()
    {
        if (!_fx.Available) return;
        var prompts = new TestPrompts { TrustAnything = false };
        using var vfs = Env.Router(prompts);
        await Assert.ThrowsAnyAsync<Exception>(() => vfs.ListAsync($"ftps://tester@127.0.0.1:{_fx.FtpsPort}/"));
        Assert.NotEmpty(prompts.TrustRequests);
    }

    [Fact]
    public async Task Sftp_roundtrip_with_host_key_trust()
    {
        if (!_fx.Available) return;
        using var tmp = new TempDir();
        var prompts = new TestPrompts();
        var trust = new TrustStore(tmp.P("trust.json"));
        using var vfs = Env.Router(prompts, trust: trust);
        await Roundtrip($"sftp://tester@127.0.0.1:{_fx.SftpPort}", _fx.SftpRoot, vfs);
        var req = Assert.Single(prompts.TrustRequests);
        Assert.False(req.Changed);
        Assert.StartsWith("SHA256:", req.Fingerprint);
        Assert.Equal(req.Fingerprint, trust.Get("ssh", "127.0.0.1", _fx.SftpPort));
    }

    [Fact]
    public async Task Sftp_changed_host_key_is_flagged_and_can_be_refused()
    {
        if (!_fx.Available) return;
        using var tmp = new TempDir();
        var trust = new TrustStore(tmp.P("trust.json"));
        trust.Set("ssh", "127.0.0.1", _fx.SftpPort, "SHA256:ZLEPY-ODTLACOK");
        var prompts = new TestPrompts { TrustAnything = false };
        using var vfs = Env.Router(prompts, trust: trust);
        await Assert.ThrowsAnyAsync<Exception>(() => vfs.ListAsync($"sftp://tester@127.0.0.1:{_fx.SftpPort}/"));
        var req = Assert.Single(prompts.TrustRequests);
        Assert.True(req.Changed);
        Assert.Equal("SHA256:ZLEPY-ODTLACOK", req.PreviousFingerprint);
        // zamietnutý kľúč sa nesmie uložiť
        Assert.Equal("SHA256:ZLEPY-ODTLACOK", trust.Get("ssh", "127.0.0.1", _fx.SftpPort));
    }

    [Fact]
    public async Task Sftp_wrong_password_prompts_again_with_failure_message()
    {
        if (!_fx.Available) return;
        var prompts = new TestPrompts();
        prompts.Passwords.Enqueue("zle-heslo");
        using var vfs = Env.Router(prompts);
        var list = await vfs.ListAsync($"sftp://tester@127.0.0.1:{_fx.SftpPort}/");
        Assert.NotNull(list);
        Assert.Equal(2, prompts.CredentialRequests);
        Assert.Null(prompts.Failures[0]);
        Assert.Contains("zlyhalo", prompts.Failures[1]);
    }

    [Fact]
    public async Task Saved_profile_password_is_used_without_prompt()
    {
        if (!_fx.Available) return;
        using var tmp = new TempDir();
        var store = new ConnectionStore(tmp.P("c.json"), new PlainTestProtector());
        store.Upsert(new ConnectionProfile { Name = "t", Protocol = RemoteProtocol.Sftp, Host = "127.0.0.1", Port = _fx.SftpPort, User = "tester" }, "s3cret");
        var prompts = new TestPrompts();
        using var vfs = Env.Router(prompts, store: store);
        await vfs.ListAsync($"sftp://tester@127.0.0.1:{_fx.SftpPort}/");
        Assert.Equal(0, prompts.CredentialRequests);
    }

    private sealed class PlainTestProtector : ISecretProtector
    {
        public bool CanProtect => true;
        public string Protect(string plain) => "P:" + plain;
        public string? Unprotect(string p) => p.StartsWith("P:") ? p[2..] : null;
    }

    [Fact]
    public async Task Remote_to_remote_copy_between_ftp_and_sftp()
    {
        if (!_fx.Available) return;
        using var t = Local();
        var prompts = new TestPrompts();
        using var vfs = Env.Router(prompts);
        var f = $"ftp://tester@127.0.0.1:{_fx.FtpPort}";
        var s = $"sftp://tester@127.0.0.1:{_fx.SftpPort}";
        await Env.Run(vfs, Env.Copy(new[] { t.P("up") }, f + "/"));
        var res = await Env.Run(vfs, Env.Copy(new[] { f + "/up" }, s + "/", VerifyMode.Hash));
        Assert.True(res.Success, string.Join(";", res.Failures.Select(x => x.Message)));
        Assert.Equal(Hashing.HashTree(t.P("up")), Hashing.HashTree(Path.Combine(_fx.SftpRoot, "up")));
        await Env.Run(vfs, Env.Delete(new[] { f + "/up", s + "/up" }, false));
    }

    [Fact]
    public async Task Remote_cancel_leaves_no_partial_file_and_connection_still_usable()
    {
        if (!_fx.Available) return;
        using var t = new TempDir();
        t.Bytes("big.bin", 60_000_000, 8);
        using var vfs = Env.Router();
        var s = $"sftp://tester@127.0.0.1:{_fx.SftpPort}";
        using var cts = new CancellationTokenSource();
        var progress = new Prog(p => { if (p.DoneBytes > 3_000_000) cts.Cancel(); });
        var res = await new OperationRunner(vfs) { ProgressIntervalMs = 0 }.RunAsync(Env.Copy(new[] { t.P("big.bin") }, s + "/"), new RecordingUi(), progress, cts.Token);
        Assert.True(res.Canceled);
        Assert.False(File.Exists(Path.Combine(_fx.SftpRoot, "big.bin")));
        Assert.NotNull(await vfs.ListAsync(s + "/")); // pripojenie sa dá znova použiť
    }

    private sealed class Prog : IProgress<OperationProgress>
    {
        private readonly Action<OperationProgress> _a;
        public Prog(Action<OperationProgress> a) => _a = a;
        public void Report(OperationProgress value) => _a(value);
    }
}
