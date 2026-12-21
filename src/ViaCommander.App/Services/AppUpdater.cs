using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using ViaCommander.Core.Config;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Updates;

namespace ViaCommander.App.Services;

public enum UpdateState { Idle, Checking, Downloading, Ready, Failed }

/// <summary>
/// Automatické aktualizácie: kontrola po štarte (oneskorene) a každé 4 h, stiahnutie na pozadí s overením SHA-256,
/// po kliknutí na „Nainštalovať“ výmena exe a opätovné spustenie. Chyby idú len do logu, nikdy nezhodia program.
/// </summary>
public static class AppUpdater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly UpdateService Service = new(Http);
    private static DispatcherTimer? _timer;
    private static int _busy;

    public static UpdateState State { get; private set; }
    public static string? AvailableVersion { get; private set; }
    public static string? LastError { get; private set; }
    public static double Progress { get; private set; }
    private static string? _readyFile;

    public static event Action? Changed;

    public static string CurrentVersion
    {
        get
        {
            var v = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";
            return v.Split('+')[0];
        }
    }

    /// <summary>Spustí plánovač: prvá kontrola o 60 s, potom každé 4 hodiny (ak je zapnutá v nastaveniach).</summary>
    public static void Start()
    {
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        first.Tick += async (_, _) =>
        {
            first.Stop();
            await TickAsync();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(4) };
            _timer.Tick += async (_, _) => await TickAsync();
            _timer.Start();
        };
        first.Start();
    }

    private static async Task TickAsync()
    {
        if (Svc.Current.Settings.AutoUpdateCheck) await CheckAsync(manual: false);
    }

    /// <summary>Skontroluje a prípadne stiahne novú verziu. Pri ručnej kontrole sa chyba uloží do LastError.</summary>
    public static async Task CheckAsync(bool manual)
    {
        if (State is UpdateState.Ready or UpdateState.Downloading) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            Set(UpdateState.Checking);
            LastError = null;
            var m = await Service.CheckAsync(CurrentVersion);
            if (m is null) { AvailableVersion = null; Set(UpdateState.Idle); return; }

            AvailableVersion = m.Version;
            Progress = 0;
            Set(UpdateState.Downloading);
            var dir = Path.Combine(Path.GetTempPath(), "ViaCommander-update");
            _readyFile = await Service.DownloadAsync(m, dir, new Progress<double>(p => { Progress = p; Changed?.Invoke(); }));
            Set(UpdateState.Ready);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ErrorLog.Write(ex, "Aktualizácie");
            Set(manual ? UpdateState.Failed : UpdateState.Idle);
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    /// <summary>Nahradí bežiaci exe stiahnutým a program spustí znova. Vráti text chyby alebo null, ak sa začalo.</summary>
    public static string? InstallNow()
    {
        try
        {
            if (State != UpdateState.Ready || _readyFile is null || !File.Exists(_readyFile)) return "Aktualizácia nie je pripravená.";
            var target = Environment.ProcessPath ?? throw new InvalidOperationException("Neznáma cesta programu.");
            if (!CanWrite(Path.GetDirectoryName(target)!))
                return $"Do priečinka programu nemožno zapisovať. Spustite novú verziu ručne zo súboru:\n{_readyFile}";

            var script = Path.Combine(Path.GetTempPath(), "ViaCommander-update", "apply.cmd");
            var q = (string s) => s.Replace("%", "%%");
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("set /a n=0");
            sb.AppendLine(":copy");
            sb.AppendLine($"copy /y \"{q(_readyFile)}\" \"{q(target)}\" >nul 2>&1");
            sb.AppendLine("if not errorlevel 1 goto done");
            sb.AppendLine("set /a n+=1");
            sb.AppendLine("if %n% geq 40 goto fail");
            sb.AppendLine("ping 127.0.0.1 -n 2 >nul");
            sb.AppendLine("goto copy");
            sb.AppendLine(":done");
            sb.AppendLine($"del \"{q(_readyFile)}\" >nul 2>&1");
            sb.AppendLine($"start \"\" \"{q(target)}\"");
            sb.AppendLine("goto end");
            sb.AppendLine(":fail");
            sb.AppendLine($"start \"\" explorer /select,\"{q(_readyFile)}\"");
            sb.AppendLine(":end");
            sb.AppendLine("(goto) 2>nul & del \"%~f0\"");
            File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
            return null;
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Aktualizácie");
            return ex.Message;
        }
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            var f = Path.Combine(dir, ".vc-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(f, new byte[1]);
            File.Delete(f);
            return true;
        }
        catch { return false; }
    }

    private static void Set(UpdateState s) { State = s; Changed?.Invoke(); }
}
