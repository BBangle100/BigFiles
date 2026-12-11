using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Threading;

namespace BigFiles.Services;

/// <summary>Значок в трее, меню, уведомления Windows (автоочистка ОЗУ, заполненный диск).</summary>
public static class TrayService
{
    private static System.Windows.Forms.NotifyIcon _ni;
    private static DispatcherTimer _t;
    private static DateTime _lastDisk = DateTime.MinValue;
    private static readonly HashSet<string> DiskNotified = new HashSet<string>();

    public static void Init()
    {
        _ni = new System.Windows.Forms.NotifyIcon { Visible = App.Cfg.ShowTray, Text = "BigFiles" };
        try
        {
            var sri = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/BigFiles.ico"));
            using var st = sri.Stream;
            _ni.Icon = new System.Drawing.Icon(st, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch { _ni.Icon = System.Drawing.SystemIcons.Application; }

        _ni.DoubleClick += (s, e) => ShowMain();
        _ni.BalloonTipClicked += (s, e) => ShowMain();
        BuildMenu();
        Loc.Changed += BuildMenu;
        RamService.Cleaned += OnCleaned;

        _t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _t.Tick += (s, e) => Tick();
        _t.Start();
        Tick();
    }

    /// <summary>Вызывать после изменения настройки «Показывать значок в трее».</summary>
    public static void ApplyVisibility()
    {
        if (_ni != null) _ni.Visible = App.Cfg.ShowTray;
    }

    private static void BuildMenu()
    {
        if (_ni == null) return;
        var m = new System.Windows.Forms.ContextMenuStrip();
        m.Items.Add(Loc.T("TrayOpen"), null, (s, e) => ShowMain());
        m.Items.Add(Loc.T("TrayRam"), null, (s, e) => RamService.CleanAsync(false));
        m.Items.Add(Loc.T("TrayGame"), null, (s, e) => GameModeService.QuickToggle());
        m.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        m.Items.Add(Loc.T("TrayExit"), null, (s, e) => ExitApp());
        var old = _ni.ContextMenuStrip;
        _ni.ContextMenuStrip = m;
        old?.Dispose();
    }

    public static void ShowMain()
    {
        var w = System.Windows.Application.Current?.MainWindow;
        if (w == null) return;
        w.Show();
        if (w.WindowState == System.Windows.WindowState.Minimized) w.WindowState = System.Windows.WindowState.Normal;
        w.Activate();
        w.Topmost = true;
        w.Topmost = false;
    }

    public static void ExitApp()
    {
        App.Exiting = true;
        System.Windows.Application.Current?.Shutdown();
    }

    public static void Notify(string title, string text) => Show(title, text);

    /// <summary>Первый раз, когда окно спрятано в трей, объясняем, что программа продолжает работать.</summary>
    public static void HintIfNeeded()
    {
        if (App.Cfg.TrayHintShown) return;
        App.Cfg.TrayHintShown = true;
        SettingsService.Save(App.Cfg);
        Show(Loc.T("TrayHiddenTitle"), Loc.T("TrayHiddenText"), true);
    }

    private static void Show(string title, string text, bool force = false)
    {
        try
        {
            if (_ni == null || !_ni.Visible) return;
            if (!force && !App.Cfg.Notifications) return;
            _ni.ShowBalloonTip(6000, title, text, System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    private static void OnCleaned(RamResult r)
    {
        if (!r.Auto || !App.Cfg.NotifyRam) return;
        Show(Loc.T("NtfRamTitle"), Loc.F("NtfRamText",
            Math.Round(r.FreedBytes / 1048576.0).ToString("N0", CultureInfo.CurrentCulture), r.BeforePercent, r.AfterPercent));
    }

    private static void Tick()
    {
        try
        {
            if (_ni != null) _ni.Text = Loc.F("TrayTipRam", RamService.GetInfo().Percent);
        }
        catch { }

        if ((DateTime.Now - _lastDisk).TotalMinutes >= 5)
        {
            _lastDisk = DateTime.Now;
            CheckDisks();
        }
    }

    private static void CheckDisks()
    {
        if (!App.Cfg.NotifyDisk) return;
        int limit = App.Cfg.DiskAlertPercent;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0) continue;
                double used = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
                var key = d.Name;
                if (used >= limit)
                {
                    if (DiskNotified.Add(key))
                    {
                        double gb = d.AvailableFreeSpace / 1073741824.0;
                        Show(Loc.F("NtfDiskTitle", key.TrimEnd('\\')),
                             Loc.F("NtfDiskText", (int)Math.Round(used),
                                   gb.ToString("0.0", CultureInfo.CurrentCulture) + " " + Loc.T("UnitGB")));
                    }
                }
                else if (used < limit - 2) DiskNotified.Remove(key);   // снова можно предупредить
            }
            catch { }
        }
    }

    public static void Dispose()
    {
        try
        {
            _t?.Stop();
            if (_ni != null) { _ni.Visible = false; _ni.Dispose(); _ni = null; }
        }
        catch { }
    }
}
