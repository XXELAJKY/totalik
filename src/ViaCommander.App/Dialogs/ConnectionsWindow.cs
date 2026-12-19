using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ViaCommander.App.Services;
using ViaCommander.Core.Config;

namespace ViaCommander.App.Dialogs;

/// <summary>Správca pripojení (Ctrl+F): uložené profily FTP/FTPS/SFTP. Heslá sa ukladajú iba šifrované (Windows DPAPI).</summary>
public sealed class ConnectionsWindow : Window
{
    private readonly ListBox _list = new() { MinHeight = 220 };
    private readonly ConnectionStore _store;

    public string? ResultPath { get; private set; }

    public ConnectionsWindow(Window owner)
    {
        Owner = owner;
        _store = Svc.Current.Connections;
        Title = "Pripojenia FTP / FTPS / SFTP";
        Width = 520; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(Dlg.Label("Uložené pripojenia (dvojklik = pripojiť):"));
        _list.DisplayMemberPath = nameof(ConnectionProfile.Name);
        root.Children.Add(_list);
        if (!_store.CanStorePasswords)
            root.Children.Add(Dlg.Label("Na tomto systéme nie je dostupné bezpečné ukladanie hesiel – heslo sa bude pýtať pri každom pripojení.", true, new Thickness(0, 8, 0, 0)));
        var bar = Dlg.Buttons();
        bar.HorizontalAlignment = HorizontalAlignment.Stretch;
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var grid = new Grid();
        grid.Children.Add(left); grid.Children.Add(right);
        Dlg.AddButton(left, "Nové…", false, false, () => Edit(null));
        left.Children[0].SetValue(MarginProperty, new Thickness(0));
        Dlg.AddButton(left, "Upraviť…", false, false, () => { if (_list.SelectedItem is ConnectionProfile p) Edit(p); });
        Dlg.AddButton(left, "Zmazať", false, false, Delete);
        Dlg.AddButton(right, "Pripojiť", true, false, Connect);
        Dlg.AddButton(right, "Zavrieť", false, true, Close);
        root.Children.Add(new Border { Margin = new Thickness(0, 14, 0, 0), Child = grid });
        Content = root;
        _list.MouseDoubleClick += (_, _) => Connect();
        Refresh();
    }

    private void Refresh(string? selectId = null)
    {
        _list.ItemsSource = null;
        _list.ItemsSource = _store.Profiles.ToList();
        var sel = _store.Profiles.FirstOrDefault(p => p.Id == selectId) ?? _store.Profiles.FirstOrDefault();
        if (sel is not null) _list.SelectedItem = _list.Items.OfType<ConnectionProfile>().FirstOrDefault(p => p.Id == sel.Id);
    }

    private void Connect()
    {
        if (_list.SelectedItem is not ConnectionProfile p) return;
        ResultPath = p.ToLocation().ToString();
        DialogResult = true;
    }

    private void Delete()
    {
        if (_list.SelectedItem is not ConnectionProfile p) return;
        if (!Dlg.Confirm(this, "Zmazať pripojenie", $"Zmazať pripojenie „{p.Name}“ aj s uloženým heslom?", "Zmazať", "Zrušiť")) return;
        _store.Remove(p.Id);
        Refresh();
    }

