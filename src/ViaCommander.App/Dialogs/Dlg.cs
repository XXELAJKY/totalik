using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ViaCommander.App.Dialogs;

/// <summary>Malé pomocné dialógy skladané v kóde (jednotný vzhľad, žiadne ďalšie súbory XAML).</summary>
public static class Dlg
{
    public static Window Create(Window? owner, string title, double width = 460)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Owner = owner
        };
        w.SetResourceReference(Control.BackgroundProperty, "WindowBg");
        w.SetResourceReference(Control.ForegroundProperty, "TextFg");
        return w;
    }

    public static Button AddButton(Panel panel, string text, bool isDefault, bool isCancel, Action click, double width = 90)
    {
        var b = new Button { Content = text, MinWidth = width, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4), IsDefault = isDefault, IsCancel = isCancel };
        b.Click += (_, _) => click();
        panel.Children.Add(b);
        return b;
    }

    public static StackPanel Buttons() => new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };

    public static TextBlock Label(string text, bool wrap = true, Thickness? margin = null) =>
        new() { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = margin ?? new Thickness(0, 0, 0, 6) };

    /// <summary>Zobrazí chybu alebo informáciu.</summary>
    public static void Info(Window? owner, string title, string message, bool error = false) =>
        MessageBox.Show(owner ?? Application.Current.MainWindow, message, title, MessageBoxButton.OK, error ? MessageBoxImage.Error : MessageBoxImage.Information);

    public static bool Confirm(Window? owner, string title, string message, string yes = "Áno", string no = "Nie", bool warning = false)
    {
        var w = Create(owner, title);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Label(message));
        var bar = Buttons();
        var result = false;
        AddButton(bar, yes, true, false, () => { result = true; w.Close(); });
        AddButton(bar, no, false, true, () => w.Close());
        root.Children.Add(bar);
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    /// <summary>Jednoriadkový vstup. Vráti null pri zrušení.</summary>
    public static string? Input(Window? owner, string title, string prompt, string initial = "", bool selectNameOnly = false)
    {
        var w = Create(owner, title);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Label(prompt));
        var box = new TextBox { Text = initial, Padding = new Thickness(4, 3, 4, 3) };
        root.Children.Add(box);
        string? result = null;
        var bar = Buttons();
        AddButton(bar, "OK", true, false, () => { result = box.Text; w.Close(); });
        AddButton(bar, "Zrušiť", false, true, () => w.Close());
        root.Children.Add(bar);
        w.Content = root;
        w.Loaded += (_, _) =>
        {
            box.Focus();
            if (selectNameOnly)
            {
                var dot = initial.LastIndexOf('.');
                box.Select(0, dot > 0 ? dot : initial.Length);
            }
            else box.SelectAll();
        };
        w.ShowDialog();
        return result;
    }
}
