using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ViaCommander.App.Services;

namespace ViaCommander.App.Dialogs;

/// <summary>Úvodná obrazovka (štýl C z návrhu): logo, názov, verzia, priebeh načítania, autor a vývoj.</summary>
public sealed class SplashWindow : Window
{
    private readonly TextBlock _status = new() { Text = "Spúšťam…" };
    private readonly Border _fill = new() { Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Grid _track = new() { Height = 5, Background = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)) };

    /// <summary>Podľa nastavenia: raz denne a po aktualizácii (zmena verzie).</summary>
    public static bool ShouldShow()
    {
        var s = Svc.Current.Settings;
        return s.ShowSplash && (s.LastSplashDate != DateTime.Today.ToString("yyyy-MM-dd") || s.LastSplashVersion != AppUpdater.CurrentVersion);
    }

    public static void MarkShown()
    {
        var s = Svc.Current.Settings;
        s.LastSplashDate = DateTime.Today.ToString("yyyy-MM-dd");
        s.LastSplashVersion = AppUpdater.CurrentVersion;
        Svc.Current.SaveSettings();
    }

    public SplashWindow()
    {
        Tag = "nostyle";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 548; Height = 308;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Title = "Via.Commander";
        FontFamily = new FontFamily("Segoe UI Variable, Segoe UI");
        Foreground = Brushes.White;

        var card = new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.35, Color = Color.FromRgb(0x0F, 0x1E, 0x3C) },
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0x1A, 0x4F, 0x9F), 0), new(Color.FromRgb(0x1F, 0x5F, 0xBF), 0.55), new(Color.FromRgb(0x2C, 0x75, 0xD9), 1)
                }, new Point(0, 0), new Point(1, 1))
        };

        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // logo + názov
        var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(36, 0, 36, 0) };
        head.Children.Add(Logo());
        var t = new StackPanel { Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = "Via.Commander", FontSize = 36, FontWeight = FontWeights.Bold });
        t.Children.Add(new TextBlock { Text = "Dvojpanelový správca súborov", FontSize = 15, Opacity = 0.85 });
        head.Children.Add(t);
        rows.Children.Add(head);

        // stav + verzia
        var info = new Grid { Margin = new Thickness(36, 0, 36, 14) };
        info.Children.Add(_status);
        _status.FontSize = 12; _status.Opacity = 0.9;
        info.Children.Add(new TextBlock { Text = "Verzia " + AppUpdater.CurrentVersion, FontSize = 12, Opacity = 0.9, HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetRow(info, 1); rows.Children.Add(info);

        // priebeh
        _track.Children.Add(_fill);
        Grid.SetRow(_track, 2); rows.Children.Add(_track);

        // pätička
        var foot = new Grid { Background = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)) };
        foot.Children.Add(new TextBlock { Text = "© VIAIMAGIA.COM", FontSize = 11.5, Margin = new Thickness(36, 8, 0, 8) });
        foot.Children.Add(new TextBlock { Text = "Vývoj: Claude AI (Anthropic)", FontSize = 11.5, Margin = new Thickness(0, 8, 36, 8), HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetRow(foot, 3); rows.Children.Add(foot);

        card.Child = rows;
        Content = card;

        MouseDown += (_, _) => Close();
        KeyDown += (_, _) => Close();
    }

    private static UIElement Logo()
    {
        var c = new Canvas { Width = 84, Height = 84 };
        c.Children.Add(new Rectangle { Width = 84, Height = 84, RadiusX = 19, RadiusY = 19, Fill = Brushes.White });
        var blue = Color.FromRgb(0x1F, 0x5F, 0xBF);
        AddBar(c, 21, new SolidColorBrush(blue));
        AddBar(c, 46, new SolidColorBrush(Color.FromArgb(179, blue.R, blue.G, blue.B)));
        return c;
    }

    private static void AddBar(Canvas c, double x, Brush b)
    {
        var r = new Rectangle { Width = 18, Height = 42, RadiusX = 4, RadiusY = 4, Fill = b };
        Canvas.SetLeft(r, x); Canvas.SetTop(r, 21);
        c.Children.Add(r);
    }

    /// <summary>Nastaví text a priebeh (0 až 1) a okamžite ho vykreslí, aj keď hlavné vlákno pracuje.</summary>
    public void Report(string text, double fraction)
    {
        UpdateLayout();
        _status.Text = text;
        _fill.Width = Math.Max(0, Math.Min(1, fraction)) * _track.ActualWidth;
        Dispatcher.Invoke(DispatcherPriority.Render, () => { });
    }
}
