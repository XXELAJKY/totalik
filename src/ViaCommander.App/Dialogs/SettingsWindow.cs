using System.Windows;
using System.Windows.Controls;
using ViaCommander.App.Services;
using ViaCommander.Core.Operations;

namespace ViaCommander.App.Dialogs;

public sealed class SettingsWindow : Window
{
    public SettingsWindow(Window owner)
    {
        Owner = owner;
        var s = Svc.Current.Settings;
        Title = "Nastavenie";
        Width = 460; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Dlg.Label("Štýl okna:", false, new Thickness(0, 0, 0, 2)));
        var style = new ComboBox { ItemsSource = new[] { "Via.Commander", "Microsoft 365" }, SelectedIndex = s.Style == "m365" ? 1 : 0 };
        root.Children.Add(style);
        root.Children.Add(Dlg.Label("Téma:", false, new Thickness(0, 10, 0, 2)));
        var theme = new ComboBox { ItemsSource = new[] { "Svetlá", "Tmavá", "Podľa systému" }, SelectedIndex = s.Theme == "light" ? 0 : s.Theme == "dark" ? 1 : 2 };
        root.Children.Add(theme);
        root.Children.Add(Dlg.Label("Veľkosť písma:", false, new Thickness(0, 10, 0, 2)));
        var sizes = new[] { 12, 13, 14, 15, 16, 18 };
        var font = new ComboBox { ItemsSource = sizes.Select(x => x + " px").ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(sizes, (int)Math.Round(s.FontSize))) };
        root.Children.Add(font);
        root.Children.Add(new Separator { Margin = new Thickness(0, 14, 0, 12) });
        var autoUpd = new CheckBox { Content = "Automaticky hľadať aktualizácie (po štarte a každé 4 h)", IsChecked = s.AutoUpdateCheck, Margin = new Thickness(0, 0, 0, 6) };
        root.Children.Add(autoUpd);
        var splashChk = new CheckBox { Content = "Úvodná obrazovka (raz denne a po aktualizácii)", IsChecked = s.ShowSplash, Margin = new Thickness(0, 0, 0, 6) };
        root.Children.Add(splashChk);
        var confirm = new CheckBox { Content = "Pýtať sa pred zmazaním", IsChecked = s.ConfirmDelete, Margin = new Thickness(0, 0, 0, 6) };
        var recycle = new CheckBox { Content = "Mazať do koša (iba lokálne súbory)", IsChecked = s.UseRecycleBin, Margin = new Thickness(0, 0, 0, 6) };
        var hidden = new CheckBox { Content = "Zobrazovať skryté súbory", IsChecked = s.ShowHidden, Margin = new Thickness(0, 0, 0, 6) };
        root.Children.Add(confirm); root.Children.Add(recycle); root.Children.Add(hidden);
        root.Children.Add(Dlg.Label("Kontrola po kopírovaní:", false, new Thickness(0, 8, 0, 2)));
        var verify = new ComboBox { ItemsSource = new[] { "Žiadna", "Porovnať veľkosť", "Porovnať kontrolný súčet SHA-256 (pomalšie)" } };
        verify.SelectedIndex = s.Verify switch { VerifyMode.None => 0, VerifyMode.Size => 1, _ => 2 };
        root.Children.Add(verify);
        root.Children.Add(Dlg.Label("Externý editor pre F4 (prázdne = vstavaný editor):", false, new Thickness(0, 10, 0, 2)));
        var editor = new TextBox { Text = s.ExternalEditor ?? "", Padding = new Thickness(3) };
        root.Children.Add(editor);
        var bar = Dlg.Buttons();
        Dlg.AddButton(bar, "OK", true, false, () =>
        {
            s.Style = style.SelectedIndex == 1 ? "m365" : "via";
            s.Theme = theme.SelectedIndex switch { 0 => "light", 1 => "dark", _ => "system" };
            s.FontSize = sizes[Math.Max(0, font.SelectedIndex)];
            s.AutoUpdateCheck = autoUpd.IsChecked == true;
            s.ShowSplash = splashChk.IsChecked == true;
            s.ConfirmDelete = confirm.IsChecked == true;
            s.UseRecycleBin = recycle.IsChecked == true;
            s.ShowHidden = hidden.IsChecked == true;
            s.Verify = verify.SelectedIndex switch { 0 => VerifyMode.None, 1 => VerifyMode.Size, _ => VerifyMode.Hash };
            s.ExternalEditor = string.IsNullOrWhiteSpace(editor.Text) ? null : editor.Text.Trim().Trim('"');
            Svc.Current.SaveSettings();
            Appearance.Apply();
            DialogResult = true;
        });
        Dlg.AddButton(bar, "Zrušiť", false, true, Close);
        root.Children.Add(bar);
        Content = root;
    }
}
