using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ViaCommander.App.Services;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Tools;

namespace ViaCommander.App.Dialogs;

/// <summary>Fronta operácií: prehľad prebiehajúcich a dokončených úloh.</summary>
public sealed class QueueWindow : Window
{
    public sealed class JobRow
    {
        public required OperationJob Job { get; init; }
        public string Title => Job.Title;
        public string State => Job.State switch
        {
            JobState.Queued => "čaká",
            JobState.Running => "beží",
            JobState.Completed => "hotovo",
            JobState.CompletedWithErrors => "hotovo s chybami",
            JobState.Canceled => "zrušené",
            _ => "zlyhalo"
        };
        public double Percent => (Job.Progress?.Fraction ?? (Job.IsFinished ? 1 : 0)) * 100;
        public string Detail => Job.Progress is { } p && Job.State == JobState.Running
            ? $"{SizeFormatter.Format(p.DoneBytes)} / {SizeFormatter.Format(p.TotalBytes)}   {SizeFormatter.Format((long)p.BytesPerSecond)}/s"
            : Job.Result is { } r ? $"{r.FilesProcessed} súborov, {SizeFormatter.Format(r.BytesProcessed)}, {r.Elapsed:mm\\:ss}" : "";
    }

    private readonly ListView _list = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public QueueWindow(Window owner)
    {
        Owner = owner;
        Title = "Fronta operácií";
        Width = 760; Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBg");

        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn { Header = "Úloha", Width = 280, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(JobRow.Title)) });
        gv.Columns.Add(new GridViewColumn { Header = "Stav", Width = 110, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(JobRow.State)) });
        var pbTemplate = new DataTemplate();
        var pb = new FrameworkElementFactory(typeof(ProgressBar));
        pb.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new System.Windows.Data.Binding(nameof(JobRow.Percent)) { Mode = System.Windows.Data.BindingMode.OneWay });
        pb.SetValue(System.Windows.Controls.Primitives.RangeBase.MaximumProperty, 100.0);
        pb.SetValue(HeightProperty, 12.0);
        pb.SetValue(WidthProperty, 90.0);
        pbTemplate.VisualTree = pb;
        gv.Columns.Add(new GridViewColumn { Header = "Priebeh", Width = 100, CellTemplate = pbTemplate });
        gv.Columns.Add(new GridViewColumn { Header = "Podrobnosti", Width = 230, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(JobRow.Detail)) });
        _list.View = gv;
        _list.Margin = new Thickness(10, 10, 10, 0);

        var bar = Dlg.Buttons();
        bar.Margin = new Thickness(10);
        Dlg.AddButton(bar, "Chyby…", false, false, ShowFailures);
        Dlg.AddButton(bar, "Zrušiť úlohu", false, false, () => { if (_list.SelectedItem is JobRow r && !r.Job.IsFinished) r.Job.Cancel(); }, 100);
        Dlg.AddButton(bar, "Zavrieť", true, true, Close);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(_list);
        Content = dock;

        _timer.Tick += (_, _) => Reload();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Reload();
    }

    private void Reload()
    {
        var sel = (_list.SelectedItem as JobRow)?.Job.Id;
        var rows = Svc.Current.Queue.Jobs.OrderByDescending(j => j.Id).Select(j => new JobRow { Job = j }).ToList();
        _list.ItemsSource = rows;
        if (sel is not null) _list.SelectedItem = rows.FirstOrDefault(r => r.Job.Id == sel);
    }

    private void ShowFailures()
    {
        if (_list.SelectedItem is not JobRow r) return;
        var lines = new List<string>();
        if (r.Job.Error is { } e) lines.Add(e.Message);
        if (r.Job.Result is { } res) lines.AddRange(res.Failures.Take(40).Select(f => $"{f.Item}: {f.Message}"));
        Dlg.Info(this, "Chyby úlohy", lines.Count == 0 ? "Úloha neskončila s chybami." : string.Join("\n", lines), lines.Count > 0);
    }
}
