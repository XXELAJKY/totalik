using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ViaCommander.App.Services;
using ViaCommander.Core.Tools;

namespace ViaCommander.App.Dialogs;

/// <summary>Jednoduchý textový editor (F4). Číta a zapisuje cez VFS (disk, archív ZIP, FTP/SFTP).</summary>
public sealed class EditorWindow : Window
{
    private const int MaxBytes = 20 * 1024 * 1024;

    private readonly string _path;
    private readonly string _name;
    private readonly TextBox _box = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 3, 8, 3) };
    private Encoding _encoding = Encoding.UTF8;
    private bool _hasBom;
    private bool _lf;
    private bool _dirty;
    private bool _loaded;

    public EditorWindow(Window owner, string path, string displayName)
    {
        _path = path;
        _name = displayName;
        Owner = owner;
        Width = 900; Height = 660;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");
        UpdateTitle();

        _box.AcceptsReturn = true;
        _box.AcceptsTab = true;
        _box.FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont");
        _box.FontSize = 13;
        _box.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _box.BorderThickness = new Thickness(0, 1, 0, 1);
        _box.IsEnabled = false;
        _box.TextChanged += (_, _) => { if (_loaded && !_dirty) { _dirty = true; UpdateTitle(); } };
        _box.SelectionChanged += (_, _) => UpdateStatus();

        var dock = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 6) };
        var save = new Button { Content = "Uložiť (Ctrl+S)", Padding = new Thickness(10, 2, 10, 2) };
        save.Click += async (_, _) => await SaveAsync();
        bar.Children.Add(save);
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(_status);
        dock.Children.Add(_box);
        Content = dock;

        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await SaveAsync(); }
            else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        Closing += (_, e) =>
        {
            if (!_dirty) return;
            var r = MessageBox.Show(this, "Súbor má neuložené zmeny. Uložiť ich?", _name, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (r == MessageBoxResult.Yes)
            {
                e.Cancel = true;
                _ = SaveAndCloseAsync();
            }
        };
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task SaveAndCloseAsync()
    {
        if (await SaveAsync()) { _dirty = false; Close(); }
    }

    private void UpdateTitle() => Title = $"{(_dirty ? "* " : "")}{_name} – Editor";

    private void UpdateStatus()
    {
        var line = _box.GetLineIndexFromCharacterIndex(_box.SelectionStart);
        var col = _box.SelectionStart - Math.Max(0, _box.GetCharacterIndexFromLineIndex(Math.Max(0, line)));
        _status.Text = $"Riadok {line + 1}, stĺpec {col + 1}   {_encoding.WebName}{(_hasBom ? " (BOM)" : "")}   {(_lf ? "LF" : "CRLF")}";
    }

    private async Task LoadAsync()
    {
        try
        {
            var vfs = Svc.Current.Vfs;
            await using var s = await vfs.For(_path).OpenReadAsync(_path);
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            if (ms.Length > MaxBytes)
            {
                Dlg.Info(this, "Súbor je príliš veľký", $"Editor otvorí súbory do {MaxBytes / 1024 / 1024} MB. Na väčšie súbory použite zobrazenie (F3) alebo externý editor.", true);
                _dirty = false; Close(); return;
            }
            var data = ms.ToArray();
            if (TextDecoding.LooksBinary(data.AsSpan(0, Math.Min(data.Length, 8192))) &&
                !Dlg.Confirm(this, "Binárny súbor", "Súbor vyzerá ako binárny. Úpravy ako text ho môžu poškodiť. Naozaj otvoriť?", "Otvoriť", "Zrušiť", true))
            { Close(); return; }
            _encoding = TextDecoding.Detect(data.AsSpan(0, Math.Min(data.Length, 64 * 1024)), out var bom);
            _hasBom = bom > 0;
            var text = _encoding.GetString(data, bom, data.Length - bom);
            _lf = text.Contains('\n') && !text.Contains("\r\n");
            _box.Text = text;
            _box.IsEnabled = true;
            _loaded = true;
            _dirty = false;
            UpdateTitle();
            _box.Focus();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Editor " + _path);
            Dlg.Info(this, "Nedá sa otvoriť", ex.Message, true);
            _dirty = false;
            Close();
        }
    }

    private async Task<bool> SaveAsync()
    {
        if (!_loaded) return false;
        try
        {
            var text = _box.Text;
            if (_lf) text = text.Replace("\r\n", "\n");
            var body = _encoding.GetBytes(text);
            var pre = _hasBom ? _encoding.GetPreamble() : Array.Empty<byte>();
            var vfs = Svc.Current.Vfs;
            var provider = vfs.For(_path);
            await using (var w = await provider.OpenWriteAsync(_path, pre.Length + body.Length, DateTime.UtcNow))
            {
                await w.WriteAsync(pre);
                await w.WriteAsync(body);
                await w.FlushAsync();
            }
            _dirty = false;
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Editor save " + _path);
            Dlg.Info(this, "Uloženie zlyhalo", ex.Message, true);
            return false;
        }
    }
}
