using System.Windows;
using System.Windows.Threading;
using ViaCommander.App.Dialogs;
using ViaCommander.App.Services;
using ViaCommander.Core.Tools;

namespace ViaCommander.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) ErrorLog.Write(ex, "Neošetrená chyba");
        };
        try
        {
            Svc.Create();
            SplashWindow? splash = null;
            DateTime splashAt = default;
            if (SplashWindow.ShouldShow())
            {
                splash = new SplashWindow();
                splash.Show();
                splashAt = DateTime.UtcNow;
                splash.Report("Načítavam nastavenia…", 0.2);
                SplashWindow.MarkShown();
            }
            Appearance.Apply();
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => { if (s is Window w) Appearance.ApplyTo(w); }));
            CleanTempCache();
            AppUpdater.Start();
            splash?.Report("Pripravujem okno…", 0.55);
            var main = new MainWindow();
            MainWindow = main; // úvodná obrazovka vznikla skôr, no hlavné okno je MainWindow (inak jej zatvorenie ukončí program)
            main.Show();
            if (splash is not null)
            {
                splash.Report("Hotovo", 1.0);
                // ukáž aspoň ~1,5 s, potom zavri (kliknutie alebo kláves zavrie hneď)
                var wait = TimeSpan.FromMilliseconds(1500) - (DateTime.UtcNow - splashAt);
                var tm = new DispatcherTimer { Interval = wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(100) };
                tm.Tick += (_, _) => { tm.Stop(); try { splash.Close(); } catch { } main.Activate(); };
                tm.Start();
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Štart");
            MessageBox.Show("Program sa nepodarilo spustiť:\n\n" + ex.Message, "Via.Commander", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write(e.Exception, "Neošetrená chyba v okne");
        MessageBox.Show("Nastala neočakávaná chyba:\n\n" + e.Exception.Message + "\n\nPodrobnosti sú v súbore error.log v priečinku s nastaveniami.",
            "Via.Commander", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    /// <summary>Zmaže starú dočasnú pamäť rozbalených archívov (tar.gz/bz2/xz) staršiu ako deň.</summary>
    private static void CleanTempCache()
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ViaCommander-cache");
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Svc.Current?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
