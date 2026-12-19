using System.Windows;
using System.Windows.Controls;
using ViaCommander.App.Services;
using ViaCommander.Core.Operations;

namespace ViaCommander.App.Dialogs;

public static class CopyMoveDialog
{
    /// <summary>Vráti cieľ a režim kontroly, alebo null pri zrušení.</summary>
    public static (string Target, VerifyMode Verify)? Show(Window owner, string title, string prompt, string target)
    {
        var w = Dlg.Create(owner, title, 520);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Dlg.Label(prompt));
        var box = new TextBox { Text = target, Padding = new Thickness(4, 3, 4, 3) };
        root.Children.Add(box);
        root.Children.Add(Dlg.Label("Kontrola po skopírovaní:", false, new Thickness(0, 10, 0, 2)));
        var verify = new ComboBox { ItemsSource = new[] { "Žiadna", "Porovnať veľkosť", "SHA-256 (pomalšie)" } };
        verify.SelectedIndex = Svc.Current.Settings.Verify switch { VerifyMode.None => 0, VerifyMode.Size => 1, _ => 2 };
        root.Children.Add(verify);
        (string, VerifyMode)? result = null;
        var bar = Dlg.Buttons();
        Dlg.AddButton(bar, "OK", true, false, () =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            result = (box.Text.Trim(), verify.SelectedIndex switch { 0 => VerifyMode.None, 1 => VerifyMode.Size, _ => VerifyMode.Hash });
            w.Close();
        });
        Dlg.AddButton(bar, "Zrušiť", false, true, () => w.Close());
        root.Children.Add(bar);
        w.Content = root;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        w.ShowDialog();
        return result;
    }
}
