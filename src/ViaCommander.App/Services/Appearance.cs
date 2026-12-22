using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ViaCommander.App.Services;

/// <summary>
/// Vzhľad programu: štýl okna (Via / Microsoft 365) × téma (svetlá / tmavá / podľa systému) × veľkosť písma.
/// Farby sú v zdrojoch aplikácie pod pevnými názvami, ostatné XAML ich berie cez DynamicResource,
/// takže zmena sa prejaví hneď bez reštartu.
/// </summary>
public static class Appearance
{
    private sealed record Palette(
        string WindowBg, string PanelBg, string TextFg, string MutedFg, string Border, string ToolbarBg, string Accent,
        string PathActiveBg, string PathActiveFg, string PathInactiveBg, string PathInactiveFg, string PathLine,
        string MarkedFg, string CursorBg, string CursorFg, string CursorMarkedFg, string CursorInactiveBg,
        string RowBarActive, string RowBarInactive, string HeaderBg, string FKeyBg, string Hover,
        string DriveGroupBg, string DriveActiveBg, string DriveActiveFg, string DriveInactiveFg);

    // ---- Via ----
    private static readonly Palette ViaLight = new("#F3F4F6", "#FFFFFF", "#1B1F24", "#59606B", "#C9CED8", "#E9ECF0", "#1D5CBF",
        "#1D5CBF", "#FFFFFF", "#D8DCE2", "#2B3037", "Transparent",
        "#C62828", "#1D5CBF", "#FFFFFF", "#FFD0D0", "#C9D3E3",
        "Transparent", "Transparent", "#F0F2F5", "#E9ECF0", "#D6DEEC",
        "#E4E7ED", "#FFFFFF", "#164A9E", "#2B3345");

    private static readonly Palette ViaDark = new("#1E2128", "#262A33", "#E8EAEE", "#A9B0BD", "#3A404C", "#2A2F39", "#6AA5F2",
        "#2F6FD6", "#FFFFFF", "#333945", "#D5D9E1", "Transparent",
        "#FF8A80", "#2F6FD6", "#FFFFFF", "#FFD0CC", "#3A4254",
        "Transparent", "Transparent", "#2D323C", "#2A2F39", "#3A4254",
        "#333945", "#262A33", "#9CC3FF", "#D5D9E1");

    // ---- Microsoft 365 (Fluent) ----
    private static readonly Palette M365Light = new("#F3F3F3", "#FFFFFF", "#242424", "#505050", "#E0E0E0", "#FFFFFF", "#0F6CBD",
        "#FFFFFF", "#242424", "#F5F5F5", "#424242", "#0F6CBD",
        "#B10E1C", "#EBF3FC", "#242424", "#B10E1C", "#F0F0F0",
        "#0F6CBD", "#A0A0A0", "#F5F5F5", "#F3F3F3", "#E8E8E8",
        "Transparent", "#EBF3FC", "#0A5A9E", "#303030");

    private static readonly Palette M365Dark = new("#202020", "#2B2B2B", "#FFFFFF", "#C8C8C8", "#3D3D3D", "#2B2B2B", "#479EF5",
        "#2B2B2B", "#FFFFFF", "#262626", "#D6D6D6", "#479EF5",
        "#FF99A4", "#0C3B5E", "#FFFFFF", "#FF99A4", "#383838",
        "#479EF5", "#7A7A7A", "#262626", "#262626", "#3D3D3D",
        "Transparent", "#0C3B5E", "#9FCBFF", "#E0E0E0");

    public static bool IsDark { get; private set; }

    private static bool _hooked;

    public static bool SystemUsesDarkApps()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    /// <summary>Použije aktuálne nastavenia (štýl, téma, písmo) na celú aplikáciu.</summary>
    public static void Apply()
    {
        var s = Svc.Current.Settings;
        var dark = s.Theme switch { "dark" => true, "light" => false, _ => SystemUsesDarkApps() };
        var m365 = s.Style == "m365";
        IsDark = dark;
        var p = (m365, dark) switch
        {
            (false, false) => ViaLight,
            (false, true) => ViaDark,
            (true, false) => M365Light,
            _ => M365Dark
        };

        var r = Application.Current.Resources;
        void B(string key, string color) => r[key] = Frozen((Color)ColorConverter.ConvertFromString(color));
        B("WindowBg", p.WindowBg); B("PanelBg", p.PanelBg); B("TextFg", p.TextFg); B("MutedFg", p.MutedFg);
        B("BorderBrush", p.Border); B("ToolbarBg", p.ToolbarBg); B("AccentBrush", p.Accent);
        B("PathActiveBg", p.PathActiveBg); B("PathActiveFg", p.PathActiveFg);
        B("PathInactiveBg", p.PathInactiveBg); B("PathInactiveFg", p.PathInactiveFg); B("PathLineBrush", p.PathLine);
        B("MarkedFg", p.MarkedFg); B("CursorBg", p.CursorBg); B("CursorFg", p.CursorFg);
        B("CursorMarkedFg", p.CursorMarkedFg); B("CursorInactiveBg", p.CursorInactiveBg);
        B("RowBarActive", p.RowBarActive); B("RowBarInactive", p.RowBarInactive);
        B("HeaderBg", p.HeaderBg); B("FKeyBg", p.FKeyBg); B("HoverBg", p.Hover);
        B("DriveGroupBg", p.DriveGroupBg); B("DriveActiveBg", p.DriveActiveBg);
        B("DriveActiveFg", p.DriveActiveFg); B("DriveInactiveFg", p.DriveInactiveFg);

        // tvar štýlu
        r["PanelCorner"] = new CornerRadius(m365 ? 8 : 6);
        r["ControlCorner"] = new CornerRadius(m365 ? 4 : 5);
        r["PathBorderThickness"] = m365 ? new Thickness(0, 0, 0, 2) : new Thickness(0);
        r["RowBarThickness"] = m365 ? new Thickness(3, 0, 0, 0) : new Thickness(0);
        r["DriveGroupCorner"] = new CornerRadius(m365 ? 0 : 7);
        r["DriveGroupPadding"] = m365 ? new Thickness(0) : new Thickness(2);
        r["ToolbarMargin"] = m365 ? new Thickness(8, 6, 8, 0) : new Thickness(0);
        r["ToolbarCorner"] = new CornerRadius(m365 ? 8 : 0);
        r["ToolbarBorder"] = m365 ? new Thickness(1) : new Thickness(0, 1, 0, 1);
        r["FKeyCorner"] = new CornerRadius(m365 ? 4 : 5);

        r["AppFontSize"] = Math.Clamp(s.FontSize, 11, 20);
        r["AppFontSizeSmall"] = Math.Clamp(s.FontSize, 11, 20) - 1;

        try { Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light; }
        catch { /* starší systém bez podpory Fluent: zostane klasický vzhľad s našimi farbami */ }

        foreach (Window w in Application.Current.Windows) ApplyTo(w);
        Changed?.Invoke();

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category == UserPreferenceCategory.General && Svc.Current.Settings.Theme == "system")
                    Application.Current.Dispatcher.BeginInvoke(Apply);
            };
        }
    }

    public static event Action? Changed;

    public static void ApplyTo(Window w)
    {
        if (w.Tag as string == "nostyle") return;
        w.FontSize = Math.Clamp(Svc.Current.Settings.FontSize, 11, 20);
        w.SetResourceReference(Window.BackgroundProperty, "WindowBg");
        w.SetResourceReference(Window.ForegroundProperty, "TextFg");
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
