using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BigFiles.Models;
using BigFiles.Services;

namespace BigFiles;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<FileRow> _rows = new ObservableCollection<FileRow>();
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
    private BigScanner _scanner;

    private readonly bool _startHidden;

    public MainWindow(bool startMinimized)
    {
        InitializeComponent();
        _startHidden = startMinimized;

        grid.ItemsSource = _rows;
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.SortDescriptions.Add(new SortDescription(nameof(FileRow.SizeBytes), ListSortDirection.Descending));
        _view.Filter = o =>
        {
            var r = (FileRow)o;
            bool levelOk = (r.Level == "Green" && chkG.IsChecked == true)
                        || (r.Level == "Yellow" && chkY.IsChecked == true)
                        || (r.Level == "Red" && chkR.IsChecked == true);
            if (!levelOk) return false;
            var q = txtSearch.Text.Trim();
            return q.Length == 0
                || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Path.Contains(q, StringComparison.OrdinalIgnoreCase);
        };

        _timer.Tick += Timer_Tick;
        Loc.Changed += RefreshTexts;
        BuildDrives();
        ApplyCfg();
        bannerAdmin.Visibility = IsAdmin() ? Visibility.Collapsed : Visibility.Visible;
        if (startMinimized) WindowState = WindowState.Minimized;
        UpdateSummary();

        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        ContentRendered += (s, e) =>
        {
            if (App.Cfg.AutoScan && _scanner == null) StartScan();
            // после обновления один раз показываем, что нового
            if (!_startHidden && App.Cfg.LastSeenVersion != AppInfo.Version)
            {
                App.Cfg.LastSeenVersion = AppInfo.Version;
                SettingsService.Save(App.Cfg);
                new WhatsNewWindow { Owner = this }.ShowDialog();
            }
        };
    }

    /// <summary>Подтянуть значения из настроек (вызывается и из окна настроек).</summary>
    public void ApplyCfg()
    {
        txtMin.Text = App.Cfg.MinMb.ToString(CultureInfo.InvariantCulture);
        chkHidden.IsChecked = App.Cfg.OnlyHidden;
        var dp = App.Cfg.DefaultPath ?? "";
        txtPath.Text = Directory.Exists(dp) ? dp : Path.GetPathRoot(Environment.SystemDirectory);
        ApplySnow();
    }

    /// <summary>Снегопад на фоне: включение, интенсивность, ветер.</summary>
    public void ApplySnow() => snow.Configure(App.Cfg.Snow, App.Cfg.SnowIntensity, App.Cfg.SnowWind);

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void BuildDrives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
            var name = d.Name;
            var b = new Button
            {
                Content = name.TrimEnd('\\'),
                Style = (Style)FindResource("Btn"),
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(10, 7, 10, 7)
            };
            b.Click += (s, e) => txtPath.Text = name;
            drives.Children.Add(b);
        }
    }

    // ---------- форматирование ----------
    private static string FormatSize(long b) => b >= 1L << 30
        ? string.Format(CultureInfo.CurrentCulture, "{0:N2} {1}", b / (double)(1L << 30), Loc.T("UnitGB"))
        : string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", b / (double)(1L << 20), Loc.T("UnitMB"));

    private bool _stopped;   // пользователь нажал «Стоп» — результаты выбрасываем

    private static string Ago(DateTime d)
    {
        int days = (int)Math.Floor((DateTime.Now - d).TotalDays);
        if (days < 1) return Loc.T("AgoToday");
        if (days < 31) return Loc.F("AgoDays", days);
        if (days < 365) return Loc.F("AgoMonths", days / 30);
        return Loc.F("AgoYears", days / 365);
    }

    private void UpdateSummary()
    {
        long total = 0, safe = 0;
        int g = 0, y = 0, red = 0;
        foreach (var r in _rows)
        {
            total += r.SizeBytes;
            if (r.Level == "Green") { safe += r.SizeBytes; g++; }
            else if (r.Level == "Yellow") y++;
            else red++;
        }
        chkG.Content = Loc.F("FilterGN", g);
        chkY.Content = Loc.F("FilterYN", y);
        chkR.Content = Loc.F("FilterRN", red);
        txtSummary.Text = Loc.F("Summary", _rows.Count, FormatSize(total), FormatSize(safe));
    }

    // ---------- сканирование ----------
    private void StartScan()
    {
        var root = txtPath.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(Loc.T("NoFolder"), "BigFiles", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!double.TryParse(txtMin.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) || mb < 0) mb = 100;

        _stopped = false;
        _rows.Clear();
        RiskClassifier.ClearCache();
        UpdateSummary();
        _scanner = new BigScanner();
        _scanner.Run(root, (long)(mb * 1024 * 1024), chkHidden.IsChecked == true, ExclusionService.Snapshot());
        btnScan.IsEnabled = false;
        btnStop.IsEnabled = true;
        btnPause.IsEnabled = true;
        btnPause.Content = Loc.T("Pause");
        _timer.Start();
    }

    private void Timer_Tick(object sender, EventArgs e)
    {
        var sc = _scanner;
        if (sc == null) return;

        if (_stopped)
        {
            // «Стоп»: всё найденное выбрасываем и ждём, пока обход реально завершится
            while (sc.Results.TryDequeue(out _)) { }
            if (sc.Done)
            {
                _timer.Stop();
                _rows.Clear();
                btnScan.IsEnabled = true;
                btnStop.IsEnabled = false;
                btnPause.IsEnabled = false;
                btnPause.Content = Loc.T("Pause");
                UpdateSummary();
                txtDetail.Text = Loc.T("ScanStopped");
                _scanner = null;
                _stopped = false;
            }
            return;
        }

        int n = 0;
        while (n < 300 && sc.Results.TryDequeue(out var f)) { n++; AddRow(f); }
        if (n > 0) UpdateSummary();

        if (sc.Done && sc.Results.IsEmpty)
        {
            _timer.Stop();
            btnScan.IsEnabled = true;
            btnStop.IsEnabled = false;
            btnPause.IsEnabled = false;
            btnPause.Content = Loc.T("Pause");
            UpdateSummary();
            txtDetail.Text = Loc.F("ScanDone", sc.Scanned);
            _scanner = null;
        }
        else
        {
            var cur = sc.Current ?? "";
            if (cur.Length > 90) cur = "…" + cur.Substring(cur.Length - 90);
            txtDetail.Text = (sc.Paused ? Loc.T("ScanPaused") : Loc.T("Scanning")) + cur + Loc.F("ScanChecked", sc.Scanned);
        }
    }

    private void AddRow(FoundFile f) => _rows.Add(BuildRow(f));

    private FileRow BuildRow(FoundFile f)
    {
        var (level, key) = RiskClassifier.ClassifyKey(f.Path);
        string shortR = Loc.T("S_" + key);
        string longR = Loc.T("R_" + key);

        double idle = (DateTime.Now - f.Used).TotalDays;
        if (idle < App.Cfg.RecentDays)
        {
            shortR += Loc.T("RecentWarn");
            longR += Loc.T("RecentWarnLong");
        }
        else if (level != "Red" && idle >= 180)
            shortR += Loc.F("ShortOld", Ago(f.Used).Replace(" назад", "").Replace(" ago", ""));

        return new FileRow
        {
            Path = f.Path,
            Name = Path.GetFileName(f.Path),
            Folder = Path.GetDirectoryName(f.Path) ?? "",
            SizeBytes = f.Size,
            SizeText = FormatSize(f.Size),
            UsedTicks = f.Used.Ticks,
            UsedText = Ago(f.Used),
            Level = level,
            LevelRank = level == "Green" ? 0 : level == "Yellow" ? 1 : 2,
            StatusText = level == "Green" ? Loc.T("StatusG") : level == "Yellow" ? Loc.T("StatusY") : Loc.T("StatusR"),
            Reason = shortR,
            ReasonLong = longR
        };
    }

    /// <summary>Смена языка: обновить тексты, которые выставляются из кода, и перевести строки таблицы.</summary>
    private void RefreshTexts()
    {
        if (_rows.Count > 0)
        {
            var old = _rows.ToList();
            _rows.Clear();
            foreach (var r in old)
                _rows.Add(BuildRow(new FoundFile { Path = r.Path, Size = r.SizeBytes, Used = new DateTime(r.UsedTicks) }));
        }
        UpdateSummary();
        if (_scanner == null) txtDetail.Text = Loc.T("DetailHint");
        btnPause.Content = _scanner != null && _scanner.Paused ? Loc.T("Resume") : Loc.T("Pause");
    }

    private void Scan_Click(object sender, RoutedEventArgs e) => StartScan();
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_scanner == null) return;
        _stopped = true;
        _scanner.Stop();
        _rows.Clear();            // список очищается сразу
        UpdateSummary();
        btnStop.IsEnabled = false;
        btnPause.IsEnabled = false;
        txtDetail.Text = Loc.T("ScanStopped");
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_scanner == null) return;
        if (_scanner.Paused) { _scanner.Resume(); btnPause.Content = Loc.T("Pause"); }
        else { _scanner.Pause(); btnPause.Content = Loc.T("Resume"); }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_view != null) _view.Refresh();
    }

    // ---------- копирование и контекстное меню ----------
    private void Grid_RightClick(object sender, MouseButtonEventArgs e)
    {
        // правый клик выделяет строку под курсором
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow)
            dep = dep is Visual ? VisualTreeHelper.GetParent(dep) : LogicalTreeHelper.GetParent(dep);
        if (dep is DataGridRow row && !row.IsSelected) { grid.UnselectAll(); row.IsSelected = true; }
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e) =>
        CopyToClipboard(r => r.Path, Loc.T("PathCopied"), Loc.T("PathsCopied"));

    private void CopyName_Click(object sender, RoutedEventArgs e) =>
        CopyToClipboard(r => r.Name, Loc.T("NameCopied"), Loc.T("NamesCopied"));

    private void CopyToClipboard(Func<FileRow, string> pick, string one, string manyPrefix)
    {
        var sel = grid.SelectedItems.Cast<FileRow>().ToList();
        if (sel.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, sel.Select(pick)));
            txtDetail.Text = sel.Count == 1 ? one : string.Format(manyPrefix, sel.Count);
        }
        catch { txtDetail.Text = Loc.T("ClipBusy"); }
    }
    private void Filter_Click(object sender, RoutedEventArgs e) => _view.Refresh();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var d = new System.Windows.Forms.FolderBrowserDialog();
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtPath.Text = d.SelectedPath;
    }

    private void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = true, Verb = "runas", Arguments = "--elevated" });
            App.Exiting = true;
            Application.Current.Shutdown();
        }
        catch { /* пользователь отказал в UAC */ }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        new SettingsWindow { Owner = this }.ShowDialog();
    }

    /// <summary>Крестик прячет окно в трей (если включено), а программа продолжает работать.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.Exiting && App.Cfg.ShowTray && App.Cfg.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            TrayService.HintIfNeeded();
            return;
        }
        base.OnClosing(e);
    }

    // ---------- исключения ----------
    private void ExclFile_Click(object sender, RoutedEventArgs e) => AddExclusions(false);
    private void ExclFolder_Click(object sender, RoutedEventArgs e) => AddExclusions(true);

    private void AddExclusions(bool folder)
    {
        var sel = grid.SelectedItems.Cast<FileRow>().ToList();
        if (sel.Count == 0) return;
        var added = new List<string>();
        foreach (var r in sel)
        {
            var path = folder ? r.Folder : r.Path;
            if (ExclusionService.Add(path)) added.Add(path);
        }
        SettingsService.Save(App.Cfg);
        foreach (var r in _rows.Where(x => ExclusionService.IsExcluded(x.Path)).ToList()) _rows.Remove(r);
        UpdateSummary();
        txtDetail.Text = Loc.F("ExcludedMsg", added.Count == 1 ? added[0] : added.Count.ToString());
    }

    private void Journal_Click(object sender, RoutedEventArgs e)
    {
        new StatsWindow { Owner = this }.ShowDialog();
    }

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        new ToolsWindow { Owner = this }.ShowDialog();
    }

    // ---------- выбор файла ----------
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var sel = grid.SelectedItems.Cast<FileRow>().ToList();
        if (sel.Count == 1)
        {
            var r = sel[0];
            string ls = "";
            if (r.Level != "Red")
            {
                var lk = LockService.GetLockers(r.Path);
                ls = lk.Count > 0
                    ? Loc.F("InUse", string.Join(", ", lk.Select(x => x.Name)))
                    : Loc.T("NotInUse");
            }
            txtDetail.Text = r.Path + "  (" + r.SizeText + ")\n" + r.ReasonLong + ls;
        }
        else if (sel.Count > 1)
        {
            txtDetail.Text = Loc.F("SelMany", sel.Count, FormatSize(sel.Sum(x => x.SizeBytes)));
        }
        else if (_scanner == null)
        {
            // ничего не выбрано (например, после удаления) — убираем старые подробности и предупреждения
            txtDetail.Text = Loc.T("DetailHint");
        }
        btnShow.IsEnabled = sel.Count == 1;
        btnCopy.IsEnabled = sel.Count >= 1;
        btnDelete.IsEnabled = sel.Any(x => x.Level != "Red");
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is FileRow r)
            Process.Start("explorer.exe", "/select,\"" + r.Path + "\"");
    }

    // ---------- умное удаление ----------
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var ok = grid.SelectedItems.Cast<FileRow>().Where(r => r.Level != "Red").ToList();
        if (ok.Count == 0) return;

        int yellow = ok.Count(r => r.Level == "Yellow");
        long total = ok.Sum(r => r.SizeBytes);
        string msg = Loc.F("DelConfirm", ok.Count, FormatSize(total));
        if (yellow > 0) msg += Loc.F("DelYellow", yellow);
        msg += Loc.T("DelBig");
        if ((yellow > 0 || App.Cfg.ConfirmDelete) &&
            MessageBox.Show(msg, Loc.T("DelTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        // 1. кто держит файлы — спрашиваем один раз про все программы сразу
        var locks = new Dictionary<int, string>();
        foreach (var r in ok)
            foreach (var l in LockService.GetLockers(r.Path)) locks[l.Pid] = l.Name;

        if (locks.Count > 0)
        {
            string list = string.Join("\n", locks.OrderBy(k => k.Value).Select(k => " • " + k.Value + " (PID " + k.Key + ")"));
            var ans = MessageBox.Show(Loc.F("LockedMsg", list),
                Loc.T("LockedTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (ans == MessageBoxResult.Cancel) return;
            if (ans == MessageBoxResult.Yes)
            {
                var prot = new List<string>();
                foreach (var k in locks) if (LockService.Kill(k.Key) == "protected") prot.Add(k.Value);
                Thread.Sleep(700);
                if (prot.Count > 0)
                    MessageBox.Show(Loc.F("ProtMsg", string.Join(", ", prot)), Loc.T("ProtTitle"));
            }
        }

        // 2. удаление
        var failed = new List<FileRow>();
        long delBytes = 0;
        int delCount = 0;
        foreach (var r in ok)
        {
            if (LockService.TryRecycle(r.Path)) { _rows.Remove(r); delBytes += r.SizeBytes; delCount++; }
            else failed.Add(r);
        }
        StatsService.Add("file", delBytes, delCount);
        UpdateSummary();

        // 3. не получилось — удалить при следующей перезагрузке
        if (failed.Count > 0)
        {
            string names = string.Join("\n", failed.Take(8).Select(r => " • " + r.Name));
            var q = MessageBox.Show(Loc.F("FailMsg", failed.Count, names),
                Loc.T("FailTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (q == MessageBoxResult.Yes)
            {
                int n = failed.Count(r => LockService.ScheduleDelete(r.Path));
                MessageBox.Show(n == failed.Count
                    ? Loc.T("RebootOk")
                    : Loc.F("RebootPart", n, failed.Count),
                    "BigFiles");
            }
        }
    }
}
