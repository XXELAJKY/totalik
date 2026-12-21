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
            Appearance.Apply();
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => { if (s is Window w) Appearance.ApplyTo(w); }));
            CleanTempCache();
            AppUpdater.Start();
            new MainWindow().Show();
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
