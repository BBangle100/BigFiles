using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BigFiles.Services;

namespace BigFiles;

public partial class GameModeWindow : Window
{
    private readonly Dictionary<CheckBox, int> _boxes = new Dictionary<CheckBox, int>();
    private bool _loading = true;
    private bool _busy;

    public GameModeWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        chkRam.IsChecked = App.Cfg.GameRam;
        chkPlan.IsChecked = App.Cfg.GamePlan;
        _loading = false;

        Loc.Changed += UpdateUi;
        GameModeService.Changed += UpdateUi;
        Closed += (s, e) => { Loc.Changed -= UpdateUi; GameModeService.Changed -= UpdateUi; };
        UpdateUi();
        ContentRendered += async (s, e) => await LoadAppsAsync();
    }

    private void UpdateUi()
    {
        bool on = GameModeService.IsOn;
        btnToggle.Content = Loc.T(on ? "GmOff" : "GmOn");
        txtStatus.Text = on
            ? Loc.F("GmStatusOn", new DateTime(App.Cfg.GameSince).ToString("HH:mm", CultureInfo.CurrentCulture))
            : Loc.T("GmStatusOff");
        btnToggle.IsEnabled = !_busy;
    }

    private async Task LoadAppsAsync()
    {
        apps.Children.Clear();
        _boxes.Clear();
        var list = await Task.Run(() => GameModeService.ListApps());
        foreach (var a in list)
        {
            var cb = new CheckBox { Margin = new Thickness(0, 0, 0, 6) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold });
            var t = a.Title.Length > 40 ? a.Title.Substring(0, 40) + "…" : a.Title;
            var mut = new TextBlock { Text = "   " + t + "   ·   " + SizeFmt.Format(a.MemBytes) };
            mut.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            sp.Children.Add(mut);
            cb.Content = sp;
            apps.Children.Add(cb);
            _boxes[cb] = a.Pid;
        }
        txtNoApps.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Opt_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Cfg.GameRam = chkRam.IsChecked == true;
        App.Cfg.GamePlan = chkPlan.IsChecked == true;
        SettingsService.Save(App.Cfg);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAppsAsync();

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        btnToggle.IsEnabled = false;
        txtResult.Text = Loc.T("GmWorking");
        try
        {
            if (GameModeService.IsOn)
            {
                await Task.Run(() => GameModeService.Disable());
                txtResult.Text = "";
            }
            else
            {
                bool ram = chkRam.IsChecked == true, plan = chkPlan.IsChecked == true;
                var pids = _boxes.Where(kv => kv.Key.IsChecked == true).Select(kv => kv.Value).ToList();
                var r = await Task.Run(() => GameModeService.Enable(ram, plan, pids));
                string tail = r.PlanTried ? Loc.T(r.PlanOk ? "GmPlanOk" : "GmPlanFail") : (ram ? Loc.T("GmRamOnly") : "");
                txtResult.Text = Loc.F("GmResult", r.Closed, tail);
                await LoadAppsAsync();
            }
        }
        catch { txtResult.Text = ""; }
        _busy = false;
        UpdateUi();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
