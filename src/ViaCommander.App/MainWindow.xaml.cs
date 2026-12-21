using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using ViaCommander.App.Controls;
using ViaCommander.App.Dialogs;
using ViaCommander.App.Services;
using ViaCommander.Core.Config;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Tools;
using ViaCommander.Core.Vfs;

namespace ViaCommander.App;

public partial class MainWindow : Window
{
    private FilePanel _active;
    private readonly DispatcherTimer _queueTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly HashSet<int> _reportedJobs = new();
    private bool _stateLoaded;
    private bool _closingConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        _active = LeftPanel;
        BuildFKeys();

        foreach (var p in new[] { LeftPanel, RightPanel })
        {
            p.Activated += OnPanelActivated;
            p.OpenConnectionsRequested += () => _ = Safe(ConnectionsAsync);
            p.RequestMask += select => _ = Safe(() => MaskAsync(select));
        }

        Svc.Current.Queue.JobChanged += (_, job) => Dispatcher.BeginInvoke(() => OnJobChanged(job));
        _queueTimer.Tick += (_, _) => UpdateQueueStrip();
        _queueTimer.Start();

        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Loaded += async (_, _) => await Safe(LoadStateAsync);
        Closing += MainWindow_Closing;
        AppUpdater.Changed += () => Dispatcher.BeginInvoke(RefreshUpdateBar);
    }

    private FilePanel Other => ReferenceEquals(_active, LeftPanel) ? RightPanel : LeftPanel;

    // ---------- Štart a koniec ----------

    private async Task LoadStateAsync()
    {
        var s = Svc.Current.Settings;
        if (s.WindowWidth is > 300 && s.WindowHeight is > 200)
        {
            Width = s.WindowWidth.Value; Height = s.WindowHeight.Value;
            if (s.WindowLeft is { } l && s.WindowTop is { } t
                && l > SystemParameters.VirtualScreenLeft - 50 && t > SystemParameters.VirtualScreenTop - 10
                && l < SystemParameters.VirtualScreenWidth - 100 && t < SystemParameters.VirtualScreenHeight - 100)
            { Left = l; Top = t; WindowStartupLocation = WindowStartupLocation.Manual; }
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? home;
        await LeftPanel.LoadStateAsync(s.Left, string.IsNullOrEmpty(home) ? sysRoot : home);
        await RightPanel.LoadStateAsync(s.Right, sysRoot);
        _stateLoaded = true;
        SetActive(s.ActivePanel == 1 ? RightPanel : LeftPanel);
        _active.FocusList();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingConfirmed && Svc.Current.Queue.Jobs.Any(j => !j.IsFinished))
        {
            if (!Dlg.Confirm(this, "Prebieha operácia", "Kopírovanie alebo iná operácia ešte beží. Ukončením sa preruší. Naozaj ukončiť?", "Ukončiť", "Zostať", true))
            {
                e.Cancel = true;
                return;
            }
        }
        _closingConfirmed = true;
        try
        {
            if (_stateLoaded)
            {
                var s = Svc.Current.Settings;
                s.Left = LeftPanel.GetState();
                s.Right = RightPanel.GetState();
                s.ActivePanel = ReferenceEquals(_active, RightPanel) ? 1 : 0;
                s.WindowMaximized = WindowState == WindowState.Maximized;
                var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                s.WindowLeft = b.Left; s.WindowTop = b.Top; s.WindowWidth = b.Width; s.WindowHeight = b.Height;
                Svc.Current.SaveSettings();
            }
        }
        catch (Exception ex) { ErrorLog.Write(ex, "Ukladanie stavu"); }
        foreach (var j in Svc.Current.Queue.Jobs.Where(j => !j.IsFinished)) j.Cancel();
        LeftPanel.Shutdown();
        RightPanel.Shutdown();
    }

    // ---------- Panely ----------

    private void OnPanelActivated(FilePanel p) => SetActive(p);

    private void SetActive(FilePanel p)
    {
        _active = p;
        LeftPanel.SetActive(ReferenceEquals(p, LeftPanel));
        RightPanel.SetActive(ReferenceEquals(p, RightPanel));
        UpdatePrompt();
    }

    private void UpdatePrompt() => PromptText.Text = _active.CurrentPath + ">";

    private async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "Príkaz");
            Dlg.Info(this, "Chyba", ex.Message, true);
        }
        UpdatePrompt();
    }

    private async Task RefreshBothAsync()
    {
        await LeftPanel.RefreshAsync();
        await RightPanel.RefreshAsync();
        UpdatePrompt();
    }

    // ---------- Klávesy ----------

    private void BuildFKeys()
    {
        void Add(string key, string label, Func<Task> run)
        {
            var tb = new TextBlock { TextAlignment = TextAlignment.Center };
            tb.Inlines.Add(new Run(key + " ") { Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"), FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new Run(label));
            var b = new Button { Content = tb, Style = (Style)FindResource("FKeyButton") };
            b.Click += async (_, _) => { await Safe(run); _active.FocusList(); };
            FKeys.Children.Add(b);
        }
        Add("F2", "Obnoviť", RefreshBothAsync);
        Add("F3", "Zobraziť", ViewAsync);
        Add("F4", "Upraviť", EditAsync);
        Add("F5", "Kopírovať", () => CopyMoveAsync(OperationKind.Copy));
        Add("F6", "Presunúť", () => CopyMoveAsync(OperationKind.Move));
        Add("F7", "Priečinok", NewFolderAsync);
        Add("F8", "Zmazať", () => DeleteAsync(false));
        Add("Alt+F4", "Koniec", () => { Close(); return Task.CompletedTask; });
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (OwnedWindowActive()) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var inText = Keyboard.FocusedElement is TextBox;

        Func<Task>? cmd = null;
        switch (key)
        {
            case Key.F1 when mods == ModifierKeys.None: HelpManual.Open(this); e.Handled = true; return;
            case Key.OemPlus or Key.Add when mods == ModifierKeys.Control && !inText: ChangeFont(1); e.Handled = true; return;
            case Key.OemMinus or Key.Subtract when mods == ModifierKeys.Control && !inText: ChangeFont(-1); e.Handled = true; return;
            case Key.F2 when mods == ModifierKeys.None: cmd = RefreshBothAsync; break;
            case Key.F3 when mods == ModifierKeys.None: cmd = ViewAsync; break;
            case Key.F3 when mods == ModifierKeys.Control: _active.SortBy("name"); e.Handled = true; return;
            case Key.F4 when mods == ModifierKeys.None: cmd = EditAsync; break;
            case Key.F4 when mods == ModifierKeys.Shift: cmd = NewFileAsync; break;
            case Key.F4 when mods == ModifierKeys.Control: _active.SortBy("ext"); e.Handled = true; return;
            case Key.F5 when mods == ModifierKeys.None: cmd = () => CopyMoveAsync(OperationKind.Copy); break;
            case Key.F5 when mods == ModifierKeys.Alt: cmd = PackAsync; break;
            case Key.F5 when mods == ModifierKeys.Control: _active.SortBy("date"); e.Handled = true; return;
            case Key.F6 when mods == ModifierKeys.None: cmd = () => CopyMoveAsync(OperationKind.Move); break;
            case Key.F6 when mods == ModifierKeys.Shift: cmd = RenameAsync; break;
            case Key.F6 when mods == ModifierKeys.Control: _active.SortBy("size"); e.Handled = true; return;
            case Key.F7 when mods == ModifierKeys.None: cmd = NewFolderAsync; break;
            case Key.F7 when mods == ModifierKeys.Alt: cmd = SearchAsync; break;
            case Key.F8 when mods == ModifierKeys.None: cmd = () => DeleteAsync(false); break;
            case Key.F8 when mods == ModifierKeys.Shift: cmd = () => DeleteAsync(true); break;
            case Key.F9 when mods == ModifierKeys.Alt: cmd = UnpackAsync; break;
            case Key.Delete when !inText && mods == ModifierKeys.None: cmd = () => DeleteAsync(false); break;
            case Key.Delete when !inText && mods == ModifierKeys.Shift: cmd = () => DeleteAsync(true); break;
            case Key.F when mods == ModifierKeys.Control: cmd = ConnectionsAsync; break;
            case Key.R when mods == ModifierKeys.Control: cmd = RefreshBothAsync; break;
            case Key.U when mods == ModifierKeys.Control: cmd = SwapPanelsAsync; break;
            case Key.L when mods == ModifierKeys.Control: _active.FocusPathBox(); e.Handled = true; return;
            case Key.T when mods == ModifierKeys.Control: cmd = _active.NewTabAsync; break;
            case Key.W when mods == ModifierKeys.Control: cmd = _active.CloseTabAsync; break;
            case Key.Tab when mods == ModifierKeys.Control: cmd = () => _active.NextTabAsync(1); break;
            case Key.Tab when mods == (ModifierKeys.Control | ModifierKeys.Shift): cmd = () => _active.NextTabAsync(-1); break;
            case Key.Enter when mods == (ModifierKeys.Alt | ModifierKeys.Shift): cmd = _active.ComputeSizesAsync; break;
            case Key.Tab when mods == ModifierKeys.None:
                SetActive(Other);
                Other.FocusList();
                e.Handled = true;
                return;
        }
        if (cmd is not null)
        {
            e.Handled = true;
            await Safe(cmd);
            return;
        }
        if (!inText && _active.HandleListKey(e)) e.Handled = true;
    }

    private bool OwnedWindowActive() => OwnedWindows.Cast<Window>().Any(w => w.IsActive);

    // ---------- Pomocníci ----------

    private static string Describe(IReadOnlyList<EntryVm> items) =>
        items.Count == 1 ? $"„{items[0].Entry.Name}“" : $"{items.Count} položiek";

    private static bool IsLocal(string p) => !VfsPath.IsRemote(p) && !VfsPath.IsArchivePath(p);

    private async Task EnsureDirectoryAsync(string dir)
    {
        var vfs = Svc.Current.Vfs;
        if (await vfs.StatAsync(dir) is not null) return;
        // vytvorí aj chýbajúce nadradené priečinky
        var stack = new Stack<string>();
        var cur = dir;
        while (cur is not null && await vfs.StatAsync(cur) is null)
        {
            stack.Push(cur);
            cur = vfs.GetParent(cur);
        }
        while (stack.Count > 0) await vfs.For(dir).CreateDirectoryAsync(stack.Pop());
    }

    private async Task<(string Dir, string? Name)> ResolveTargetAsync(string text, int sourceCount)
    {
        var vfs = Svc.Current.Vfs;
        text = text.Trim().Trim('"');
        if (text.EndsWith("*.*")) text = text[..^3];
        if (text.EndsWith('\\') || text.EndsWith('/') || sourceCount > 1)
            return (text.Length > 3 && (text.EndsWith('\\') || text.EndsWith('/')) ? text.TrimEnd('\\', '/') : text, null);
        var st = await vfs.StatAsync(text);
        if (st is { IsDirectory: true }) return (text, null);
        var parent = vfs.GetParent(text);
        if (parent is not null && await vfs.StatAsync(parent) is not null) return (parent, vfs.GetName(text));
        return (text, null);
    }

    // ---------- Príkazy ----------

    private async Task CopyMoveAsync(OperationKind kind)
    {
        var items = _active.GetOperationTargets();
        if (items.Count == 0) return;
        var verb = kind == OperationKind.Copy ? "Kopírovať" : "Presunúť / premenovať";
        var defaultTarget = Other.CurrentPath;
        if (items.Count == 1 && kind == OperationKind.Move && string.Equals(Other.CurrentPath, _active.CurrentPath, StringComparison.OrdinalIgnoreCase))
            defaultTarget = items[0].Entry.Name;
        var r = CopyMoveDialog.Show(this, kind == OperationKind.Copy ? "Kopírovať" : "Presunúť", $"{verb} {Describe(items)} do:", defaultTarget);
        if (r is null) return;

        var vfs = Svc.Current.Vfs;
        // samotný názov bez cesty = premenovanie v tom istom priečinku
        var typed = r.Value.Target;
        if (items.Count == 1 && kind == OperationKind.Move && !typed.Contains('\\') && !typed.Contains('/') && !typed.Contains(':'))
        {
            await RenameCoreAsync(items[0], typed);
            return;
        }

        var (dir, name) = await ResolveTargetAsync(typed, items.Count);
        if (string.Equals(dir, _active.CurrentPath, StringComparison.OrdinalIgnoreCase) && name is null)
        {
            Dlg.Info(this, "Rovnaký priečinok", "Zdroj a cieľ sú rovnaké. Zadajte iný priečinok alebo nový názov súboru.");
            return;
        }
        if (kind == OperationKind.Move && name is not null && string.Equals(dir, _active.CurrentPath, StringComparison.OrdinalIgnoreCase) && items.Count == 1)
        {
            await RenameCoreAsync(items[0], name);
            return;
        }
        await EnsureDirectoryAsync(dir);
        var req = new OperationRequest(kind, items.Select(i => i.FullPath).ToList(), dir, name, false, r.Value.Verify);
        Svc.Current.Queue.Enqueue(req, $"{(kind == OperationKind.Copy ? "Kopírovanie" : "Presun")}: {Describe(items)} → {dir}");
    }

    private async Task RenameAsync()
    {
        if (_active.CurrentItem is not { IsParent: false } c) return;
        var n = Dlg.Input(this, "Premenovať", $"Nový názov pre „{c.Entry.Name}“:", c.Entry.Name, !c.Entry.IsDirectory);
        if (string.IsNullOrWhiteSpace(n) || n == c.Entry.Name) return;
        await RenameCoreAsync(c, n.Trim());
    }

    private async Task RenameCoreAsync(EntryVm item, string newName)
    {
        if (newName.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
        {
            Dlg.Info(this, "Neplatný názov", "Názov nesmie obsahovať znaky \\ / : * ? \" < > |", true);
            return;
        }
        var vfs = Svc.Current.Vfs;
        var parent = vfs.GetParent(item.FullPath) ?? _active.CurrentPath;
        var to = vfs.Combine(parent, newName);
        if (!string.Equals(to, item.FullPath, StringComparison.OrdinalIgnoreCase) && await vfs.StatAsync(to) is not null)
        {
            Dlg.Info(this, "Už existuje", $"„{newName}“ už v priečinku existuje.", true);
            return;
        }
        await vfs.For(item.FullPath).RenameAsync(item.FullPath, to);
        await _active.NavigateAsync(_active.CurrentPath, newName, quiet: true);
        await Other.RefreshAsync();
    }

    private async Task NewFolderAsync()
    {
        var n = Dlg.Input(this, "Nový priečinok", "Názov nového priečinka:", "");
        if (string.IsNullOrWhiteSpace(n)) return;
        n = n.Trim();
        var vfs = Svc.Current.Vfs;
        var path = vfs.Combine(_active.CurrentPath, n.Replace('\\', '/').Trim('/').Replace('/', Path.DirectorySeparatorChar));
        if (VfsPath.IsRemote(_active.CurrentPath) || VfsPath.IsArchivePath(_active.CurrentPath))
            path = vfs.Combine(_active.CurrentPath, n.Trim('/', '\\'));
        await EnsureDirectoryAsync(path);
        await _active.NavigateAsync(_active.CurrentPath, n.Split('\\', '/')[0], quiet: true);
        await Other.RefreshAsync();
    }

    private async Task NewFileAsync()
    {
        var n = Dlg.Input(this, "Nový textový súbor", "Názov súboru:", "novy.txt", true);
        if (string.IsNullOrWhiteSpace(n)) return;
        var vfs = Svc.Current.Vfs;
        var path = vfs.Combine(_active.CurrentPath, n.Trim());
        if (await vfs.StatAsync(path) is null)
        {
            await using var s = await vfs.For(path).OpenWriteAsync(path, 0, DateTime.UtcNow);
        }
        await _active.NavigateAsync(_active.CurrentPath, n.Trim(), quiet: true);
        await EditPathAsync(path, n.Trim());
    }

    private async Task DeleteAsync(bool permanent)
    {
        var items = _active.GetOperationTargets();
        if (items.Count == 0) return;
        var s = Svc.Current.Settings;
        var allLocal = items.All(i => IsLocal(i.FullPath));
        var recycle = s.UseRecycleBin && !permanent && allLocal;
        if (s.ConfirmDelete || permanent || !recycle)
        {
            var msg = recycle
                ? $"Presunúť {Describe(items)} do koša?"
                : $"Natrvalo zmazať {Describe(items)}?\n\nTúto akciu nie je možné vrátiť späť.";
            if (!Dlg.Confirm(this, "Zmazať", msg, recycle ? "Do koša" : "Zmazať natrvalo", "Zrušiť", !recycle)) return;
        }
        var req = new OperationRequest(OperationKind.Delete, items.Select(i => i.FullPath).ToList(), null, null, recycle, VerifyMode.None);
        Svc.Current.Queue.Enqueue(req, $"Mazanie: {Describe(items)}");
        await Task.CompletedTask;
    }

    private async Task ViewAsync()
    {
        var c = _active.CurrentItem;
        if (c is null || c.IsParent) return;
        if (c.Entry.IsDirectory) { await _active.ComputeSizesAsync(); return; }
        new ViewerWindow(this, c.FullPath, c.Entry.Name).Show();
    }

    private async Task EditAsync()
    {
        var c = _active.CurrentItem;
        if (c is null || c.IsParent || c.Entry.IsDirectory) return;
        await EditPathAsync(c.FullPath, c.Entry.Name);
    }

    private Task EditPathAsync(string path, string name)
    {
        var ext = Svc.Current.Settings.ExternalEditor;
        if (!string.IsNullOrWhiteSpace(ext) && IsLocal(path))
        {
            try { Process.Start(new ProcessStartInfo(ext, $"\"{path}\"") { UseShellExecute = true }); return Task.CompletedTask; }
            catch (Exception ex) { Dlg.Info(this, "Externý editor sa nespustil", ex.Message + "\nOtvorí sa vstavaný editor.", true); }
        }
        new EditorWindow(this, path, name).Show();
        return Task.CompletedTask;
    }

    private async Task SearchAsync()
    {
        var w = new SearchWindow(this, _active.CurrentPath, async path =>
        {
            var vfs = Svc.Current.Vfs;
            var parent = vfs.GetParent(path);
            if (parent is null) return;
            await _active.NavigateAsync(parent, vfs.GetName(path), quiet: true);
            _active.FocusList();
        }, (path, name) => new ViewerWindow(this, path, name).Show());
        w.Show();
        await Task.CompletedTask;
    }

    private async Task ConnectionsAsync()
    {
        var w = new ConnectionsWindow(this);
        if (w.ShowDialog() == true && w.ResultPath is { } p)
        {
            await _active.NavigateAsync(p);
            _active.FocusList();
        }
    }

    private async Task MaskAsync(bool select)
    {
        var m = Dlg.Input(this, select ? "Označiť skupinu" : "Odznačiť skupinu", "Maska (napr. *.txt;*.log):", "*.*");
        if (string.IsNullOrWhiteSpace(m)) return;
        _active.MarkByMask(m, select);
        await Task.CompletedTask;
    }

    private async Task SwapPanelsAsync()
    {
        var l = LeftPanel.CurrentPath; var r = RightPanel.CurrentPath;
        await LeftPanel.NavigateAsync(r, null, true);
        await RightPanel.NavigateAsync(l, null, true);
    }

    private async Task PackAsync()
    {
        var items = _active.GetOperationTargets();
        if (items.Count == 0) return;
        var targetDir = Other.CurrentPath;
        if (!IsLocal(targetDir)) targetDir = IsLocal(_active.CurrentPath) ? _active.CurrentPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var baseName = items.Count == 1 ? items[0].Entry.BaseName : (Path.GetFileName(_active.CurrentPath.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : "archiv");
        var r = CopyMoveDialog.Show(this, "Zbaliť do ZIP", $"Zbaliť {Describe(items)} do archívu ZIP:", Path.Combine(targetDir, baseName + ".zip"));
        if (r is null) return;
        var zip = r.Value.Target;
        if (!zip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zip += ".zip";
        if (!IsLocal(zip)) { Dlg.Info(this, "Zbaliť", "Archív ZIP sa dá vytvoriť iba na lokálnom disku.", true); return; }
        var dir = Path.GetDirectoryName(zip);
        if (!string.IsNullOrEmpty(dir)) await EnsureDirectoryAsync(dir);
        if (File.Exists(zip) && !Dlg.Confirm(this, "Archív existuje", $"„{Path.GetFileName(zip)}“ už existuje. Pridať do neho súbory?", "Pridať", "Zrušiť")) return;
        var req = new OperationRequest(OperationKind.Copy, items.Select(i => i.FullPath).ToList(), VfsPath.MakeArchivePath(zip, "/"), null, false, VerifyMode.None);
        Svc.Current.Queue.Enqueue(req, $"Zbalenie: {Describe(items)} → {Path.GetFileName(zip)}");
    }

    private async Task UnpackAsync()
    {
        string? archive = null;
        if (_active.CurrentItem is { IsParent: false } c && c.Entry.IsArchive) archive = c.FullPath;
        else if (VfsPath.IsArchivePath(_active.CurrentPath)) archive = VfsPath.SplitArchive(_active.CurrentPath).Archive;
        if (archive is null) { Dlg.Info(this, "Rozbaliť", "Vyberte archív (ZIP, 7z, RAR, TAR…)."); return; }
        var targetDir = IsLocal(Other.CurrentPath) ? Other.CurrentPath : Path.GetDirectoryName(archive) ?? Other.CurrentPath;
        var r = CopyMoveDialog.Show(this, "Rozbaliť", $"Rozbaliť „{Path.GetFileName(archive)}“ do:", targetDir);
        if (r is null) return;
        var (dir, _) = await ResolveTargetAsync(r.Value.Target, 2);
        await EnsureDirectoryAsync(dir);
        var vfs = Svc.Current.Vfs;
        var root = VfsPath.MakeArchivePath(archive, "/");
        var entries = await vfs.ListAsync(root);
        if (entries.Count == 0) { Dlg.Info(this, "Rozbaliť", "Archív je prázdny."); return; }
        var req = new OperationRequest(OperationKind.Copy, entries.Select(e => e.FullPath).ToList(), dir, null, false, r.Value.Verify);
        Svc.Current.Queue.Enqueue(req, $"Rozbalenie: {Path.GetFileName(archive)} → {dir}");
    }

    private void CompareDirs()
    {
        var (l, r) = DirectoryComparer.Compare(LeftPanel.Entries.Select(e => e.Entry), RightPanel.Entries.Select(e => e.Entry));
        LeftPanel.MarkNames(l);
        RightPanel.MarkNames(r);
    }

    // ---------- Príkazový riadok ----------

    private async void CommandLine_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; CommandLine.Clear(); _active.FocusList(); return; }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        var text = CommandLine.Text.Trim();
        if (text.Length == 0) { _active.FocusList(); return; }
        await Safe(async () =>
        {
            if (text.StartsWith("cd ", StringComparison.OrdinalIgnoreCase) || text.Equals("cd..", StringComparison.OrdinalIgnoreCase))
            {
                var target = text.Equals("cd..", StringComparison.OrdinalIgnoreCase) ? ".." : text[3..].Trim().Trim('"');
                var dest = target == ".." ? Svc.Current.Vfs.GetParent(_active.CurrentPath) : (Path.IsPathRooted(target) || VfsPath.IsRemote(target) ? target : Svc.Current.Vfs.Combine(_active.CurrentPath, target));
                if (dest is not null && await _active.NavigateAsync(dest)) { CommandLine.Clear(); _active.FocusList(); }
                return;
            }
            if (!IsLocal(_active.CurrentPath))
            {
                Dlg.Info(this, "Príkazový riadok", "Príkazy sa dajú spúšťať iba v lokálnom priečinku.");
                return;
            }
            Process.Start(new ProcessStartInfo("cmd.exe", "/K " + text) { WorkingDirectory = _active.CurrentPath, UseShellExecute = true });
            CommandLine.Clear();
            _active.FocusList();
        });
    }

    // ---------- Fronta ----------

    private void OnJobChanged(OperationJob job)
    {
        UpdateQueueStrip();
        if (!job.IsFinished) return;
        _ = Safe(RefreshBothAsync);
        if (!_reportedJobs.Add(job.Id)) return;
        if (job.State == JobState.Failed)
            Dlg.Info(this, "Operácia zlyhala", $"{job.Title}\n\n{job.Error?.Message}", true);
        else if (job.State == JobState.CompletedWithErrors && job.Result is { } r)
            Dlg.Info(this, "Operácia skončila s chybami",
                $"{job.Title}\n\nÚspešne: {r.FilesProcessed}, chýb: {r.Failures.Count}\n\n" + string.Join("\n", r.Failures.Take(10).Select(f => $"{f.Item}: {f.Message}")) + (r.Failures.Count > 10 ? "\n…" : ""), true);
    }

    private void UpdateQueueStrip()
    {
        var jobs = Svc.Current.Queue.Jobs;
        var running = jobs.FirstOrDefault(j => j.State == JobState.Running);
        var queued = jobs.Count(j => j.State == JobState.Queued);
        QueueCancel.IsEnabled = running is not null;
        if (running is not null)
        {
            var p = running.Progress;
            var pct = (p?.Fraction ?? 0) * 100;
            QueueBar.Value = pct;
            QueueText.Text = $"{running.Title}   {pct:0}%" + (p is not null && p.BytesPerSecond > 0 ? $"   {SizeFormatter.Format((long)p.BytesPerSecond)}/s" : "") + (queued > 0 ? $"   (+{queued} čaká)" : "");
        }
        else
        {
            QueueBar.Value = 0;
            var last = jobs.LastOrDefault();
            QueueText.Text = last is null ? "Fronta: nečinná" : $"Posledná úloha: {last.Title} – {(last.State == JobState.Completed ? "hotovo" : last.State == JobState.Canceled ? "zrušené" : "s chybami")}";
        }
    }

    private void QueueCancel_Click(object sender, RoutedEventArgs e)
    {
        Svc.Current.Queue.Jobs.FirstOrDefault(j => j.State == JobState.Running)?.Cancel();
    }

    // ---------- Menu ----------

    private async void Menu_Connections(object s, RoutedEventArgs e) => await Safe(ConnectionsAsync);
    private async void Menu_Search(object s, RoutedEventArgs e) => await Safe(SearchAsync);
    private async void Menu_Pack(object s, RoutedEventArgs e) => await Safe(PackAsync);
    private async void Menu_Unpack(object s, RoutedEventArgs e) => await Safe(UnpackAsync);
    private async void Menu_Rename(object s, RoutedEventArgs e) => await Safe(RenameAsync);
    private async void Menu_NewFile(object s, RoutedEventArgs e) => await Safe(NewFileAsync);
    private void Menu_Exit(object s, RoutedEventArgs e) => Close();
    private async void Menu_MarkGroup(object s, RoutedEventArgs e) => await Safe(() => MaskAsync(true));
    private async void Menu_UnmarkGroup(object s, RoutedEventArgs e) => await Safe(() => MaskAsync(false));
    private void Menu_MarkAll(object s, RoutedEventArgs e) => _active.MarkAll(false, true);
    private void Menu_UnmarkAll(object s, RoutedEventArgs e) => _active.MarkAll(false, false);
    private void Menu_Invert(object s, RoutedEventArgs e) => _active.InvertMarks();
    private void Menu_SameExt(object s, RoutedEventArgs e) => _active.MarkSameExtension(true);
    private async void Menu_NewFolder(object s, RoutedEventArgs e) => await Safe(NewFolderAsync);
    private async void Menu_Refresh(object s, RoutedEventArgs e) => await Safe(RefreshBothAsync);
    private async void Menu_Sizes(object s, RoutedEventArgs e) => await Safe(_active.ComputeSizesAsync);
    private void Menu_Compare(object s, RoutedEventArgs e) => CompareDirs();
    private async void Menu_Swap(object s, RoutedEventArgs e) => await Safe(SwapPanelsAsync);
    private async void Menu_Mirror(object s, RoutedEventArgs e) => await Safe(() => Other.NavigateAsync(_active.CurrentPath, null, true));
    private async void Menu_Root(object s, RoutedEventArgs e) => await Safe(_active.GoRootAsync);
    private void Menu_FocusPath(object s, RoutedEventArgs e) => _active.FocusPathBox();
    private void Menu_SortName(object s, RoutedEventArgs e) => _active.SortBy("name");
    private void Menu_SortExt(object s, RoutedEventArgs e) => _active.SortBy("ext");
    private void Menu_SortDate(object s, RoutedEventArgs e) => _active.SortBy("date");
    private void Menu_SortSize(object s, RoutedEventArgs e) => _active.SortBy("size");
    private async void Menu_NewTab(object s, RoutedEventArgs e) => await Safe(_active.NewTabAsync);
    private async void Menu_CloseTab(object s, RoutedEventArgs e) => await Safe(_active.CloseTabAsync);
    private void Menu_Queue(object s, RoutedEventArgs e) => new QueueWindow(this).Show();

    private async void Menu_Settings(object s, RoutedEventArgs e)
    {
        if (new SettingsWindow(this).ShowDialog() == true) await Safe(RefreshBothAsync);
    }

    private void Menu_About(object s, RoutedEventArgs e) => new AboutWindow(this).ShowDialog();
    private bool _updateDismissed;

    private void RefreshUpdateBar()
    {
        switch (AppUpdater.State)
        {
            case UpdateState.Downloading:
                UpdateText.Text = $"Sťahuje sa nová verzia {AppUpdater.AvailableVersion} ({AppUpdater.Progress:P0})…";
                UpdateInstall.Visibility = Visibility.Collapsed;
                UpdateBar.Visibility = _updateDismissed ? Visibility.Collapsed : Visibility.Visible;
                break;
            case UpdateState.Ready:
                UpdateText.Text = $"Nová verzia {AppUpdater.AvailableVersion} je pripravená (teraz {AppUpdater.CurrentVersion}).";
                UpdateInstall.Visibility = Visibility.Visible;
                UpdateBar.Visibility = _updateDismissed ? Visibility.Collapsed : Visibility.Visible;
                break;
            default:
                UpdateBar.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void UpdateClose_Click(object s, RoutedEventArgs e) { _updateDismissed = true; UpdateBar.Visibility = Visibility.Collapsed; }

    private void UpdateInstall_Click(object s, RoutedEventArgs e)
    {
        var err = AppUpdater.InstallNow();
        if (err is not null) Dlg.Info(this, "Aktualizácia sa nezačala", err, true);
        else Application.Current.Shutdown();
    }

    private async void Menu_CheckUpdates(object s, RoutedEventArgs e)
    {
        _updateDismissed = false;
        if (AppUpdater.State == UpdateState.Ready) { RefreshUpdateBar(); return; }
        await AppUpdater.CheckAsync(manual: true);
        if (AppUpdater.State == UpdateState.Failed) Dlg.Info(this, "Aktualizácie", "Kontrola zlyhala:\n" + AppUpdater.LastError, true);
        else if (AppUpdater.State == UpdateState.Idle) Dlg.Info(this, "Aktualizácie", $"Máte najnovšiu verziu ({AppUpdater.CurrentVersion}).", false);
    }

    private void Menu_Help(object s, RoutedEventArgs e) => HelpManual.Open(this);

    // ---------- Vzhľad ----------

    private void ViewMenu_Opened(object sender, RoutedEventArgs e)
    {
        var st = Svc.Current.Settings;
        StyleVia.IsChecked = st.Style != "m365";
        StyleM365.IsChecked = st.Style == "m365";
        ThemeLight.IsChecked = st.Theme == "light";
        ThemeDark.IsChecked = st.Theme == "dark";
        ThemeSystem.IsChecked = st.Theme is not ("light" or "dark");
    }

    private static void SetLook(string? style = null, string? theme = null, double? font = null)
    {
        var st = Svc.Current.Settings;
        if (style is not null) st.Style = style;
        if (theme is not null) st.Theme = theme;
        if (font is not null) st.FontSize = font.Value;
        Svc.Current.SaveSettings();
        Appearance.Apply();
    }

    private void ChangeFont(int delta) => SetLook(font: Math.Clamp(Svc.Current.Settings.FontSize + delta, 11, 20));

    private void Menu_StyleVia(object s, RoutedEventArgs e) => SetLook(style: "via");
    private void Menu_StyleM365(object s, RoutedEventArgs e) => SetLook(style: "m365");
    private void Menu_ThemeLight(object s, RoutedEventArgs e) => SetLook(theme: "light");
    private void Menu_ThemeDark(object s, RoutedEventArgs e) => SetLook(theme: "dark");
    private void Menu_ThemeSystem(object s, RoutedEventArgs e) => SetLook(theme: "system");
    private void Menu_FontSmaller(object s, RoutedEventArgs e) => ChangeFont(-1);
    private void Menu_FontBigger(object s, RoutedEventArgs e) => ChangeFont(1);
}
