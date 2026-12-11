using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BigFiles.Services;

namespace BigFiles;

public partial class SettingsWindow : Window
{
    private bool _loading = true;

    public SettingsWindow()
    {
        InitializeComponent();
        var c = App.Cfg;

        lblVer.Text = "BigFiles " + AppInfo.Version;
        (Loc.Lang == "en" ? rbEn : rbRu).IsChecked = true;
        (c.Theme switch { "dark" => rbDark, "light" => rbLight, "custom" => rbCustom, _ => rbSystem }).IsChecked = true;
        chkAuto.IsChecked = SettingsService.GetAutostart();
        chkMin.IsChecked = c.StartMinimized;
        chkAutoScan.IsChecked = c.AutoScan;
        sMin.Text = c.MinMb.ToString(CultureInfo.InvariantCulture);
        sDays.Text = c.RecentDays.ToString(CultureInfo.InvariantCulture);
        sHidden.IsChecked = c.OnlyHidden;
        sPath.Text = c.DefaultPath ?? "";
        chkConfirm.IsChecked = c.ConfirmDelete;
        chkShellMenu.IsChecked = c.ShellMenu;
        chkMica.IsChecked = c.Mica && ThemeService.MicaSupported;
        chkMica.IsEnabled = ThemeService.MicaSupported;
        chkAnim.IsChecked = c.Animations;
        chkSnow.IsChecked = c.Snow;
        sldSnowInt.Value = c.SnowIntensity;
        sldSnowWind.Value = c.SnowWind;
        UpdateSnowUi();
        chkShowTray.IsChecked = c.ShowTray;
        chkCloseTray.IsChecked = c.CloseToTray;
        chkNotify.IsChecked = c.Notifications;
        chkNtfRam.IsChecked = c.NotifyRam;
        chkNtfDisk.IsChecked = c.NotifyDisk;
        sDisk.Text = c.DiskAlertPercent.ToString(CultureInfo.InvariantCulture);
        UpdateTrayEnabled();
        RefreshExcl();
        txtBg.Text = c.Bg; txtCard.Text = c.Card; txtText.Text = c.Text; txtAccent.Text = c.Accent;
        UpdateSwatches();
        UpdatePanel();

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        Closing += (s, e) => CommitAll();
        Loc.Changed += RenderSys;
        Closed += (s, e) => Loc.Changed -= RenderSys;
        _loading = false;

        LoadSys(false);
    }

    private void Save() => SettingsService.Save(App.Cfg);
    private void RefreshMain() => (Owner as MainWindow)?.ApplyCfg();

    private void UpdatePanel() =>
        panelCustom.Visibility = App.Cfg.Theme == "custom" ? Visibility.Visible : Visibility.Collapsed;

