using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BigFiles.Services;

namespace BigFiles;

public partial class RamWindow : Window
{
    private readonly DispatcherTimer _t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    private bool _loading = true;
    private int _percent;

    public RamWindow()
    {
        InitializeComponent();
        var c = App.Cfg;
        chkPct.IsChecked = c.RamAutoPercent;
        txtPct.Text = c.RamPercent.ToString(CultureInfo.InvariantCulture);
        chkInt.IsChecked = c.RamAutoInterval;
        txtInt.Text = c.RamIntervalMin.ToString(CultureInfo.InvariantCulture);
        txtAdmin.Visibility = RamService.IsAdmin() ? Visibility.Collapsed : Visibility.Visible;

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        RamService.Cleaned += OnCleaned;
        _t.Tick += (s, e) => Refresh();
        _t.Start();
        Closed += (s, e) =>
        {
            _t.Stop();
            RamService.Cleaned -= OnCleaned;
            CommitAll();
        };

        _loading = false;
        Refresh();
        ShowLast();
    }

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.CurrentCulture);

    private void Refresh()
    {
        var i = RamService.GetInfo();
        _percent = i.Percent;
        txtPercent.Text = i.Percent + "%";
        txtUsage.Text = Loc.F("RamUsage", Gb(i.Used), Gb(i.Total), Gb(i.Avail));
        UpdateBar();

        var next = RamService.UntilNextInterval;
        if (next.HasValue)
        {
            var ts = next.Value < TimeSpan.Zero ? TimeSpan.Zero : next.Value;
            txtNext.Text = Loc.F("RamNext", $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}");
            txtNext.Visibility = Visibility.Visible;
        }
        else txtNext.Visibility = Visibility.Collapsed;

        btnClean.IsEnabled = !RamService.IsBusy;
        if (RamService.IsBusy) txtStatus.Text = Loc.T("RamCleaning");
    }

    private void UpdateBar()
    {
        double w = bar.ActualWidth;
        barFill.Width = Math.Max(0, w * _percent / 100.0);
        var key = _percent >= 90 ? "RedBrush" : _percent >= 80 ? "YellowBrush" : "AccentBrush";
        barFill.SetResourceReference(Border.BackgroundProperty, key);
    }

    private void Bar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateBar();

    private void ShowLast()
    {
        var r = RamService.LastResult;
        if (r == null) { txtStatus.Text = Loc.T("RamNever"); return; }
        txtStatus.Text = Loc.F(r.Auto ? "RamDoneAuto" : "RamDoneManual",
            r.Time.ToString("T", CultureInfo.CurrentCulture),
            Math.Round(r.FreedBytes / 1048576.0).ToString("N0", CultureInfo.CurrentCulture),
            r.BeforePercent, r.AfterPercent);
    }

    private void OnCleaned(RamResult r)
    {
        Refresh();
        ShowLast();
    }

    private void Clean_Click(object sender, RoutedEventArgs e)
    {
        btnClean.IsEnabled = false;
        txtStatus.Text = Loc.T("RamCleaning");
        RamService.CleanAsync(false);
    }

    // ---------- автоочистка ----------
    private void CommitAll()
    {
        if (_loading) return;
        if (int.TryParse(txtPct.Text.Trim(), out var p)) App.Cfg.RamPercent = Math.Min(99, Math.Max(30, p));
        if (int.TryParse(txtInt.Text.Trim(), out var m)) App.Cfg.RamIntervalMin = Math.Min(1440, Math.Max(1, m));
        txtPct.Text = App.Cfg.RamPercent.ToString(CultureInfo.InvariantCulture);
        txtInt.Text = App.Cfg.RamIntervalMin.ToString(CultureInfo.InvariantCulture);
        App.Cfg.RamAutoPercent = chkPct.IsChecked == true;
        App.Cfg.RamAutoInterval = chkInt.IsChecked == true;
        SettingsService.Save(App.Cfg);
        RamService.Reschedule();
        Refresh();
    }

    private void Auto_Click(object sender, RoutedEventArgs e) => CommitAll();
    private void Commit_Event(object sender, RoutedEventArgs e) => CommitAll();

    private void Num_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CommitAll(); e.Handled = true; }
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        txtInt.Text = (string)((Button)sender).Tag;
        chkInt.IsChecked = true;
        CommitAll();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
