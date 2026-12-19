using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ViaCommander.App.Services;
using ViaCommander.Core.Tools;

namespace ViaCommander.App.Dialogs;

/// <summary>Hľadanie súborov (Alt+F7): podľa masky, textu vo vnútri, veľkosti; vie prehľadávať aj archívy.</summary>
public sealed class SearchWindow : Window
{
    public sealed record Row(string Name, string Folder, string Size, string Date, string Where, SearchHit Hit);

    private readonly TextBox _root = new(), _mask = new() { Text = "*.*" }, _text = new(), _min = new(), _max = new();
    private readonly CheckBox _case = new() { Content = "Rozlišovať veľké/malé" };
    private readonly CheckBox _sub = new() { Content = "Podpriečinky", IsChecked = true };
    private readonly CheckBox _arc = new() { Content = "Aj v archívoch" };
    private readonly CheckBox _bin = new() { Content = "Aj binárne súbory" };
    private readonly Button _go = new() { Content = "Hľadať", IsDefault = true, MinWidth = 90, Padding = new Thickness(10, 4, 10, 4) };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListView _list = new();
    private readonly ObservableCollection<Row> _rows = new();
    private readonly Action<string> _goTo;
    private readonly Action<string, string> _view;
    private CancellationTokenSource? _cts;

    public SearchWindow(Window owner, string startPath, Action<string> goToFile, Action<string, string> viewFile)
    {
        Owner = owner;
        _goTo = goToFile;
        _view = viewFile;
        Title = "Hľadať súbory";
        Width = 860; Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");
        _root.Text = startPath;

        var form = new Grid { Margin = new Thickness(12, 12, 12, 6) };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Add(UIElement e, int r, int c, int span = 1) { Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, span); form.Children.Add(e); }
        TextBlock L(string t) => new() { Text = t, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in new[] { _root, _mask, _text, _min, _max }) t.Padding = new Thickness(3);
        _root.Margin = _mask.Margin = _text.Margin = new Thickness(0, 0, 0, 6);
        Add(L("Hľadať v:"), 0, 0); Add(_root, 0, 1, 3);
        Add(L("Názov (maska):"), 1, 0); Add(_mask, 1, 1);
        Add(L("Text v súbore:"), 2, 0); Add(_text, 2, 1, 3);
        var opts = new WrapPanel();
        foreach (var c in new[] { _case, _sub, _arc, _bin }) { c.Margin = new Thickness(0, 4, 16, 4); opts.Children.Add(c); }
        Add(opts, 3, 0, 4);
        var maskHint = new TextBlock { Text = "napr. *.log;*.txt|*.tmp  (po | sú výnimky)", Margin = new Thickness(10, 0, 0, 6), Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("MutedFg"), VerticalAlignment = VerticalAlignment.Center };
        Add(maskHint, 1, 2, 2);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 12, 6) };
        var showBtn = new Button { Content = "Zobraziť (F3)", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
        var goBtn = new Button { Content = "Prejsť na súbor", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4) };
        var close = new Button { Content = "Zavrieť", IsCancel = true, Margin = new Thickness(6, 0, 0, 0), MinWidth = 80, Padding = new Thickness(10, 4, 10, 4) };
        buttons.Children.Add(showBtn); buttons.Children.Add(goBtn); buttons.Children.Add(_go); buttons.Children.Add(close);

        var gv = new GridView();
        void Col(string h, string path, double w) => gv.Columns.Add(new GridViewColumn { Header = h, Width = w, DisplayMemberBinding = new System.Windows.Data.Binding(path) });
        Col("Názov", nameof(Row.Name), 200); Col("Priečinok", nameof(Row.Folder), 300); Col("Veľkosť", nameof(Row.Size), 80); Col("Dátum", nameof(Row.Date), 110); Col("Nájdené", nameof(Row.Where), 120);
        _list.View = gv;
        _list.ItemsSource = _rows;
        _list.Margin = new Thickness(12, 0, 12, 0);

        var dock = new DockPanel();
        var top = new StackPanel();
        top.Children.Add(form);
        DockPanel.SetDock(top, Dock.Top);
        var bottom = new StackPanel();
        bottom.Children.Add(buttons);
        _status.Margin = new Thickness(12, 0, 12, 8);
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(top); dock.Children.Add(bottom); dock.Children.Add(_list);
        Content = dock;

        _go.Click += async (_, _) => { if (_cts is null) await StartAsync(); else _cts.Cancel(); };
        goBtn.Click += (_, _) => GoToSelected();
        showBtn.Click += (_, _) => ViewSelected();
        _list.MouseDoubleClick += (_, _) => GoToSelected();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F3) { ViewSelected(); e.Handled = true; } };
        Closing += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => _text.Focus();
    }

    private void GoToSelected()
    {
        if (_list.SelectedItem is Row r) { _goTo(r.Hit.Entry.FullPath); Close(); }
    }

    private void ViewSelected()
    {
        if (_list.SelectedItem is Row r) _view(r.Hit.Entry.FullPath, r.Name);
    }

    private static long? ParseSize(string s) => long.TryParse(s.Trim(), out var v) ? v : null;

    private async Task StartAsync()
    {
        _rows.Clear();
        var c = new SearchCriteria
        {
            RootPath = _root.Text.Trim(),
            NameMask = string.IsNullOrWhiteSpace(_mask.Text) ? "*" : _mask.Text,
            Text = string.IsNullOrEmpty(_text.Text) ? null : _text.Text,
            TextCaseSensitive = _case.IsChecked == true,
            Recursive = _sub.IsChecked == true,
            SearchInArchives = _arc.IsChecked == true,
            SearchBinaryFiles = _bin.IsChecked == true
        };
        _cts = new CancellationTokenSource();
        _go.Content = "Zastaviť";
        var count = 0;
        var progress = new Progress<string>(d => _status.Text = "Prehľadávam: " + d);
        try
        {
            var searcher = new FileSearcher(Svc.Current.Vfs);
            await foreach (var hit in searcher.SearchAsync(c, progress, _cts.Token))
            {
                var e = hit.Entry;
                var folder = Svc.Current.Vfs.GetParent(e.FullPath) ?? "";
                var where = hit.LineNumber is { } ln ? $"r. {ln}: {hit.Snippet}" : "";
                _rows.Add(new Row(e.Name, folder, SizeFormatter.Format(e.Size), e.Modified is { } m ? m.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "", where, hit));
                count++;
                if (count % 20 == 0) _status.Text = $"Nájdených: {count}";
            }
            _status.Text = $"Hotovo. Nájdených: {count}";
        }
        catch (OperationCanceledException) { _status.Text = $"Zastavené. Nájdených: {count}"; }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Search");
            _status.Text = "Chyba: " + ex.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _go.Content = "Hľadať";
        }
    }
}