    private static Brush ToBrush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return Brushes.Gray; }
    }

    private void UpdateSwatches()
    {
        swBg.Background = ToBrush(txtBg.Text);
        swCard.Background = ToBrush(txtCard.Text);
        swText.Background = ToBrush(txtText.Text);
        swAccent.Background = ToBrush(txtAccent.Text);
    }

    // ---------- тема ----------
    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.Theme = (string)((RadioButton)sender).Tag;
        Save(); UpdatePanel(); ThemeService.Apply();
    }

    private void Hex_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var tb = (TextBox)sender;
        var t = tb.Text.Trim();
        if (!Regex.IsMatch(t, "^#[0-9A-Fa-f]{6}$")) return;
        t = t.ToUpperInvariant();
        switch ((string)tb.Tag)
        {
            case "bg": App.Cfg.Bg = t; break;
            case "card": App.Cfg.Card = t; break;
            case "text": App.Cfg.Text = t; break;
            case "accent": App.Cfg.Accent = t; break;
        }
        UpdateSwatches(); Save(); ThemeService.Apply();
    }

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        var key = (string)((Button)sender).Tag;
        var tb = key switch { "bg" => txtBg, "card" => txtCard, "text" => txtText, _ => txtAccent };
        using var d = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(tb.Text);
            d.Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
        }
        catch { }
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            tb.Text = $"#{d.Color.R:X2}{d.Color.G:X2}{d.Color.B:X2}";
    }

    // ---------- язык ----------
    private void Lang_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var l = (string)((RadioButton)sender).Tag;
        App.Cfg.Language = l;
        Save();
        Loc.SetLang(l);
    }

    // ---------- о системе ----------
    private List<SysItem> _sys;
    private static readonly HashSet<string> MainKeys = new HashSet<string>
        { "SI_OS", "SI_CPU", "SI_RAM", "SI_GPU", "SI_Disk", "SI_DiskHealth", "SI_Battery" };

    private void SysMore_Click(object sender, RoutedEventArgs e)
    {
        App.Cfg.SysExpanded = !App.Cfg.SysExpanded;
        Save();
        RenderSys();
    }

    private void LoadSys(bool force)
    {
        if (!force && SystemInfoService.Cached != null)
        {
            _sys = SystemInfoService.Cached;
            RenderSys();
            return;
        }
        txtSysLoading.Visibility = Visibility.Visible;
        sysPanel.Children.Clear();
        Task.Run(() =>
        {
            List<SysItem> res = null;
            try { res = SystemInfoService.Collect(); } catch { }
            Dispatcher.BeginInvoke(new Action(() => { _sys = res; RenderSys(); }));
        });
    }

    private void RenderSys()
    {
        sysPanel.Children.Clear();
        if (_sys == null || _sys.Count == 0)
        {
            txtSysLoading.Text = Loc.T("SysFail");
            txtSysLoading.Visibility = Visibility.Visible;
            return;
        }
        txtSysLoading.Visibility = Visibility.Collapsed;

        // в свёрнутом виде — только главное (по одной строке каждого вида)
        var seen = new HashSet<string>();
        var isMain = new Dictionary<SysItem, bool>();
        foreach (var it in _sys)
        {
            var bk = it.Key.Split('|')[0];
            isMain[it] = MainKeys.Contains(bk) && seen.Add(bk);
        }
        bool hasExtra = isMain.Values.Any(m => !m);
        btnSysMore.Visibility = hasExtra ? Visibility.Visible : Visibility.Collapsed;
        btnSysMore.Content = Loc.T(App.Cfg.SysExpanded ? "SysLess" : "SysMore");

        foreach (var it in _sys)
        {
            if (!App.Cfg.SysExpanded && hasExtra && !isMain[it]) continue;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock { Text = SystemInfoService.Label(it.Key), TextWrapping = TextWrapping.Wrap };
            l.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var v = new TextBlock { Text = it.Val(), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(v, 1);
            g.Children.Add(l);
            g.Children.Add(v);
            sysPanel.Children.Add(g);
        }
    }

    private void SysCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_sys == null) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine,
                _sys.Select(i => SystemInfoService.Label(i.Key) + ": " + i.Val())));
        }
        catch { }
    }

    private void SysRefresh_Click(object sender, RoutedEventArgs e) => LoadSys(true);

    // ---------- запуск ----------
    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        App.Cfg.Autostart = chkAuto.IsChecked == true;
        SettingsService.SetAutostart(App.Cfg.Autostart);
        Save();
    }
    private void Min_Click(object sender, RoutedEventArgs e) { App.Cfg.StartMinimized = chkMin.IsChecked == true; Save(); }
    private void AutoScan_Click(object sender, RoutedEventArgs e) { App.Cfg.AutoScan = chkAutoScan.IsChecked == true; Save(); }
    private void Confirm_Click(object sender, RoutedEventArgs e) { App.Cfg.ConfirmDelete = chkConfirm.IsChecked == true; Save(); }

    // ---------- сканирование (применяется по Enter, при потере фокуса и при закрытии окна) ----------
    private bool _resetting;

    private void CommitAll()
    {
        if (_loading || _resetting) return;
        if (double.TryParse(sMin.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) && mb >= 0)
            App.Cfg.MinMb = mb;
        sMin.Text = App.Cfg.MinMb.ToString(CultureInfo.InvariantCulture);

        if (int.TryParse(sDays.Text.Trim(), out var days) && days >= 0)
            App.Cfg.RecentDays = days;
        sDays.Text = App.Cfg.RecentDays.ToString(CultureInfo.InvariantCulture);

        if (int.TryParse(sDisk.Text.Trim(), out var dp)) App.Cfg.DiskAlertPercent = Math.Min(99, Math.Max(50, dp));
        sDisk.Text = App.Cfg.DiskAlertPercent.ToString(CultureInfo.InvariantCulture);

        App.Cfg.DefaultPath = sPath.Text.Trim();
        Save();
        RefreshMain();
    }

    private void Commit_Event(object sender, RoutedEventArgs e) => CommitAll();

    private void Num_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitAll(); e.Handled = true; }
    }

    private void SHidden_Click(object sender, RoutedEventArgs e)
    {
        App.Cfg.OnlyHidden = sHidden.IsChecked == true; Save(); RefreshMain();
    }

    private void SBrowse_Click(object sender, RoutedEventArgs e)
    {
        using var d = new System.Windows.Forms.FolderBrowserDialog();
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { sPath.Text = d.SelectedPath; CommitAll(); }
    }

    // ---------- трей и уведомления ----------
    private void UpdateTrayEnabled()
    {
        bool tray = chkShowTray.IsChecked == true;
        chkCloseTray.IsEnabled = tray;
        chkNotify.IsEnabled = tray;
        bool ntf = tray && chkNotify.IsChecked == true;
        chkNtfRam.IsEnabled = ntf;
        chkNtfDisk.IsEnabled = ntf;
        sDisk.IsEnabled = ntf && chkNtfDisk.IsChecked == true;
    }

    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var c = App.Cfg;
        c.ShowTray = chkShowTray.IsChecked == true;
        c.CloseToTray = chkCloseTray.IsChecked == true;
        c.Notifications = chkNotify.IsChecked == true;
        c.NotifyRam = chkNtfRam.IsChecked == true;
        c.NotifyDisk = chkNtfDisk.IsChecked == true;
        UpdateTrayEnabled();
        Save();
        TrayService.ApplyVisibility();
    }

    // ---------- исключения ----------
    private void RefreshExcl() => lstExcl.ItemsSource = ExclusionService.Snapshot();

    private void ExAddFolder_Click(object sender, RoutedEventArgs e)
    {
        using var d = new System.Windows.Forms.FolderBrowserDialog();
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK && ExclusionService.Add(d.SelectedPath))
        {
            Save();
            RefreshExcl();
        }
    }

    private void ExAddFile_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFileDialog { CheckFileExists = true, Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        foreach (var f in d.FileNames) ExclusionService.Add(f);
        Save();
        RefreshExcl();
    }

    private void ExRemove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in lstExcl.SelectedItems.Cast<string>().ToList()) ExclusionService.Remove(item);
        Save();
        RefreshExcl();
    }

    // ---------- о программе ----------
    private void Tg_Click(object sender, RoutedEventArgs e) => OpenUrl(AppInfo.TelegramUrl);

    private static void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
    }

    private void Shell_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.ShellMenu = chkShellMenu.IsChecked == true;
        Save();
        ShellIntegration.Apply();
    }

    private void Mica_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.Mica = chkMica.IsChecked == true;
        Save();
        ThemeService.Apply();
    }

    // ---------- снегопад ----------
    private void UpdateSnowUi()
    {
        var c = App.Cfg;
        snowPanel.IsEnabled = c.Snow;
        lblSnowInt.Text = c.SnowIntensity.ToString(CultureInfo.InvariantCulture);
        lblSnowWind.Text = c.SnowWind < 0 ? "← " + (-c.SnowWind) : c.SnowWind > 0 ? c.SnowWind + " →" : "0";
    }

    private void Snow_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.Snow = chkSnow.IsChecked == true;
        Save(); UpdateSnowUi();
        (Owner as MainWindow)?.ApplySnow();
    }

    private void SnowInt_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        App.Cfg.SnowIntensity = (int)sldSnowInt.Value;
        Save(); UpdateSnowUi();
        (Owner as MainWindow)?.ApplySnow();
    }

    private void SnowWind_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        App.Cfg.SnowWind = (int)sldSnowWind.Value;
        Save(); UpdateSnowUi();
        (Owner as MainWindow)?.ApplySnow();
    }

    private void Anim_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.Animations = chkAnim.IsChecked == true;
        Save();
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e) => new WhatsNewWindow { Owner = this }.ShowDialog();

    private string _updUrl = "";

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        txtUpdate.Visibility = Visibility.Visible;
        txtUpdate.Text = Loc.T("UpdChecking");
        btnUpdOpen.Visibility = Visibility.Collapsed;

        var r = await UpdateService.CheckAsync();
        switch (r.State)
        {
            case UpdateState.NotConfigured:
                txtUpdate.Text = Loc.T("UpdNotSet");
                _updUrl = AppInfo.TelegramUrl;
                btnUpdOpen.Visibility = Visibility.Visible;
                break;
            case UpdateState.UpToDate:
                txtUpdate.Text = Loc.F("UpdLatest", AppInfo.Version);
                break;
            case UpdateState.Available:
                txtUpdate.Text = Loc.F("UpdNew", r.Version);
                _updUrl = r.Url;
                btnUpdOpen.Visibility = string.IsNullOrWhiteSpace(r.Url) ? Visibility.Collapsed : Visibility.Visible;
                break;
            default:
                txtUpdate.Text = Loc.T("UpdFail");
                break;
        }
    }

    private void UpdOpen_Click(object sender, RoutedEventArgs e) => OpenUrl(_updUrl);

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Loc.T("ResetAsk"), "BigFiles",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _resetting = true;
        SettingsService.SetAutostart(false);
        SettingsService.Reset();
        App.Cfg = new Settings();
        Loc.SetLang(Loc.Detect());
        RamService.Reschedule();
        TrayService.ApplyVisibility();
        ThemeService.Apply();
        RefreshMain();
        Close();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
