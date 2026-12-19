using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Resources;
using ViaCommander.App.Dialogs;

namespace ViaCommander.App.Services;

/// <summary>Používateľská príručka: jeden HTML súbor so snímkami, zabudovaný v programe. Otvára sa v predvolenom prehliadači.</summary>
public static class HelpManual
{
    public static void Open(Window? owner)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Prirucka.html"));
            if (info is null) throw new FileNotFoundException("Príručka nie je súčasťou programu.");
            var dir = Path.Combine(Path.GetTempPath(), "ViaCommander-help");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "Prirucka.html");
            using (var src = info.Stream)
            using (var dst = File.Create(file))
                src.CopyTo(dst);
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dlg.Info(owner, "Príručku sa nepodarilo otvoriť", ex.Message, true);
        }
    }
}
