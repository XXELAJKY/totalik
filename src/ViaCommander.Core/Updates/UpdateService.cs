using System.Security.Cryptography;
using System.Text.Json;

namespace ViaCommander.Core.Updates;

/// <summary>Súbor verzie zverejnený pri vydaní (latest.json).</summary>
public sealed record UpdateManifest(string Version, string File, string Sha256, string? Notes = null);

/// <summary>
/// Zisťovanie a sťahovanie aktualizácií z verejnej adresy vydaní (GitHub Release pod pevnou značkou).
/// Posiela sa len GET na verejné súbory; o používateľovi sa nevysiela nič.
/// </summary>
public sealed class UpdateService
{
    /// <summary>Pevná adresa vydania (značka latest-build). Zmeňte pri inom repozitári.</summary>
    public const string DefaultFeed = "https://github.com/XXELAJKY/totalik/releases/download/latest-build";

    private readonly HttpClient _http;
    private readonly string _feed;

    public UpdateService(HttpClient http, string? feed = null)
    {
        _http = http;
        _feed = (feed ?? DefaultFeed).TrimEnd('/');
        EnsureSecure(new Uri(_feed + "/"));
    }

    /// <summary>Vráti manifest, ak je na serveri novšia verzia než <paramref name="current"/>, inak null.</summary>
    public async Task<UpdateManifest?> CheckAsync(string current, CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"{_feed}/latest.json", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var m = JsonSerializer.Deserialize<UpdateManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Súbor verzie je prázdny.");
        if (string.IsNullOrWhiteSpace(m.Version) || string.IsNullOrWhiteSpace(m.File) || m.Sha256?.Length != 64)
            throw new InvalidDataException("Súbor verzie je neúplný.");
        // názov súboru smie byť len názov (žiadne cesty ani iné servery)
        if (m.File != Path.GetFileName(m.File) || m.File.Contains(':') || m.File.Contains('\\'))
            throw new InvalidDataException("Neplatný názov súboru aktualizácie.");
        return IsNewer(m.Version, current) ? m : null;
    }

    /// <summary>Stiahne aktualizáciu do <paramref name="dir"/> a overí SHA-256. Pri nezhode súbor zmaže a vyhodí výnimku.</summary>
    public async Task<string> DownloadAsync(UpdateManifest m, string dir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, m.File);
        var part = target + ".part";
        try
        {
            using var resp = await _http.GetAsync($"{_feed}/{Uri.EscapeDataString(m.File)}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength;
            using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            using (var dst = File.Create(part))
            {
                var buf = new byte[81920];
                long done = 0; int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    if (total > 0) progress?.Report((double)done / total.Value);
                }
            }
            string hash;
            using (var fs = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
            if (!hash.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Kontrolný súčet aktualizácie nesedí. Súbor bol zahodený.");
            File.Move(part, target, true);
            return target;
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>Porovnanie verzií po číslach (1.10.0 je novšia než 1.9.0).</summary>
    public static bool IsNewer(string candidate, string current)
    {
        var a = Parse(candidate); var b = Parse(current);
        for (int i = 0; i < 4; i++)
            if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }

    private static int[] Parse(string v)
    {
        var core = v.Trim().TrimStart('v', 'V').Split('+', '-')[0];
        var parts = core.Split('.');
        var r = new int[4];
        for (int i = 0; i < 4 && i < parts.Length; i++) int.TryParse(parts[i], out r[i]);
        return r;
    }

    private static void EnsureSecure(Uri u)
    {
        if (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)) return;
        throw new ArgumentException("Aktualizácie sú povolené len cez HTTPS.");
    }
}
