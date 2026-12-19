using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ViaCommander.App.Services;
using ViaCommander.Core.Tools;

namespace ViaCommander.App.Dialogs;

/// <summary>Zobrazenie súboru (F3): text, hex a obrázok. Číta cez VFS, takže funguje aj v archívoch a na serveroch.</summary>
public sealed class ViewerWindow : Window
{
    private const int MaxLoad = 64 * 1024 * 1024;
    private const int MaxText = 8 * 1024 * 1024;
    private const int HexPage = 64 * 1024;

    private readonly string _path;
    private readonly TextBox _text = new();
    private readonly Image _image = new();
    private readonly ScrollViewer _imageHost = new();
    private readonly TextBlock _info = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _find = new() { Width = 160, Margin = new Thickness(10, 0, 4, 0) };
    private readonly RadioButton _modeText = new() { Content = "Text", Margin = new Thickness(0, 0, 8, 0), GroupName = "m", IsChecked = true };
    private readonly RadioButton _modeHex = new() { Content = "Hex", Margin = new Thickness(0, 0, 8, 0), GroupName = "m" };
    private readonly RadioButton _modeImg = new() { Content = "Obrázok", GroupName = "m" };
    private readonly Button _prev = new() { Content = "◀", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 2, 0) };
    private readonly Button _next = new() { Content = "▶", Padding = new Thickness(8, 1, 8, 1) };
    private readonly CheckBox _wrap = new() { Content = "Zalamovať", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private byte[] _data = Array.Empty<byte>();
    private bool _truncated;
    private Encoding _encoding = Encoding.UTF8;
    private int _hexPage;
    private bool _loaded;

    public ViewerWindow(Window owner, string path, string displayName)
    {
        _path = path;
        Owner = owner;
        Title = $"{displayName} – Zobrazenie";
        Width = 960; Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");

        var dock = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 6) };
        bar.Children.Add(_modeText); bar.Children.Add(_modeHex); bar.Children.Add(_modeImg);
        bar.Children.Add(_prev); bar.Children.Add(_next);
        bar.Children.Add(_wrap);
        bar.Children.Add(_find);
        var findBtn = new Button { Content = "Hľadať (F3)", Padding = new Thickness(8, 1, 8, 1) };
        bar.Children.Add(findBtn);
        bar.Children.Add(_info);
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        _text.IsReadOnly = true;
        _text.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        _text.FontSize = 13;
        _text.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.BorderThickness = new Thickness(0, 1, 0, 0);
        _text.IsInactiveSelectionHighlightEnabled = true;
        _imageHost.Content = _image;
        _imageHost.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _imageHost.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _imageHost.Visibility = Visibility.Collapsed;
        _image.Stretch = Stretch.None;
        var host = new Grid();
        host.Children.Add(_text);
        host.Children.Add(_imageHost);
        dock.Children.Add(host);
        Content = dock;

        _modeText.Checked += (_, _) => Render();
        _modeHex.Checked += (_, _) => { _hexPage = 0; Render(); };
        _modeImg.Checked += (_, _) => Render();
        _wrap.Checked += (_, _) => ApplyWrap();
        _wrap.Unchecked += (_, _) => ApplyWrap();
        _prev.Click += (_, _) => { if (_hexPage > 0) { _hexPage--; Render(); } };
        _next.Click += (_, _) => { if ((_hexPage + 1) * HexPage < _data.Length) { _hexPage++; Render(); } };
        findBtn.Click += (_, _) => FindNext();
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter) { FindNext(); e.Handled = true; } };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F3 && !_find.IsKeyboardFocused) { if (string.IsNullOrEmpty(_find.Text)) _find.Focus(); else FindNext(); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _find.Focus(); _find.SelectAll(); e.Handled = true; }
        };
        Loaded += async (_, _) => await LoadAsync();
    }

    private void ApplyWrap()
    {
        _text.TextWrapping = _wrap.IsChecked == true && _modeText.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private async Task LoadAsync()
    {
        try
        {
            _info.Text = "Načítavam…";
            var vfs = Svc.Current.Vfs;
            await using var s = await vfs.For(_path).OpenReadAsync(_path);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while (ms.Length < MaxLoad && (n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, MaxLoad - ms.Length)))) > 0)
                ms.Write(buf, 0, n);
            _truncated = ms.Length >= MaxLoad;
            _data = ms.ToArray();
            _encoding = TextDecoding.Detect(_data.AsSpan(0, Math.Min(_data.Length, 64 * 1024)), out _);
            var ext = Path.GetExtension(_path).ToLowerInvariant();
            var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".ico" or ".tif" or ".tiff" or ".webp";
            var binary = TextDecoding.LooksBinary(_data.AsSpan(0, Math.Min(_data.Length, 8192)));
            _loaded = true;
            if (isImage) _modeImg.IsChecked = true;
            else if (binary) _modeHex.IsChecked = true;
            else Render();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Viewer " + _path);
            _info.Text = "";
            _text.Text = "Súbor sa nepodarilo načítať:\n" + ex.Message;
        }
    }

    private void Render()
    {
        if (!_loaded) return;
        ApplyWrap();
        var more = _truncated ? $" (načítaných prvých {MaxLoad / 1024 / 1024} MB)" : "";
        _prev.IsEnabled = _next.IsEnabled = _modeHex.IsChecked == true;
        _wrap.IsEnabled = _modeText.IsChecked == true;
        if (_modeImg.IsChecked == true)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(_data);
                bmp.EndInit();
                bmp.Freeze();
                _image.Source = bmp;
                _imageHost.Visibility = Visibility.Visible;
                _text.Visibility = Visibility.Collapsed;
                _info.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight} px   {SizeFormatter.Format(_data.Length)}";
                return;
            }
            catch
            {
                _modeHex.IsChecked = true;   // nie je obrázok
                return;
            }
        }
        _imageHost.Visibility = Visibility.Collapsed;
        _text.Visibility = Visibility.Visible;
        if (_modeHex.IsChecked == true)
        {
            var start = _hexPage * HexPage;
            var len = Math.Min(HexPage, _data.Length - start);
            _text.Text = HexFormatter.Format(_data.AsSpan(start, Math.Max(0, len)), start);
            var pages = Math.Max(1, (_data.Length + HexPage - 1) / HexPage);
            _info.Text = $"Strana {_hexPage + 1}/{pages}   {SizeFormatter.Format(_data.Length)}{more}";
        }
        else
        {
            var take = Math.Min(_data.Length, MaxText);
            var skip = 0;
            _encoding = TextDecoding.Detect(_data.AsSpan(0, Math.Min(_data.Length, 64 * 1024)), out skip);
            _text.Text = _encoding.GetString(_data, skip, take - skip);
            var cut = _data.Length > MaxText ? $"   zobrazených prvých {MaxText / 1024 / 1024} MB" : "";
            _info.Text = $"{_encoding.WebName}   {SizeFormatter.Format(_data.Length)}{more}{cut}";
        }
        _text.ScrollToHome();
    }

    private void FindNext()
    {
        var q = _find.Text;
        if (string.IsNullOrEmpty(q) || _text.Visibility != Visibility.Visible) return;
        var start = _text.SelectionStart + _text.SelectionLength;
        var i = _text.Text.IndexOf(q, Math.Min(start, _text.Text.Length), StringComparison.CurrentCultureIgnoreCase);
        if (i < 0) i = _text.Text.IndexOf(q, 0, StringComparison.CurrentCultureIgnoreCase);
        if (i < 0) { _info.Text = "Nenájdené: " + q; return; }
        _text.Focus();
        _text.Select(i, q.Length);
        _text.ScrollToLine(_text.GetLineIndexFromCharacterIndex(i));
    }
}
