using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ViaCommander.App.Services;
using ViaCommander.Core.Config;

namespace ViaCommander.App.Dialogs;

/// <summary>O programe: autor, vývoj, podpora (Buy me a coffee + QR).</summary>
public sealed class AboutWindow : Window
{
    // Adresa stránky „Buy me a coffee“. Zmeňte na presný odkaz autora, ktorý zodpovedá QR kódu.
    private const string CoffeeUrl = "https://buymeacoffee.com/viaimagia.com";
    private const string AuthorUrl = "https://viaimagia.com";

    public AboutWindow(Window owner)
    {
        Owner = owner;
        Title = "O programe Via.Commander";
        Width = 700;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var root = new Grid { Margin = new Thickness(24, 20, 24, 16) };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ľavý stĺpec
        var left = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(Logo());
        var titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Via.Commander", FontSize = 26, FontWeight = FontWeights.Bold });
        var ver = new TextBlock { Text = $"Verzia {AppUpdater.CurrentVersion} · dvojpanelový správca súborov" };
        ver.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
        titles.Children.Add(ver);
        head.Children.Add(titles);
        left.Children.Add(head);

        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 12) };
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        card.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        void Row(int r, string label, UIElement value)
        {
            var l = new TextBlock { Text = label, Margin = new Thickness(0, 3, 18, 3) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
            Grid.SetRow(l, r); grid.Children.Add(l);
            if (value is FrameworkElement fe) fe.Margin = new Thickness(0, 3, 0, 3);
            Grid.SetRow(value, r); Grid.SetColumn(value, 1); grid.Children.Add(value);
        }
        var link = new TextBlock { FontWeight = FontWeights.SemiBold };
        var hl = new Hyperlink(new Run("VIAIMAGIA.COM")) { NavigateUri = new Uri(AuthorUrl) };
        hl.RequestNavigate += (_, e) => Open(e.Uri.AbsoluteUri);
        link.Inlines.Add(hl);
        Row(0, "Autor", link);
        Row(1, "Vývoj", new TextBlock { Text = "Claude AI (Anthropic)" });
        card.Child = grid;
        left.Children.Add(card);

        left.Children.Add(new TextBlock
        {
            Text = "FTP, FTPS, SFTP a archívy ZIP, 7z, RAR, TAR. Bez telemetrie, heslá iba šifrované (Windows DPAPI), beh bez práv správcu.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        var path = new TextBlock { Text = AppPaths.DataDir, FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        path.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
        left.Children.Add(path);
        var upd = new Button { Content = "Skontrolovať aktualizácie", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
        upd.Click += async (_, _) =>
        {
            upd.IsEnabled = false;
            await AppUpdater.CheckAsync(manual: true);
            upd.Content = AppUpdater.State switch
            {
                UpdateState.Failed => "Kontrola zlyhala: " + AppUpdater.LastError,
                UpdateState.Idle => "Máte najnovšiu verziu",
                _ => $"Nová verzia {AppUpdater.AvailableVersion} (pozri lištu v hlavnom okne)"
            };
            upd.IsEnabled = AppUpdater.State == UpdateState.Failed;
        };
        left.Children.Add(upd);
        Grid.SetColumn(left, 0);
        root.Children.Add(left);

        // pravý stĺpec: podpora
        var right = new Border { Width = 230, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14) };
        right.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        right.SetResourceReference(Border.BackgroundProperty, "PanelBg");
        var rp = new StackPanel();
        rp.Children.Add(new TextBlock { Text = "Páči sa vám program?", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        var qr = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(6), Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Center };
        qr.Child = new Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Assets/bmc-qr.png")),
            Width = 170, Height = 170,
            ToolTip = "QR kód: Buy me a coffee"
        };
        System.Windows.Automation.AutomationProperties.SetName(qr.Child, "QR kód Buy me a coffee");
        rp.Children.Add(qr);
        var coffee = new Button
        {
            Content = "Buy me a coffee",
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(10, 7, 10, 7),
            FontWeight = FontWeights.Bold,
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xDD, 0x00)),
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x24, 0x30)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x24, 0x30))
        };
        coffee.Click += (_, _) => Open(CoffeeUrl);
        rp.Children.Add(coffee);
        var or = new TextBlock { Text = "alebo naskenujte QR kód", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), FontSize = 12 };
        or.SetResourceReference(TextBlock.ForegroundProperty, "MutedFg");
        rp.Children.Add(or);
        right.Child = rp;
        Grid.SetColumn(right, 1);
        root.Children.Add(right);

        var outer = new StackPanel();
        outer.Children.Add(root);
        var bar = Dlg.Buttons();
        bar.Margin = new Thickness(0, 0, 24, 16);
        Dlg.AddButton(bar, "Zavrieť", true, true, Close);
        outer.Children.Add(bar);
        Content = outer;
    }

    private static UIElement Logo()
    {
        var c = new Canvas { Width = 56, Height = 56 };
        c.Children.Add(new Rectangle { Width = 56, Height = 56, RadiusX = 13, RadiusY = 13, Fill = new SolidColorBrush(Color.FromRgb(0x1D, 0x5C, 0xBF)) });
        c.Children.Add(Bar(14, 0xFF));
        c.Children.Add(Bar(31, 0xB3));
        return c;
    }

    private static Rectangle Bar(double x, byte alpha)
    {
        var r = new Rectangle { Width = 12, Height = 28, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)) };
        Canvas.SetLeft(r, x); Canvas.SetTop(r, 14);
        return r;
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Dlg.Info(null, "Odkaz sa nepodarilo otvoriť", ex.Message, true); }
    }
}
