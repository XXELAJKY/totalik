using ViaCommander.Core.Config;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.App.Services;

/// <summary>Spoločné služby aplikácie (nastavenia, virtuálny súborový systém, fronta operácií).</summary>
public sealed class Svc : IDisposable
{
    public static Svc Current { get; private set; } = null!;

    private readonly JsonStore<AppSettings> _settingsStore;

    public AppSettings Settings { get; private set; }
    public ConnectionStore Connections { get; }
    public TrustStore Trust { get; }
    public VfsRouter Vfs { get; }
    public OperationQueue Queue { get; }
    public UiPrompts Prompts { get; } = new();

    public static Svc Create()
    {
        AppPaths.Initialize();
        Current = new Svc();
        return Current;
    }

    private Svc()
    {
        _settingsStore = new JsonStore<AppSettings>(AppPaths.SettingsFile);
        Settings = _settingsStore.Load();
        Connections = new ConnectionStore(AppPaths.ConnectionsFile, SecretProtectors.CreateDefault());
        Trust = new TrustStore(AppPaths.TrustFile);
        Vfs = VfsRouter.CreateDefault(Prompts, Connections, Trust, RecycleBin.CreateDefault());
        Queue = new OperationQueue(new OperationRunner(Vfs), () => new WpfOperationUi());
    }

    public void SaveSettings() => _settingsStore.Save(Settings);

    public void Dispose()
    {
        try { Queue.Dispose(); } catch { }
        try { Vfs.Dispose(); } catch { }
    }
}
