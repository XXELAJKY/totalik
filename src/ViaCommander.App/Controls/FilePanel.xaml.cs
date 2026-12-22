using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ViaCommander.App.Dialogs;
using ViaCommander.App.Services;
using ViaCommander.Core.Config;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Vfs;

namespace ViaCommander.App.Controls;

public sealed class PanelTab
{
    public string Path { get; set; } = "";
    public string SortColumn { get; set; } = "name";
    public bool SortAscending { get; set; } = true;
    public string Header => FilePanel.TabTitle(Path);
}

public partial class FilePanel : UserControl
{
    private readonly ObservableCollection<PanelTab> _tabs = new();
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _quickTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _navCts;
    private List<EntryVm> _entries = new();
    private string _quick = "";
    private bool _switchingTab;
    private bool _isActive;
    private string _sortColumn = "name";
    private bool _sortAscending = true;

    public FilePanel()
    {
        InitializeComponent();
        TabStrip.ItemsSource = _tabs;
        _watchTimer.Tick += async (_, _) => { _watchTimer.Stop(); await RefreshAsync(); };
        _quickTimer.Tick += (_, _) => CloseQuickSearch();
        BuildDriveBar();
        SetActive(false);
    }

    public event Action<FilePanel>? Activated;
    public event Action? OpenConnectionsRequested;
    public event Action? MarksChanged;

    public string CurrentPath { get; private set; } = "";
    public IReadOnlyList<EntryVm> Entries => _entries;
    public EntryVm? CurrentItem => List.SelectedItem as EntryVm;
    public bool IsActive => _isActive;

    // ---------- Stav a záložky ----------

    public PanelState GetState()
    {
        SaveCurrentTab();
        return new PanelState
        {
            ActiveTab = Math.Max(0, TabStrip.SelectedIndex),
            Tabs = _tabs.Select(t => new TabState { Path = t.Path, SortColumn = t.SortColumn, SortAscending = t.SortAscending }).ToList()
        };
    }

    public async Task LoadStateAsync(PanelState state, string fallbackPath)
    {
        _switchingTab = true;
        _tabs.Clear();
        foreach (var t in state.Tabs.Where(t => !string.IsNullOrWhiteSpace(t.Path)).Take(12))
            _tabs.Add(new PanelTab { Path = t.Path, SortColumn = t.SortColumn, SortAscending = t.SortAscending });
        if (_tabs.Count == 0) _tabs.Add(new PanelTab { Path = fallbackPath });
        var idx = Math.Clamp(state.ActiveTab, 0, _tabs.Count - 1);
        TabStrip.SelectedIndex = idx;
        _switchingTab = false;
        UpdateTabVisibility();
        await ActivateTabAsync(_tabs[idx], fallbackPath);
    }

    private void SaveCurrentTab()
    {
        if (TabStrip.SelectedItem is PanelTab t)
        {
            if (!string.IsNullOrEmpty(CurrentPath)) t.Path = CurrentPath;
            t.SortColumn = _sortColumn;
            t.SortAscending = _sortAscending;
        }
    }

    private async Task ActivateTabAsync(PanelTab tab, string? fallback = null)
    {
        _sortColumn = tab.SortColumn;
        _sortAscending = tab.SortAscending;
        var ok = await NavigateAsync(tab.Path, null, quiet: fallback is not null);
        if (!ok && fallback is not null && !string.Equals(fallback, tab.Path, StringComparison.OrdinalIgnoreCase))
            await NavigateAsync(fallback);
    }

    private void UpdateTabVisibility() => TabStrip.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

    public async Task NewTabAsync()
    {
        SaveCurrentTab();
        var tab = new PanelTab { Path = CurrentPath, SortColumn = _sortColumn, SortAscending = _sortAscending };
        _switchingTab = true;
        _tabs.Add(tab);
        TabStrip.SelectedItem = tab;
        _switchingTab = false;
        UpdateTabVisibility();
        FocusList();
        await Task.CompletedTask;
    }

    public async Task CloseTabAsync()
    {
        if (_tabs.Count <= 1) return;
        var i = TabStrip.SelectedIndex;
        _switchingTab = true;
        _tabs.RemoveAt(i);
        var next = _tabs[Math.Min(i, _tabs.Count - 1)];
        TabStrip.SelectedItem = next;
        _switchingTab = false;
        UpdateTabVisibility();
        await ActivateTabAsync(next);
        FocusList();
    }

