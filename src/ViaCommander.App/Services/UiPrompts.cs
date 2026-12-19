using System.Windows;
using System.Windows.Controls;
using ViaCommander.App.Dialogs;
using ViaCommander.Core.Operations;
using ViaCommander.Core.Vfs;

namespace ViaCommander.App.Services;

/// <summary>Dialógy pre pripojenia (heslo, dôvera k serveru, nešifrované FTP). Volajú sa z vlákien na pozadí, preto cez Dispatcher.</summary>
public sealed class UiPrompts : IRemotePrompts
{
    private static Window? Owner => Application.Current.MainWindow;

    private static Task<T> OnUi<T>(Func<T> f)
    {
        var d = Application.Current.Dispatcher;
        if (d.CheckAccess()) return Task.FromResult(f());
        return d.InvokeAsync(f).Task;
    }

    public Task<RemoteCredentials?> RequestCredentialsAsync(RemoteLocation location, string? failureMessage, CancellationToken ct) =>
        OnUi(() =>
        {
            var w = Dlg.Create(Owner, "Prihlásenie");
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Dlg.Label($"Server: {location.Scheme}://{location.Host}:{location.Port}", false));
            if (!string.IsNullOrEmpty(failureMessage))
            {
                var err = Dlg.Label(failureMessage);
                err.SetResourceReference(TextBlock.ForegroundProperty, "MarkedFg");
                root.Children.Add(err);
            }
            root.Children.Add(Dlg.Label("Používateľ:", false, new Thickness(0, 4, 0, 2)));
            var user = new TextBox { Text = location.User ?? "", Padding = new Thickness(4, 3, 4, 3) };
            root.Children.Add(user);
            root.Children.Add(Dlg.Label("Heslo:", false, new Thickness(0, 8, 0, 2)));
            var pass = new PasswordBox { Padding = new Thickness(4, 3, 4, 3) };
            root.Children.Add(pass);
            root.Children.Add(Dlg.Label("Heslo sa uchová iba v pamäti, kým program beží. Trvalo sa ukladá len v správcovi pripojení (šifrovane cez Windows DPAPI).", true, new Thickness(0, 8, 0, 0)));
            RemoteCredentials? result = null;
            var bar = Dlg.Buttons();
            Dlg.AddButton(bar, "Prihlásiť", true, false, () => { result = new RemoteCredentials(user.Text, pass.Password); w.Close(); });
            Dlg.AddButton(bar, "Zrušiť", false, true, () => w.Close());
            root.Children.Add(bar);
            w.Content = root;
            w.Loaded += (_, _) => (string.IsNullOrEmpty(user.Text) ? (Control)user : pass).Focus();
            w.ShowDialog();
            return result;
        });

    public Task<bool> ConfirmTrustAsync(TrustRequest request, CancellationToken ct) =>
        OnUi(() =>
        {
            var kind = request.Kind == "ssh" ? "kľúč servera SSH" : "certifikát TLS";
            var title = request.Changed ? "POZOR: zmenený " + kind : "Neznámy " + kind;
            var w = Dlg.Create(Owner, title, 520);
            var root = new StackPanel { Margin = new Thickness(16) };
            var head = Dlg.Label(request.Changed
                ? $"Server {request.Host}:{request.Port} predstavil INÝ {kind} než minule. Môže ísť o výmenu servera, ale aj o odpočúvanie spojenia. Pokračujte len ak viete, že sa kľúč zmenil."
                : $"Server {request.Host}:{request.Port} predstavuje {kind}, ktorý ešte nepoznáme. Porovnajte odtlačok so správcom servera.");
            if (request.Changed) head.SetResourceReference(TextBlock.ForegroundProperty, "MarkedFg");
            root.Children.Add(head);
            root.Children.Add(Dlg.Label("Nový odtlačok:", false, new Thickness(0, 4, 0, 2)));
            root.Children.Add(new TextBox { Text = request.Fingerprint, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont") });
            if (request.PreviousFingerprint is not null)
            {
                root.Children.Add(Dlg.Label("Pôvodný odtlačok:", false, new Thickness(0, 8, 0, 2)));
                root.Children.Add(new TextBox { Text = request.PreviousFingerprint, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont") });
            }
            var ok = false;
            var bar = Dlg.Buttons();
            Dlg.AddButton(bar, request.Changed ? "Napriek tomu dôverovať" : "Dôverovať a uložiť", false, false, () => { ok = true; w.Close(); }, 150);
            Dlg.AddButton(bar, "Odmietnuť", true, true, () => w.Close());
            root.Children.Add(bar);
            w.Content = root;
            w.ShowDialog();
            return ok;
        });

    public Task<bool> ConfirmInsecureFtpAsync(RemoteLocation location, CancellationToken ct) =>
        OnUi(() => Dlg.Confirm(Owner, "Nešifrované FTP",
            $"Pripájate sa na {location.Host} cez obyčajné FTP. Meno, heslo aj obsah súborov idú sieťou bez šifrovania a môže ich zachytiť ktokoľvek v sieti.\n\nPokračovať? (Ak server podporuje, použite radšej FTPS alebo SFTP.)",
            "Pokračovať", "Zrušiť", true));
}

/// <summary>Otázky počas kopírovania/presúvania: konflikt názvov a chyba.</summary>
public sealed class WpfOperationUi : IOperationUi
{
    private static Window? Owner => Application.Current.MainWindow;

    private static Task<T> OnUi<T>(Func<T> f) => Application.Current.Dispatcher.InvokeAsync(f).Task;

    public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo info, CancellationToken ct) =>
        OnUi(() =>
        {
            var w = Dlg.Create(Owner, "Súbor už existuje", 520);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Dlg.Label("V cieli už existuje súbor s týmto názvom:"));
            root.Children.Add(new TextBlock { Text = info.Existing.FullPath, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 10) });
            string Describe(Core.Vfs.VfsEntry e) =>
                $"{Core.Tools.SizeFormatter.Format(e.Size),10}   {(e.Modified is { } m ? m.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "")}";
            root.Children.Add(new TextBlock { Text = "Nový:      " + Describe(info.Source) + "\nExistujúci: " + Describe(info.Existing), FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont"), Margin = new Thickness(0, 0, 0, 10) });
            var all = new CheckBox { Content = "Použiť pre všetky ďalšie konflikty", Margin = new Thickness(0, 0, 0, 4) };
            root.Children.Add(all);
            var choice = ConflictChoice.Cancel;
            void Pick(ConflictChoice c) { choice = c; w.Close(); }
            var bar = Dlg.Buttons();
            bar.HorizontalAlignment = HorizontalAlignment.Stretch;
            var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (text, c) in new[] { ("Prepísať", ConflictChoice.Overwrite), ("Ak je novší", ConflictChoice.OverwriteIfNewer), ("Preskočiť", ConflictChoice.Skip), ("Premenovať", ConflictChoice.Rename), ("Zrušiť všetko", ConflictChoice.Cancel) })
            {
                var cc = c;
                var b = new Button { Content = text, Margin = new Thickness(4, 4, 0, 0), Padding = new Thickness(10, 4, 10, 4), IsCancel = c == ConflictChoice.Cancel };
                b.Click += (_, _) => Pick(cc);
                wrap.Children.Add(b);
            }
            bar.Children.Add(wrap);
            root.Children.Add(bar);
            w.Content = root;
            w.ShowDialog();
            return new ConflictDecision(choice, all.IsChecked == true && choice != ConflictChoice.Cancel);
        });

    public Task<ErrorChoice> HandleErrorAsync(string item, Exception error, CancellationToken ct) =>
        OnUi(() =>
        {
            var w = Dlg.Create(Owner, "Chyba pri operácii", 520);
            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Dlg.Label(item));
            var msg = Dlg.Label(error.Message);
            msg.SetResourceReference(TextBlock.ForegroundProperty, "MarkedFg");
            root.Children.Add(msg);
            var choice = ErrorChoice.Abort;
            var bar = Dlg.Buttons();
            Dlg.AddButton(bar, "Skúsiť znova", true, false, () => { choice = ErrorChoice.Retry; w.Close(); }, 100);
            Dlg.AddButton(bar, "Preskočiť", false, false, () => { choice = ErrorChoice.Skip; w.Close(); }, 80);
            Dlg.AddButton(bar, "Preskočiť všetky", false, false, () => { choice = ErrorChoice.SkipAll; w.Close(); }, 110);
            Dlg.AddButton(bar, "Prerušiť", false, true, () => { choice = ErrorChoice.Abort; w.Close(); }, 80);
            root.Children.Add(bar);
            w.Content = root;
            w.ShowDialog();
            return choice;
        });
}
