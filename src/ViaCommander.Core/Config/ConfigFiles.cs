using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.Core.Config;

/// <summary>Kde program ukladá svoje nastavenia. Všetko zostáva lokálne, nič sa neodosiela.</summary>
public static class AppPaths
{
    public static string DataDir { get; private set; } = DefaultDir();

    private static string DefaultDir()
    {
        var baseDir = AppContext.BaseDirectory;
        // Prenosný režim: ak je vedľa programu súbor portable.flag, dáta ostanú v podpriečinku data.
        if (File.Exists(Path.Combine(baseDir, "portable.flag")))
            return Path.Combine(baseDir, "data");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ViaCommander");
    }

    public static void Initialize(string? overrideDir = null)
    {
        DataDir = overrideDir ?? DefaultDir();
        Directory.CreateDirectory(DataDir);
    }

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string ConnectionsFile => Path.Combine(DataDir, "connections.json");
    public static string TrustFile => Path.Combine(DataDir, "trusted-hosts.json");
    public static string ErrorLog => Path.Combine(DataDir, "error.log");
}

/// <summary>Jednoduché ukladanie do JSON s atomickým zápisom.</summary>
public sealed class JsonStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _path;
    private readonly object _lock = new();

    public JsonStore(string path) => _path = path;

    public T Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return new T();
                var json = File.ReadAllText(_path, Encoding.UTF8);
                return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
            }
            catch
            {
                // Poškodený súbor nesmie zablokovať štart programu.
                try { File.Move(_path, _path + ".bad", true); } catch { }
                return new T();
            }
        }
    }

    public void Save(T value)
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
            File.Move(tmp, _path, true);
        }
    }
}

public sealed class TabState
{
    public string Path { get; set; } = "";
    public string SortColumn { get; set; } = "name";
    public bool SortAscending { get; set; } = true;
}

public sealed class PanelState
{
    public List<TabState> Tabs { get; set; } = new();
    public int ActiveTab { get; set; }
}

public sealed class AppSettings
{
    /// <summary>light, dark alebo system (podľa Windows)</summary>
    public string Theme { get; set; } = "system";
    /// <summary>via alebo m365 (štýl okna)</summary>
    public string Style { get; set; } = "via";
    /// <summary>Veľkosť písma v programe (px).</summary>
    public double FontSize { get; set; } = 14;
    public bool ConfirmDelete { get; set; } = true;
    public bool UseRecycleBin { get; set; } = true;
    public bool ShowHidden { get; set; } = true;
    /// <summary>Po štarte (s oneskorením) a potom každé 4 h hľadať novú verziu.</summary>
    public bool AutoUpdateCheck { get; set; } = true;
    /// <summary>Úvodná obrazovka: raz denne a po aktualizácii.</summary>
    public bool ShowSplash { get; set; } = true;
    public string? LastSplashDate { get; set; }
    public string? LastSplashVersion { get; set; }
    public VerifyMode Verify { get; set; } = VerifyMode.Size;
    /// <summary>Externý editor pre F4 (prázdne = vstavaný editor).</summary>
    public string? ExternalEditor { get; set; }
    public PanelState Left { get; set; } = new();
    public PanelState Right { get; set; } = new();
    public int ActivePanel { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
}

public enum RemoteProtocol { Ftp, Ftps, Sftp }

public sealed class ConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public RemoteProtocol Protocol { get; set; } = RemoteProtocol.Sftp;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    /// <summary>Heslo chránené cez Windows DPAPI (iba pre aktuálneho používateľa).</summary>
    public string? PasswordProtected { get; set; }
    public string? KeyFile { get; set; }
    public string InitialPath { get; set; } = "/";

    public string Scheme => Protocol switch
    {
        RemoteProtocol.Ftp => "ftp",
        RemoteProtocol.Ftps => "ftps",
        _ => "sftp"
    };