    public async Task NextTabAsync(int delta)
    {
        if (_tabs.Count <= 1) return;
        SaveCurrentTab();
        var i = (TabStrip.SelectedIndex + delta + _tabs.Count) % _tabs.Count;
        _switchingTab = true;
        TabStrip.SelectedIndex = i;
        _switchingTab = false;
        await ActivateTabAsync(_tabs[i]);
        FocusList();
    }

    private async void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switchingTab || TabStrip.SelectedItem is not PanelTab tab) return;
        if (e.RemovedItems.Count > 0 && e.RemovedItems[0] is PanelTab old)
        {
            old.Path = string.IsNullOrEmpty(CurrentPath) ? old.Path : CurrentPath;
            old.SortColumn = _sortColumn;
            old.SortAscending = _sortAscending;
        }
        await ActivateTabAsync(tab);
        FocusList();
    }

    private async void TabStrip_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        Activated?.Invoke(this);
        if (e.ChangedButton == MouseButton.Middle && e.OriginalSource is DependencyObject d)
        {
            var item = ItemsControl.ContainerFromElement(TabStrip, d) as ListBoxItem;
            if (item?.DataContext is PanelTab tab && _tabs.Count > 1)
            {
                e.Handled = true;
                if (TabStrip.SelectedItem != tab) TabStrip.SelectedItem = tab;
                await CloseTabAsync();
            }
        }
    }

    public static string TabTitle(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        try
        {
            if (VfsPath.IsRemote(path) && RemoteLocation.TryParse(path, out var loc) && loc is not null)
            {
                var last = loc.Path.TrimEnd('/');
                var name = last.Length > 0 ? last[(last.LastIndexOf('/') + 1)..] : "";
                return name.Length > 0 ? $"{loc.Host}: {name}" : loc.Host;
            }
            if (VfsPath.IsArchivePath(path))
            {
                var (arc, inner) = VfsPath.SplitArchive(path);
                var n = inner.TrimEnd('/');
                return System.IO.Path.GetFileName(arc) + (n.Length > 0 ? n : "");
            }
            var trimmed = path.TrimEnd('\\', '/');
            if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed;
            var f = System.IO.Path.GetFileName(trimmed);
            return f.Length > 0 ? f : path;
        }
        catch { return path; }
    }

    // ---------- Disky ----------

    private readonly List<(Button Button, string Root)> _driveButtons = new();

    private void BuildDriveBar()
    {
        DriveBar.Children.Clear();
        _driveButtons.Clear();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                var root = d.Name;
                var letter = root.TrimEnd('\\', '/', ':').ToUpperInvariant();
                var label = letter.Length == 0 ? "/" : letter + ":";
                var b = new Button { Content = label, Style = (Style)FindResource("DriveButton"), ToolTip = root };
                b.Click += async (_, _) => { Activated?.Invoke(this); await NavigateAsync(root); FocusList(); };
                DriveBar.Children.Add(b);
                _driveButtons.Add((b, root));
            }
        }
        catch { /* nedostupné jednotky nesmú zhodiť okno */ }
    }

    private void NetButton_Click(object sender, RoutedEventArgs e)
    {
        Activated?.Invoke(this);
        OpenConnectionsRequested?.Invoke();
    }

    private void UpdateDriveHighlight()
    {
        var remote = VfsPath.IsRemote(CurrentPath);
        NetButton.Tag = remote ? "active" : null;
        string? root = null;
        if (!remote)
        {
            var local = VfsPath.IsArchivePath(CurrentPath) ? VfsPath.SplitArchive(CurrentPath).Archive : CurrentPath;
            try { root = System.IO.Path.GetPathRoot(local); } catch { }
        }
        foreach (var (b, r) in _driveButtons)
            b.Tag = root is not null && string.Equals(r, root, StringComparison.OrdinalIgnoreCase) ? "active" : null;
    }

    private void List_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // stĺpec „Názov“ vyplní zvyšok šírky
        var others = ((GridView)List.View).Columns.Where(col => !ReferenceEquals(col, NameColumn)).Sum(col => col.ActualWidth);
        var w = List.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - 14;
        if (w > 120) NameColumn.Width = w;
    }

    // ---------- Aktivita ----------

    public void SetActive(bool active)
    {
        _isActive = active;
        List.Tag = active ? "active" : "inactive";
        PathBorder.SetResourceReference(Border.BackgroundProperty, active ? "PathActiveBg" : "PathInactiveBg");
        var fg = active ? "PathActiveFg" : "PathInactiveFg";
        PathBox.SetResourceReference(ForegroundProperty, fg);
        FreeText.SetResourceReference(TextBlock.ForegroundProperty, fg);
    }

    public void FocusList()
    {
        if (List.SelectedItem is not null)
        {
            List.UpdateLayout();
            if (List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) is ListViewItem item) { item.Focus(); return; }
        }
        List.Focus();
    }

    private void List_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Activated?.Invoke(this);
    private void PathBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Activated?.Invoke(this);
        // pri úprave motív textového poľa kreslí vlastné pozadie (svetlé/tmavé), preto text v téme okna, nie biely z modrého pruhu
        PathBox.SetResourceReference(ForegroundProperty, "TextFg");
        PathBox.SelectAll();
    }

    private void PathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => SetActive(_isActive);
    private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => Activated?.Invoke(this);

    // ---------- Navigácia ----------

    private static string NormalizeTyped(string text)
    {
        var p = text.Trim().Trim('"');
        if (p.Length == 2 && p[1] == ':' && char.IsLetter(p[0])) return p + "\\";
        return Environment.ExpandEnvironmentVariables(p);
    }

    /// <summary>Vráti true, ak sa priečinok podarilo načítať.</summary>
    public async Task<bool> NavigateAsync(string path, string? focusName = null, bool quiet = false)
    {
        path = NormalizeTyped(path);
        if (path.Length == 0) return false;

        _navCts?.Cancel();
        var cts = _navCts = new CancellationTokenSource();
        var vfs = Svc.Current.Vfs;
        IReadOnlyList<VfsEntry> list;
        try
        {
            StatusText.Text = "Načítavam…";
            Mouse.OverrideCursor = VfsPath.IsRemote(path) ? Cursors.AppStarting : null;
            list = await vfs.ListAsync(path, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (cts == _navCts) UpdateStatus();
            return false;
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Navigate " + path);
            UpdateStatus();
            if (!quiet) Dlg.Info(Window.GetWindow(this), "Nedá sa otvoriť", $"{path}\n\n{ex.Message}", true);
            return false;
        }
        finally { Mouse.OverrideCursor = null; }

        if (cts != _navCts) return false;

        var marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase))
            foreach (var m in _entries.Where(x => x.Marked)) marked.Add(m.Entry.Name);

        var showHidden = Svc.Current.Settings.ShowHidden;
        var vms = list.Where(e => showHidden || !e.Attributes.Contains('h')).Select(e => new EntryVm(e)).ToList();
        foreach (var vm in vms) if (marked.Contains(vm.Entry.Name)) vm.Marked = true;
        SortList(vms);

        var parent = vfs.GetParent(path);
        if (parent is not null)
            vms.Insert(0, new EntryVm(new VfsEntry { Name = "..", FullPath = parent, IsDirectory = true, IsParentLink = true }));

        var oldCursorName = CurrentItem?.Entry.Name;
        var keepName = focusName ?? (string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase) ? oldCursorName : null);

        CurrentPath = path;
        _entries = vms;
        List.ItemsSource = vms;
        PathBox.Text = path;
        UpdateFreeSpace();
        UpdateDriveHighlight();
        SetupWatcher(path);
        if (TabStrip.SelectedItem is PanelTab tab) { tab.Path = path; TabStrip.Items.Refresh(); }

        var target = keepName is null ? null : vms.FirstOrDefault(v => string.Equals(v.Entry.Name, keepName, StringComparison.OrdinalIgnoreCase));
        target ??= vms.FirstOrDefault();
        if (target is not null)
        {
            List.SelectedItem = target;
            List.ScrollIntoView(target);
        }
        UpdateStatus();
        return true;
    }

    public Task RefreshAsync() => string.IsNullOrEmpty(CurrentPath) ? Task.CompletedTask : NavigateAsync(CurrentPath, null, quiet: true);

    public async Task GoUpAsync()
    {
        if (string.IsNullOrEmpty(CurrentPath)) return;
        var vfs = Svc.Current.Vfs;
        var parent = vfs.GetParent(CurrentPath);
        if (parent is null) return;
        var name = vfs.GetName(CurrentPath);
        await NavigateAsync(parent, name);
    }

    public async Task GoRootAsync()
    {
        if (string.IsNullOrEmpty(CurrentPath)) return;
        if (VfsPath.IsRemote(CurrentPath) && RemoteLocation.TryParse(CurrentPath, out var loc) && loc is not null)
            await NavigateAsync(loc.WithPath("/").ToString());
        else if (VfsPath.IsArchivePath(CurrentPath))
            await NavigateAsync(VfsPath.MakeArchivePath(VfsPath.SplitArchive(CurrentPath).Archive, "/"));
        else
        {
            var root = System.IO.Path.GetPathRoot(CurrentPath);
            if (!string.IsNullOrEmpty(root)) await NavigateAsync(root);
        }
    }

    public async Task EnterCursorAsync()
    {
        var c = CurrentItem;
        if (c is null) return;
        if (c.IsParent) { await GoUpAsync(); return; }
        if (c.Entry.IsDirectory) { await NavigateAsync(c.FullPath); return; }
        if (c.Entry.IsArchive)
        {
            await NavigateAsync(VfsPath.MakeArchivePath(c.FullPath, "/"));
            return;
        }
        ExecuteFile(c);
    }

    private void ExecuteFile(EntryVm c)
    {
        var p = c.FullPath;
        if (VfsPath.IsRemote(p) || VfsPath.IsArchivePath(p))
        {
            Dlg.Info(Window.GetWindow(this), "Otvorenie súboru", "Súbor je v archíve alebo na serveri. Skopírujte ho najprv na disk (F5), alebo ho zobrazte cez F3.");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(p) { UseShellExecute = true, WorkingDirectory = CurrentPath });
        }
        catch (Exception ex)
        {
            Dlg.Info(Window.GetWindow(this), "Nedá sa spustiť", ex.Message, true);
        }
    }

    // ---------- Sledovanie zmien na disku ----------

    private void SetupWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (VfsPath.IsRemote(path) || VfsPath.IsArchivePath(path)) return;
        try
        {
            if (!Directory.Exists(path)) return;
            var w = new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes };
            FileSystemEventHandler h = (_, _) => Dispatcher.BeginInvoke(() => { _watchTimer.Stop(); _watchTimer.Start(); });
            w.Changed += h; w.Created += h; w.Deleted += h;
            w.Renamed += (_, _) => Dispatcher.BeginInvoke(() => { _watchTimer.Stop(); _watchTimer.Start(); });
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch { /* sieťové zdieľania niekedy sledovanie nepodporujú, vtedy stačí F2/Ctrl+R */ }
    }

    private void UpdateFreeSpace()
    {
        FreeText.Text = "";
        try
        {
            if (VfsPath.IsRemote(CurrentPath) || VfsPath.IsArchivePath(CurrentPath)) return;
            var root = System.IO.Path.GetPathRoot(CurrentPath);
            if (string.IsNullOrEmpty(root)) return;
            var d = new DriveInfo(root);
            if (d.IsReady) FreeText.Text = $"{SizeFormatter.Format(d.AvailableFreeSpace)} voľných z {SizeFormatter.Format(d.TotalSize)}";
        }
        catch { }
    }

    // ---------- Zoradenie ----------

    private static readonly string[] ColumnKeys = { "name", "ext", "size", "date", "attr" };

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader h || h.Column is null) return;
        var idx = ((GridView)List.View).Columns.IndexOf(h.Column);
        if (idx >= 0 && idx < ColumnKeys.Length) SortBy(ColumnKeys[idx]);
    }

    public void SortBy(string column)
    {
        if (_sortColumn == column) _sortAscending = !_sortAscending;
        else { _sortColumn = column; _sortAscending = true; }
        var cursorName = CurrentItem?.Entry.Name;
        var parent = _entries.FirstOrDefault(x => x.IsParent);
        var rest = _entries.Where(x => !x.IsParent).ToList();
        SortList(rest);
        if (parent is not null) rest.Insert(0, parent);
        _entries = rest;
        List.ItemsSource = rest;
        var t = rest.FirstOrDefault(x => x.Entry.Name == cursorName) ?? rest.FirstOrDefault();
        if (t is not null) { List.SelectedItem = t; List.ScrollIntoView(t); }
        SaveCurrentTab();
    }

    private void SortList(List<EntryVm> items)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        int Compare(EntryVm a, EntryVm b)
        {
            if (a.Entry.IsDirectory != b.Entry.IsDirectory) return a.Entry.IsDirectory ? -1 : 1;
            int r = _sortColumn switch
            {
                "ext" => cmp.Compare(a.Ext, b.Ext),
                "size" => a.Entry.IsDirectory ? 0 : a.Entry.Size.CompareTo(b.Entry.Size),
                "date" => Nullable.Compare(a.Entry.Modified, b.Entry.Modified),
                "attr" => cmp.Compare(a.Attr, b.Attr),
                _ => 0
            };
            if (a.Entry.IsDirectory && _sortColumn is "ext" or "size") r = 0;
            if (r == 0) r = cmp.Compare(a.DisplayName, b.DisplayName);
            if (r == 0) r = cmp.Compare(a.Ext, b.Ext);
            return _sortAscending ? r : -r;
        }
        // stabilné zoradenie (OrderBy s vlastným porovnávačom by bolo pomalšie na veľkých priečinkoch)
        items.Sort(Compare);
    }

    // ---------- Označovanie ----------

    public IReadOnlyList<EntryVm> GetOperationTargets()
    {
        var marked = _entries.Where(x => x.Marked && !x.IsParent).ToList();
        if (marked.Count > 0) return marked;
        return CurrentItem is { IsParent: false } c ? new[] { c } : Array.Empty<EntryVm>();
    }

    public void ToggleMarkAndMove(bool moveDown = true, bool moveUp = false)
    {
        if (CurrentItem is { IsParent: false } c) { c.Marked = !c.Marked; UpdateStatus(); }
        if (moveDown) MoveCursor(1);
        else if (moveUp) MoveCursor(-1);
    }

    public void MoveCursor(int delta)
    {
        var i = List.SelectedIndex + delta;
        if (i < 0 || i >= _entries.Count) return;
        List.SelectedIndex = i;
        List.ScrollIntoView(_entries[i]);
        FocusList();
    }

    public void MarkAll(bool files, bool value)
    {
        foreach (var e in _entries.Where(x => !x.IsParent && (!files || !x.Entry.IsDirectory))) e.Marked = value;
        UpdateStatus();
    }

    public void InvertMarks()
    {
        foreach (var e in _entries.Where(x => !x.IsParent && !x.Entry.IsDirectory)) e.Marked = !e.Marked;
        UpdateStatus();
    }

    public void MarkByMask(string maskText, bool value)
    {
        var mask = WildcardMask.Parse(maskText);
        foreach (var e in _entries.Where(x => !x.IsParent && !x.Entry.IsDirectory && mask.IsMatch(x.Entry.Name))) e.Marked = value;
        UpdateStatus();
    }

    public void MarkNames(HashSet<string> names)
    {
        foreach (var e in _entries.Where(x => !x.IsParent)) e.Marked = names.Contains(e.Entry.Name);
        UpdateStatus();
    }

    public void MarkSameExtension(bool value)
    {
        if (CurrentItem is not { IsParent: false } c || c.Entry.IsDirectory) return;
        foreach (var e in _entries.Where(x => !x.IsParent && !x.Entry.IsDirectory && string.Equals(x.Ext, c.Ext, StringComparison.OrdinalIgnoreCase))) e.Marked = value;
        UpdateStatus();
    }

    public async Task ComputeSizesAsync()
    {
        var dirs = _entries.Where(x => !x.IsParent && x.Entry.IsDirectory && (x.Marked || x == CurrentItem)).ToList();
        if (dirs.Count == 0) return;
        foreach (var d in dirs)
        {
            try
            {
                var size = await DirectorySizeCalculator.ComputeAsync(Svc.Current.Vfs, d.FullPath, null, CancellationToken.None);
                d.SetComputedSize(size);
            }
            catch (Exception ex) { ErrorLog.Write(ex, "Veľkosť " + d.FullPath); }
        }
        UpdateStatus();
    }

    public void SelectByName(string name)
    {
        var t = _entries.FirstOrDefault(x => string.Equals(x.Entry.Name, name, StringComparison.OrdinalIgnoreCase));
        if (t is null) return;
        List.SelectedItem = t;
        List.ScrollIntoView(t);
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateStatus();

    public void UpdateStatus()
    {
        var files = _entries.Count(x => !x.IsParent && !x.Entry.IsDirectory);
        var dirs = _entries.Count(x => !x.IsParent && x.Entry.IsDirectory);
        var marked = _entries.Where(x => x.Marked).ToList();
        if (marked.Count > 0)
        {
            var mf = marked.Count(x => !x.Entry.IsDirectory);
            var md = marked.Count(x => x.Entry.IsDirectory);
            var total = marked.Sum(x => x.KnownSize);
            var allFilesSize = _entries.Where(x => !x.IsParent && !x.Entry.IsDirectory).Sum(x => Math.Max(0, x.Entry.Size));
            StatusText.Text = $"Označené: {SizeFormatter.Format(total)} z {SizeFormatter.Format(allFilesSize)}, súborov {mf} z {files}" + (dirs > 0 ? $", priečinkov {md} z {dirs}" : "");
        }
        else
        {
            var c = CurrentItem;
            var info = c is { IsParent: false } ? $"{c.Entry.Name}   {(c.Entry.IsDirectory ? "" : SizeFormatter.Format(c.Entry.Size))}   {c.DateText}   {c.Attr}" : "";
            StatusText.Text = $"{files} súborov, {dirs} priečinkov   {info}";
        }
        MarksChanged?.Invoke();
    }

    // ---------- Myš, klávesy, rýchle hľadanie ----------

    private async void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListViewItem)
            await EnterCursorAsync();
    }

    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activated?.Invoke(this);
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListViewItem { DataContext: EntryVm vm })
        {
            // ako v Total Commanderi: pravé tlačidlo označí/odznačí položku
            List.SelectedItem = vm;
            if (!vm.IsParent) vm.Marked = !vm.Marked;
            UpdateStatus();
            e.Handled = true;
        }
    }

    private async void PathBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var text = PathBox.Text;
            if (await NavigateAsync(text)) FocusList();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PathBox.Text = CurrentPath;
            FocusList();
        }
    }

    public void FocusPathBox() { PathBox.Focus(); PathBox.SelectAll(); }

    private void List_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        if (_quick.Length == 0 && e.Text == " ") return;   // medzera je označovanie
        _quick += e.Text;
        e.Handled = true;
        var hit = _entries.FirstOrDefault(x => !x.IsParent && x.Entry.Name.StartsWith(_quick, StringComparison.CurrentCultureIgnoreCase));
        if (hit is not null) { List.SelectedItem = hit; List.ScrollIntoView(hit); }
        QuickText.Text = _quick;
        QuickBorder.Visibility = Visibility.Visible;
        _quickTimer.Stop(); _quickTimer.Start();
        FocusList();
    }

    private void CloseQuickSearch()
    {
        _quick = "";
        _quickTimer.Stop();
        QuickBorder.Visibility = Visibility.Collapsed;
    }

    /// <summary>Klávesy, ktoré patria iba zoznamu. Vráti true, ak ich spracoval.</summary>
    public bool HandleListKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (_quick.Length > 0)
        {
            if (key == Key.Escape) { CloseQuickSearch(); return true; }
            if (key == Key.Back)
            {
                _quick = _quick[..^1];
                if (_quick.Length == 0) CloseQuickSearch();
                else { QuickText.Text = _quick; _quickTimer.Stop(); _quickTimer.Start(); }
                return true;
            }
            if (key == Key.Enter) { CloseQuickSearch(); _ = EnterCursorAsync(); return true; }
        }
        switch (key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                _ = EnterCursorAsync(); return true;
            case Key.Back when mods == ModifierKeys.None:
                _ = GoUpAsync(); return true;
            case Key.Insert when mods == ModifierKeys.None:
                ToggleMarkAndMove(); return true;
            case Key.Space when mods == ModifierKeys.None:
                if (CurrentItem is { IsParent: false, Entry.IsDirectory: true }) _ = ComputeSizesAsync();
                ToggleMarkAndMove(); return true;
            case Key.Down when mods == ModifierKeys.Shift:
                ToggleMarkAndMove(true); return true;
            case Key.Up when mods == ModifierKeys.Shift:
                ToggleMarkAndMove(false, true); return true;
            case Key.Add when mods == ModifierKeys.None:
                RequestMask?.Invoke(true); return true;
            case Key.Subtract when mods == ModifierKeys.None:
                RequestMask?.Invoke(false); return true;
            case Key.Multiply when mods == ModifierKeys.None:
                InvertMarks(); return true;
            case Key.A when mods == ModifierKeys.Control:
                MarkAll(false, true); return true;
            case Key.Add when mods == ModifierKeys.Control:
                MarkAll(false, true); return true;
            case Key.Subtract when mods == ModifierKeys.Control:
                MarkAll(false, false); return true;
            case Key.Oem5 when mods == ModifierKeys.Control:    // Ctrl+\
                _ = GoRootAsync(); return true;
            case Key.PageUp when mods == ModifierKeys.Control:
                _ = GoUpAsync(); return true;
            case Key.PageDown when mods == ModifierKeys.Control:
                _ = EnterCursorAsync(); return true;
            case Key.Left when mods == ModifierKeys.Control:
                return false;
        }
        return false;
    }

    public event Action<bool>? RequestMask;

    public void Shutdown()
    {
        _watcher?.Dispose();
        _watchTimer.Stop();
        _quickTimer.Stop();
    }
}
