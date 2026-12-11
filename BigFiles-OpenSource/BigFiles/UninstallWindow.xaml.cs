using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BigFiles.Services;

namespace BigFiles;

public partial class UninstallWindow : Window
{
    private readonly string _input;
    private ProgramInfo _p;
    private List<Leftover> _items = new List<Leftover>();
    private readonly Dictionary<Leftover, CheckBox> _cbs = new Dictionary<Leftover, CheckBox>();
    private bool _busy;

    public UninstallWindow(string path)
    {
        InitializeComponent();
        _input = path;
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        Loaded += async (s, e) => await Init();
    }

    private static string Fmt(long b)
    {
        if (b >= 1L << 30) return string.Format(CultureInfo.CurrentCulture, "{0:N2} {1}", b / (double)(1L << 30), Loc.T("UnitGB"));
        if (b >= 1L << 20) return string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", b / (double)(1L << 20), Loc.T("UnitMB"));
        return string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", b / 1024.0, Loc.T("UnitKB"));
    }

    private void ShowError(string text)
    {
        top.Visibility = Visibility.Collapsed;
        list.Children.Clear();
        txtError.Text = text;
        txtError.Visibility = Visibility.Visible;
        btnDelete.IsEnabled = false;
        btnRescan.IsEnabled = false;
        txtSummary.Text = "";
    }

    // ---------- запуск ----------
    private async Task Init()
    {
        var exe = UninstallService.ResolveExe(_input, out var err);
        if (exe == null) { ShowError(err); return; }
        var chk = UninstallService.Check(exe);
        if (chk != null) { ShowError(chk); return; }

        txtSummary.Text = Loc.T("UnScanning");
        _p = await Task.Run(() => UninstallService.Identify(exe));
        FillHeader();
        UpdateStep1();
        adminBanner.Visibility = RamService.IsAdmin() ? Visibility.Collapsed : Visibility.Visible;
        await Rescan();
    }

