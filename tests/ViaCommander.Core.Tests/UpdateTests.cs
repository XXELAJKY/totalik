using System.Net;
using System.Security.Cryptography;
using System.Text;
using ViaCommander.Core.Updates;

namespace ViaCommander.Core.Tests;

public class UpdateTests
{
    [Theory]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("0.2.1", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.1.9", "0.2.0", false)]
    [InlineData("v0.3.0", "0.2.0.0", true)]
    [InlineData("0.2.0+abc", "0.2.0", false)]
    public void Version_compare(string a, string b, bool expected) => Assert.Equal(expected, UpdateService.IsNewer(a, b));

    [Fact]
    public void Plain_http_to_remote_host_is_refused() =>
        Assert.Throws<ArgumentException>(() => new UpdateService(new HttpClient(), "http://example.com/x"));

    private sealed class Server : IDisposable
    {
        private readonly HttpListener _l = new();
        public string Url { get; }
        public Server(Func<string, byte[]?> handler)
        {
            var port = new Random().Next(20000, 40000);
            Url = $"http://127.0.0.1:{port}/feed";
            _l.Prefixes.Add($"http://127.0.0.1:{port}/");
            _l.Start();
            Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch { return; }
                    var body = handler(c.Request.Url!.AbsolutePath);
                    if (body is null) c.Response.StatusCode = 404; else c.Response.OutputStream.Write(body);
                    c.Response.Close();
                }
            });
        }
        public void Dispose() => _l.Close();
    }

    private static (byte[] json, byte[] file) Make(string version, bool badHash = false)
    {
        var file = Encoding.UTF8.GetBytes("exe-content-" + version);
        var hash = badHash ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(file));
        var json = Encoding.UTF8.GetBytes($"{{\"version\":\"{version}\",\"file\":\"ViaCommander.exe\",\"sha256\":\"{hash}\"}}");
        return (json, file);
    }

    [Fact]
    public async Task Check_and_download_verifies_hash()
    {
        var (json, file) = Make("9.9.9");
        using var s = new Server(p => p.EndsWith("latest.json") ? json : p.EndsWith("ViaCommander.exe") ? file : null);
        var svc = new UpdateService(new HttpClient(), s.Url);
        Assert.Null(await svc.CheckAsync("9.9.9"));
        var m = await svc.CheckAsync("0.2.0");
        Assert.NotNull(m);
        var dir = Path.Combine(Path.GetTempPath(), "vc-upd-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = await svc.DownloadAsync(m!, dir);
            Assert.Equal(file, await File.ReadAllBytesAsync(path));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Wrong_hash_is_rejected_and_file_removed()
    {
        var (json, file) = Make("9.9.9", badHash: true);
        using var s = new Server(p => p.EndsWith("latest.json") ? json : p.EndsWith("ViaCommander.exe") ? file : null);
        var svc = new UpdateService(new HttpClient(), s.Url);
        var m = await svc.CheckAsync("0.2.0");
        var dir = Path.Combine(Path.GetTempPath(), "vc-upd-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => svc.DownloadAsync(m!, dir));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Path_in_file_name_is_refused()
    {
        var json = Encoding.UTF8.GetBytes($"{{\"version\":\"9.9.9\",\"file\":\"..\\\\evil.exe\",\"sha256\":\"{new string('a', 64)}\"}}");
        using var s = new Server(p => p.EndsWith("latest.json") ? json : null);
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateService(new HttpClient(), s.Url).CheckAsync("0.2.0"));
    }

    [Fact]
    public async Task Missing_manifest_throws()
    {
        using var s = new Server(_ => null);
        await Assert.ThrowsAsync<HttpRequestException>(() => new UpdateService(new HttpClient(), s.Url).CheckAsync("0.2.0"));
    }
}
