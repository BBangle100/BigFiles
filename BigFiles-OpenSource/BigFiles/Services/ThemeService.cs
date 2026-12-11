using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace BigFiles.Services;

public static class ThemeService
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

    public static bool IsLight { get; private set; }

    /// <summary>Mica есть в Windows 11 22H2 (сборка 22621) и новее.</summary>
    public static bool MicaSupported { get; } = Environment.OSVersion.Version.Build >= 22621;

    /// <summary>Mica сейчас включён (поддерживается системой и не выключен в настройках).</summary>
    public static bool MicaActive { get; private set; }

    public static void Init()
    {
        // плавное появление каждого окна
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        SystemEvents.UserPreferenceChanged += (s, e) =>
        {
            if (App.Cfg.Theme == "system")
                Application.Current.Dispatcher.BeginInvoke(new Action(Apply));
        };
        Apply();
    }

    private static bool SystemIsLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    private static Color Parse(string s, string fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(s); }
        catch { return (Color)ColorConverter.ConvertFromString(fallback); }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    public static void Apply()
    {
        var cfg = App.Cfg;
        string t = cfg.Theme ?? "system";
        if (t == "system") t = SystemIsLight() ? "light" : "dark";

        string b, c, x, a;
        if (t == "light") { b = "#F3F5F9"; c = "#FFFFFF"; x = "#1B1F2A"; a = "#2F6FED"; }
        else if (t == "custom") { b = cfg.Bg; c = cfg.Card; x = cfg.Text; a = cfg.Accent; }
        else { b = "#0F1115"; c = "#171A21"; x = "#E6E8EE"; a = "#4C8DFF"; }

        var cb = Parse(b, "#0F1115");
        var cc = Parse(c, "#171A21");
        var ct = Parse(x, "#E6E8EE");
        var ca = Parse(a, "#4C8DFF");
        bool light = (0.299 * cb.R + 0.587 * cb.G + 0.114 * cb.B) > 140;
        IsLight = light;

        var res = Application.Current.Resources;
        void Set(string key, Color col) => res[key + "Brush"] = new SolidColorBrush(col);

        MicaActive = cfg.Mica && MicaSupported;
        // с Mica фон окна и карточки слегка прозрачные, чтобы сквозь них было видно обои/цвет окна
        var winBg = MicaActive ? Color.FromArgb(light ? (byte)0xB8 : (byte)0x99, cb.R, cb.G, cb.B) : cb;
        var cardBg = MicaActive ? Color.FromArgb(0xD2, cc.R, cc.G, cc.B) : cc;
        res["WinBgBrush"] = new SolidColorBrush(winBg);

        Set("Bg", cb); Set("Card", cardBg); Set("Text", ct); Set("Accent", ca);
        Set("Muted", Mix(ct, cb, 0.42)); Set("Line", Mix(cb, ct, 0.14)); Set("Btn", Mix(cc, ct, 0.12));
        Set("Input", cb); Set("RowHover", Mix(cc, ct, 0.05)); Set("RowSel", Mix(cc, ca, 0.30)); Set("GridLine", Mix(cc, ct, 0.08));

        if (light)
        {
            Set("Green", Parse("#138A4B", "#138A4B")); Set("Yellow", Parse("#B86E00", "#B86E00")); Set("Red", Parse("#D12F2F", "#D12F2F"));
            Set("WarnBg", Parse("#FFF1D6", "#FFF1D6")); Set("WarnFg", Parse("#7A4B00", "#7A4B00"));
        }
        else
        {
            Set("Green", Parse("#3DDC84", "#3DDC84")); Set("Yellow", Parse("#FFB020", "#FFB020")); Set("Red", Parse("#FF5C5C", "#FF5C5C"));
            Set("WarnBg", Parse("#3A2E12", "#3A2E12")); Set("WarnFg", Parse("#FFD27A", "#FFD27A"));
        }

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
    }

    /// <summary>Тёмный/светлый заголовок окна под тему.</summary>
    public static void ApplyTitleBar(Window w)
    {
        try
        {
            var h = new WindowInteropHelper(w).EnsureHandle();
            int v = IsLight ? 0 : 1;
            DwmSetWindowAttribute(h, 20, ref v, 4);
            DwmSetWindowAttribute(h, 19, ref v, 4);
            ApplyBackdrop(h);
        }
        catch { }
    }

    /// <summary>Mica: система рисует материал позади окна. Если выключено — возвращаем обычный фон.</summary>
    private static void ApplyBackdrop(IntPtr h)
    {
        if (!MicaSupported) return;
        try
        {
            var src = HwndSource.FromHwnd(h);
            if (MicaActive)
            {
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(h, ref m);
                int t = 2;   // DWMSBT_MAINWINDOW = Mica
                DwmSetWindowAttribute(h, 38, ref t, 4);
            }
            else
            {
                int t = 1;   // DWMSBT_NONE
                DwmSetWindowAttribute(h, 38, ref t, 4);
                var m = new MARGINS();
                DwmExtendFrameIntoClientArea(h, ref m);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = SystemColors.WindowColor;
            }
        }
        catch { }
    }

    /// <summary>Содержимое окна плавно появляется и чуть выезжает снизу.</summary>
    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!App.Cfg.Animations) return;
            if (sender is not Window w || !ReferenceEquals(e.OriginalSource, w)) return;
            if (w.Content is not UIElement c) return;

            var tt = new TranslateTransform(0, 14);
            c.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
            fade.Completed += (s2, e2) => { c.BeginAnimation(UIElement.OpacityProperty, null); c.RenderTransform = null; };
            c.BeginAnimation(UIElement.OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        }
        catch { }
    }
}