    private void FillHeader()
    {
        txtName.Text = _p.Name;
        var meta = new List<string>();
        if (_p.Company.Length > 0) meta.Add(Loc.F("UnInfoCompany", _p.Company));
        if (_p.Version.Length > 0) meta.Add(Loc.F("UnInfoVersion", _p.Version));
        txtMeta.Text = string.Join("   ·   ", meta);
        txtPath.Text = Loc.F("UnInfoPath", _p.ExePath);
        try
        {
            using var ic = System.Drawing.Icon.ExtractAssociatedIcon(_p.ExePath);
            if (ic != null)
                imgIcon.Source = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch { }
    }

    private void UpdateStep1()
    {
        bool has = _p.Entry != null;
        txtStep1.Text = Loc.T(has ? "UnHasUninst" : "UnNoUninst");
        btnUninst.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        RefreshRunning();
    }

    private void RefreshRunning()
    {
        var procs = UninstallService.RunningProcesses(_p.ExePath);
        if (procs.Count == 0) { runRow.Visibility = Visibility.Collapsed; return; }
        txtRun.Text = Loc.F("UnRunning", string.Join(", ", procs.Select(x => x.ProcessName).Distinct()));
        runRow.Visibility = Visibility.Visible;
        foreach (var x in procs) x.Dispose();
    }

    private bool KillRunning()
    {
        foreach (var pr in UninstallService.RunningProcesses(_p.ExePath))
        {
            try { pr.Kill(true); pr.WaitForExit(3000); } catch { }
            pr.Dispose();
        }
        RefreshRunning();
        return runRow.Visibility != Visibility.Visible;
    }

    private void Kill_Click(object sender, RoutedEventArgs e) => KillRunning();

    private async void RunUninst_Click(object sender, RoutedEventArgs e)
    {
        if (_p?.Entry == null) return;
        btnUninst.IsEnabled = false;
        txtStep1.Text = Loc.T("UnWaiting");
        var cmd = _p.Entry.UninstallString;
        await Task.Run(() =>
        {
            try
            {
                using var pr = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"") { UseShellExecute = false, CreateNoWindow = true });
                pr?.WaitForExit();
            }
            catch { }
        });
        btnUninst.IsEnabled = true;
        RefreshRunning();
        await Rescan();
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--uninstall \"" + _input + "\""
            });
            Close();
        }
        catch { /* UAC отклонён */ }
    }

    // ---------- следы ----------
    private async void Rescan_Click(object sender, RoutedEventArgs e) => await Rescan();

    private async Task Rescan()
    {
        if (_p == null || _busy) return;
        _busy = true;
        btnDelete.IsEnabled = false;
        btnRescan.IsEnabled = false;
        txtSummary.Text = Loc.T("UnScanning");
        list.Children.Clear();

        _items = await Task.Run(() => UninstallService.Scan(_p));

        _busy = false;
        btnRescan.IsEnabled = true;
        Render();
    }

    private void Render()
    {
        list.Children.Clear();
        _cbs.Clear();
        bool admin = RamService.IsAdmin();

        if (_items.Count == 0)
        {
            txtSummary.Text = Loc.T("UnNothing");
            btnDelete.IsEnabled = false;
            return;
        }

        var cats = new (LCat cat, string key)[]
        {
            (LCat.Program, "UnCatProgram"), (LCat.Shortcuts, "UnCatShortcuts"), (LCat.Data, "UnCatData"),
            (LCat.Registry, "UnCatRegistry"), (LCat.Tasks, "UnCatTasks"),
        };

        foreach (var (cat, key) in cats)
        {
            var group = _items.Where(i => i.Cat == cat).ToList();
            if (group.Count == 0) continue;

            var head = new TextBlock { Text = Loc.T(key).ToUpperInvariant(), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(4, 6, 0, 6) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            list.Children.Add(head);

            var card = new Border { Style = (Style)FindResource("Card") };
            var sp = new StackPanel();
            foreach (var it in group)
            {
                var row = new StackPanel();
                row.Children.Add(new TextBlock { Text = Describe(it), TextWrapping = TextWrapping.Wrap });

                var tags = new List<string>();
                if (!it.High) tags.Add(Loc.T("UnTagMaybe"));
                if (it.NeedsAdmin && !admin) tags.Add(Loc.T("UnTagAdmin"));
                if (tags.Count > 0)
                {
                    var tg = new TextBlock { Text = string.Join("  ·  ", tags), FontSize = 11, TextWrapping = TextWrapping.Wrap };
                    tg.SetResourceReference(TextBlock.ForegroundProperty, "YellowBrush");
                    row.Children.Add(tg);
                }

                var cb = new CheckBox
                {
                    Content = row,
                    Margin = new Thickness(0, 0, 0, 8),
                    IsChecked = it.High && !(it.NeedsAdmin && !admin)
                };
                cb.Click += (s, e) => UpdateSummary();
                _cbs[it] = cb;
                sp.Children.Add(cb);
            }
            card.Child = sp;
            list.Children.Add(card);
        }
        UpdateSummary();
    }

    private static string Describe(Leftover it)
    {
        switch (it.Kind)
        {
            case LKind.Folder:
            case LKind.File:
            case LKind.Shortcut:
                return it.Path + (it.Size > 0 ? "   (" + Fmt(it.Size) + ")" : "");
            case LKind.RegKey: return Loc.T("UnKRegKey") + ": " + it.Path;
            case LKind.RegValue: return Loc.T("UnKRegVal") + ": " + it.ValueName + "  →  " + it.ValueData;
            case LKind.Task: return Loc.T("UnKTask") + ": " + it.Path;
            default: return it.Path;
        }
    }

    private List<Leftover> Selected() => _cbs.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();

    private void UpdateSummary()
    {
        var sel = Selected();
        txtSummary.Text = Loc.F("UnSummary", _items.Count, sel.Count, Fmt(sel.Sum(i => i.Size)));
        btnDelete.IsEnabled = sel.Count > 0 && !_busy;
    }

    // ---------- удаление ----------
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0 || _busy) return;

        if (UninstallService.RunningProcesses(_p.ExePath).Count > 0)
        {
            if (MessageBox.Show(Loc.T("UnConfirmRunning"), "BigFiles", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!KillRunning()) return;
        }

        var backup = UninstallService.BackupDir(_p);
        if (MessageBox.Show(Loc.F("UnConfirm", sel.Count, backup), Loc.T("DelTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        _busy = true;
        btnDelete.IsEnabled = false;
        btnRescan.IsEnabled = false;

        // сначала файлы и значения, потом задачи, папки (самые глубокие первыми), в конце разделы реестра
        int Order(Leftover l) => l.Kind switch
        {
            LKind.Shortcut => 0, LKind.File => 0, LKind.RegValue => 1, LKind.Task => 2, LKind.Folder => 3, _ => 4
        };
        var order = sel.OrderBy(Order).ThenByDescending(i => i.Path.Length).ToList();

        int ok = 0, fail = 0;
        long okBytes = 0;
        foreach (var it in order)
        {
            txtSummary.Text = it.Path;
            await Dispatcher.Yield(DispatcherPriority.Background);
            var r = UninstallService.Delete(it, backup);
            if (r == null) { ok++; okBytes += it.Size; } else fail++;
        }
        if (ok > 0) StatsService.Add("uninstall", okBytes, ok);

        _busy = false;
        await Rescan();
        txtSummary.Text = Loc.F("UnResult", ok, fail) + (fail > 0 ? Loc.T("UnFailNote") : "") + "   " + txtSummary.Text;
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
