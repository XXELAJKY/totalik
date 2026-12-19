using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ViaCommander.Core.Config;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vc-test-" + Guid.NewGuid().ToString("N")[..10]);

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string rel, string content = "obsah", Encoding? enc = null)
    {
        var full = System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content, enc ?? new UTF8Encoding(false));
        return full;
    }

    public string Bytes(string rel, int size, int seed = 1)
    {
        var full = System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        System.IO.File.WriteAllBytes(full, data);
        return full;
    }

    public string Dir(string rel)
    {
        var full = System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(full);
        return full;
    }

    public string P(string rel) => System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

public static class Hashing
{
    public static Dictionary<string, string> HashTree(string root)
    {
        var result = new Dictionary<string, string>();
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            using var s = File.OpenRead(f);
            result[System.IO.Path.GetRelativePath(root, f).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(s));
        }
        foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            result[System.IO.Path.GetRelativePath(root, d).Replace('\\', '/') + "/"] = "dir";
        return result;
    }
}

public sealed class TestPrompts : IRemotePrompts
{
    public string User = "tester";
    public string Password = "s3cret";
    public Queue<string> Passwords = new();
    public List<string?> Failures { get; } = new();
    public bool TrustAnything = true;
    public bool AllowPlainFtp = true;
    public int CredentialRequests;
    public List<TrustRequest> TrustRequests { get; } = new();
    public int InsecureRequests;

    public Task<RemoteCredentials?> RequestCredentialsAsync(RemoteLocation location, string? failureMessage, CancellationToken ct)
    {
        Interlocked.Increment(ref CredentialRequests);
        lock (Failures) Failures.Add(failureMessage);
        var pwd = Passwords.Count > 0 ? Passwords.Dequeue() : Password;
        return Task.FromResult<RemoteCredentials?>(new RemoteCredentials(location.User ?? User, pwd));
    }

    public Task<bool> ConfirmTrustAsync(TrustRequest request, CancellationToken ct)
    {
        lock (TrustRequests) TrustRequests.Add(request);
        return Task.FromResult(TrustAnything);
    }

    public Task<bool> ConfirmInsecureFtpAsync(RemoteLocation location, CancellationToken ct)
    {
        Interlocked.Increment(ref InsecureRequests);
        return Task.FromResult(AllowPlainFtp);
    }
}

/// <summary>Kôš pre testy: presunie do podpriečinka, aby sa dala overiť cesta cez kôš.</summary>
public sealed class FakeRecycleBin : IRecycleBin
{
    private readonly string _bin;
    public List<string> Moved { get; } = new();
    public FakeRecycleBin(string bin) { _bin = bin; Directory.CreateDirectory(bin); }
    public bool IsAvailable => true;
    public void MoveToRecycleBin(string path, bool isDirectory)
    {
        Moved.Add(path);
        var dest = System.IO.Path.Combine(_bin, Guid.NewGuid().ToString("N") + "_" + System.IO.Path.GetFileName(path));
        if (isDirectory) Directory.Move(path, dest); else File.Move(path, dest);
    }
}

public sealed class RecordingUi : IOperationUi
{
    public ConflictDecision Conflict = new(ConflictChoice.Skip, true);
    public ErrorChoice Error = ErrorChoice.Skip;
    public int ConflictCount;
    public List<string> Errors { get; } = new();

    public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo info, CancellationToken ct)
    {
        ConflictCount++;
        return Task.FromResult(Conflict);
    }

    public Task<ErrorChoice> HandleErrorAsync(string item, Exception error, CancellationToken ct)
    {
        Errors.Add(item + ": " + error.Message);
        return Task.FromResult(Error);
    }
}

public static class Env
{
    public static VfsRouter Router(IRemotePrompts? prompts = null, IRecycleBin? bin = null, TrustStore? trust = null, ConnectionStore? store = null) =>
        VfsRouter.CreateDefault(prompts ?? new TestPrompts(), store, trust ?? new TrustStore(null), bin);

    public static Task<OperationResult> Run(VfsRouter vfs, OperationRequest req, IOperationUi? ui = null, IProgress<OperationProgress>? progress = null) =>
        new OperationRunner(vfs).RunAsync(req, ui ?? new RecordingUi(), progress, CancellationToken.None);

    public static OperationRequest Copy(string[] src, string dst, VerifyMode v = VerifyMode.Size, string? name = null) =>
        new(OperationKind.Copy, src, dst, name, false, v);

    public static OperationRequest Move(string[] src, string dst, string? name = null) =>
        new(OperationKind.Move, src, dst, name, false, VerifyMode.Size);

    public static OperationRequest Delete(string[] src, bool recycle) =>
        new(OperationKind.Delete, src, null, null, recycle, VerifyMode.None);
}

/// <summary>Spúšťa testovacie FTP/FTPS/SFTP servery v Pythone (ak je dostupný), aby sa testovali skutočné protokoly.</summary>
public sealed class ServerFixture : IDisposable
{
    private readonly List<Process> _procs = new();
    public TempDir Root { get; } = new();
    public bool Available { get; }
    public int FtpPort { get; }
    public int FtpsPort { get; }
    public int SftpPort { get; }
    public string Cert { get; } = "";

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private Process? Start(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "Servers", script));
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi);
        if (p is null) return null;
        _procs.Add(p);
        var line = p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        return line == "READY" ? p : null;
    }

    public ServerFixture()
    {
        try
        {
            FtpPort = FreePort(); FtpsPort = FreePort(); SftpPort = FreePort();
            Cert = Root.P("cert.pem");
            var ssl = Process.Start(new ProcessStartInfo("openssl",
                $"req -x509 -newkey rsa:2048 -nodes -keyout \"{Cert}\" -out \"{Cert}\" -days 2 -subj /CN=localhost")
            { RedirectStandardError = true, RedirectStandardOutput = true });
            ssl!.WaitForExit();
            var ftpRoot = Root.Dir("ftp"); var ftpsRoot = Root.Dir("ftps"); var sftpRoot = Root.Dir("sftp");
            var a = Start("ftp_server.py", FtpPort.ToString(), ftpRoot, "tester", "s3cret");
            var b = Start("ftp_server.py", FtpsPort.ToString(), ftpsRoot, "tester", "s3cret", Cert);
            var c = Start("sftp_server.py", SftpPort.ToString(), sftpRoot, "tester", "s3cret");
            Available = a is not null && b is not null && c is not null;
        }
        catch { Available = false; }
    }

    public string FtpRoot => Root.P("ftp");
    public string FtpsRoot => Root.P("ftps");
    public string SftpRoot => Root.P("sftp");

    public void Dispose()
    {
        foreach (var p in _procs) { try { p.Kill(true); } catch { } }
        Root.Dispose();
    }
}

[CollectionDefinition("servers")]
public sealed class ServersCollection : ICollectionFixture<ServerFixture> { }