    public RemoteLocation ToLocation() =>
        new(Scheme, string.IsNullOrWhiteSpace(User) ? null : User, Host, Port, RemoteLocation.NormalizePath(InitialPath));

    public static int DefaultPort(RemoteProtocol p) => p == RemoteProtocol.Sftp ? 22 : 21;

    public override string ToString() => Name;
}

public sealed class ConnectionData
{
    public List<ConnectionProfile> Profiles { get; set; } = new();
}

public interface ISecretProtector
{
    bool CanProtect { get; }
    string Protect(string plain);
    string? Unprotect(string protectedText);
}

public static class SecretProtectors
{
    public static ISecretProtector CreateDefault() =>
        OperatingSystem.IsWindows() ? new DpapiProtector() : new UnavailableProtector();
}

/// <summary>Na systémoch bez DPAPI sa heslá neukladajú vôbec (radšej žiadne ako čitateľné).</summary>
public sealed class UnavailableProtector : ISecretProtector
{
    public bool CanProtect => false;
    public string Protect(string plain) => throw new PlatformNotSupportedException("Bezpečné ukladanie hesiel nie je dostupné.");
    public string? Unprotect(string protectedText) => null;
}

[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Via.Commander/v1");
    public bool CanProtect => true;

    public string Protect(string plain)
    {
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(data);
    }

    public string? Unprotect(string protectedText)
    {
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}

public sealed class ConnectionStore
{
    private readonly JsonStore<ConnectionData> _store;
    private readonly ISecretProtector _protector;
    private ConnectionData _data;

    public ConnectionStore(string path, ISecretProtector protector)
    {
        _store = new JsonStore<ConnectionData>(path);
        _protector = protector;
        _data = _store.Load();
    }

    public bool CanStorePasswords => _protector.CanProtect;
    public IReadOnlyList<ConnectionProfile> Profiles => _data.Profiles;

    public void Upsert(ConnectionProfile profile, string? newPassword = null, bool clearPassword = false)
    {
        if (newPassword is not null) profile.PasswordProtected = _protector.Protect(newPassword);
        else if (clearPassword) profile.PasswordProtected = null;
        var i = _data.Profiles.FindIndex(p => p.Id == profile.Id);
        if (i >= 0) _data.Profiles[i] = profile; else _data.Profiles.Add(profile);
        _store.Save(_data);
    }

    public void Remove(string id)
    {
        _data.Profiles.RemoveAll(p => p.Id == id);
        _store.Save(_data);
    }

    public string? GetPassword(ConnectionProfile p) =>
        p.PasswordProtected is null ? null : _protector.Unprotect(p.PasswordProtected);

    public ConnectionProfile? Find(RemoteLocation loc) =>
        _data.Profiles.FirstOrDefault(p =>
            string.Equals(p.Scheme, loc.Scheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Host, loc.Host, StringComparison.OrdinalIgnoreCase) &&
            p.Port == loc.Port &&
            (loc.User is null || string.Equals(p.User, loc.User, StringComparison.Ordinal)));
}

public sealed class TrustData
{
    public Dictionary<string, string> Fingerprints { get; set; } = new();
}

/// <summary>Zoznam odsúhlasených odtlačkov kľúčov SSH a certifikátov TLS.</summary>
public sealed class TrustStore
{
    private readonly JsonStore<TrustData>? _store;
    private readonly TrustData _data;

    public TrustStore(string? path)
    {
        _store = path is null ? null : new JsonStore<TrustData>(path);
        _data = _store?.Load() ?? new TrustData();
    }

    private static string Key(string kind, string host, int port) => $"{kind}:{host.ToLowerInvariant()}:{port}";

    public string? Get(string kind, string host, int port) =>
        _data.Fingerprints.TryGetValue(Key(kind, host, port), out var v) ? v : null;

    public void Set(string kind, string host, int port, string fingerprint)
    {
        lock (_data)
        {
            _data.Fingerprints[Key(kind, host, port)] = fingerprint;
            _store?.Save(_data);
        }
    }
}