    private void Edit(ConnectionProfile? existing)
    {
        var isNew = existing is null;
        var p = existing is null ? new ConnectionProfile { Name = "Nové pripojenie" } : Clone(existing);
        var w = Dlg.Create(this, isNew ? "Nové pripojenie" : "Upraviť pripojenie", 460);
        var root = new StackPanel { Margin = new Thickness(16) };
        TextBox Field(string label, string value)
        {
            root.Children.Add(Dlg.Label(label, false, new Thickness(0, 6, 0, 2)));
            var tb = new TextBox { Text = value, Padding = new Thickness(3) };
            root.Children.Add(tb);
            return tb;
        }
        var name = Field("Názov:", p.Name);
        root.Children.Add(Dlg.Label("Protokol:", false, new Thickness(0, 6, 0, 2)));
        var proto = new ComboBox { ItemsSource = new[] { "SFTP (SSH)", "FTPS (FTP cez TLS)", "FTP (nešifrované)" } };
        proto.SelectedIndex = p.Protocol switch { RemoteProtocol.Sftp => 0, RemoteProtocol.Ftps => 1, _ => 2 };
        root.Children.Add(proto);
        var host = Field("Server:", p.Host);
        var port = Field("Port:", p.Port.ToString());
        var user = Field("Používateľ:", p.User);
        root.Children.Add(Dlg.Label(existing?.PasswordProtected is null ? "Heslo (uloží sa šifrovane):" : "Heslo (nechajte prázdne, ak sa nemá zmeniť):", false, new Thickness(0, 6, 0, 2)));
        var pass = new PasswordBox { Padding = new Thickness(3), IsEnabled = _store.CanStorePasswords };
        root.Children.Add(pass);
        var clear = new CheckBox { Content = "Zmazať uložené heslo", Margin = new Thickness(0, 4, 0, 0), Visibility = existing?.PasswordProtected is null ? Visibility.Collapsed : Visibility.Visible };
        root.Children.Add(clear);
        var key = Field("Súbor so súkromným kľúčom SSH (nepovinné):", p.KeyFile ?? "");
        var path = Field("Začiatočný priečinok:", p.InitialPath);
        proto.SelectionChanged += (_, _) =>
        {
            var np = proto.SelectedIndex switch { 0 => RemoteProtocol.Sftp, 1 => RemoteProtocol.Ftps, _ => RemoteProtocol.Ftp };
            if (int.TryParse(port.Text, out var cur) && (cur == 21 || cur == 22)) port.Text = ConnectionProfile.DefaultPort(np).ToString();
        };
        var ok = false;
        var bar = Dlg.Buttons();
        Dlg.AddButton(bar, "Uložiť", true, false, () =>
        {
            if (string.IsNullOrWhiteSpace(host.Text)) { Dlg.Info(w, "Chýba server", "Zadajte adresu servera."); return; }
            if (!int.TryParse(port.Text, out var pn) || pn is < 1 or > 65535) { Dlg.Info(w, "Neplatný port", "Port musí byť číslo 1–65535."); return; }
            p.Name = string.IsNullOrWhiteSpace(name.Text) ? host.Text.Trim() : name.Text.Trim();
            p.Protocol = proto.SelectedIndex switch { 0 => RemoteProtocol.Sftp, 1 => RemoteProtocol.Ftps, _ => RemoteProtocol.Ftp };
            p.Host = host.Text.Trim();
            p.Port = pn;
            p.User = user.Text.Trim();
            p.KeyFile = string.IsNullOrWhiteSpace(key.Text) ? null : key.Text.Trim();
            p.InitialPath = string.IsNullOrWhiteSpace(path.Text) ? "/" : path.Text.Trim();
            ok = true;
            w.Close();
        });
        Dlg.AddButton(bar, "Zrušiť", false, true, () => w.Close());
        root.Children.Add(bar);
        w.Content = root;
        w.ShowDialog();
        if (!ok) return;
        try
        {
            _store.Upsert(p, pass.Password.Length > 0 && _store.CanStorePasswords ? pass.Password : null, clear.IsChecked == true);
        }
        catch (Exception ex) { Dlg.Info(this, "Uloženie zlyhalo", ex.Message, true); }
        Refresh(p.Id);
    }

    private static ConnectionProfile Clone(ConnectionProfile s) => new()
    {
        Id = s.Id, Name = s.Name, Protocol = s.Protocol, Host = s.Host, Port = s.Port, User = s.User,
        PasswordProtected = s.PasswordProtected, KeyFile = s.KeyFile, InitialPath = s.InitialPath
    };
}
