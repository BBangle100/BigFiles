using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BigFiles.Services;

namespace BigFiles;

public partial class DuplicatesWindow : Window
{
    private sealed class DupFile
    {
        public string Path;
        public long Size;
        public DateTime Modified;
        public CheckBox Cb;
    }

    private sealed class DupGroup
    {
        public long Size;
        public List<DupFile> Files = new List<DupFile>();
        public long Wasted => Size * (Files.Count - 1);
    }

    private List<DupGroup> _groups = new List<DupGroup>();
    private CancellationTokenSource _cts;
    private readonly DispatcherTimer _t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

    private volatile string _cur = "";
    private volatile int _phase;
    private int _scanned, _hashDone, _hashTotal;

    public DuplicatesWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        txtFolder.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _t.Tick += (s, e) => UpdateStatus();
        Closing += (s, e) => { _cts?.Cancel(); _t.Stop(); };
    }

    // ---------- вспомогательное ----------
    private static string Fmt(long b)
    {
        if (b >= 1L << 30) return string.Format(CultureInfo.CurrentCulture, "{0:N2} {1}", b / (double)(1L << 30), Loc.T("UnitGB"));
        if (b >= 1L << 20) return string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", b / (double)(1L << 20), Loc.T("UnitMB"));
        return string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", b / 1024.0, Loc.T("UnitKB"));
    }

    private static bool SkipDir(string dir)
    {
        var name = System.IO.Path.GetFileName(dir.TrimEnd('\\'));
        if (name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var sys in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            if (string.IsNullOrEmpty(sys)) continue;
            if (dir.Equals(sys, StringComparison.OrdinalIgnoreCase) ||
                dir.StartsWith(sys + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string Hash(string path, long limit, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        var buf = new byte[1 << 20];
        long remaining = limit < 0 ? long.MaxValue : limit;
        int n;
        while (remaining > 0 && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, remaining))) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buf, 0, n, null, 0);
            remaining -= n;
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash);
    }

    // ---------- поиск ----------
    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = txtFolder.Text };
        if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtFolder.Text = d.SelectedPath;
    }

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) { _cts.Cancel(); return; }       // кнопка работает как «Стоп»

        var root = txtFolder.Text.Trim();
        if (!Directory.Exists(root)) { txtStatus.Text = Loc.T("DupBadFolder"); return; }
        if (!double.TryParse(txtMin.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) || mb < 0) mb = 1;
        long min = (long)(mb * 1024 * 1024);

        _groups.Clear();
        list.Children.Clear();
        txtSummary.Text = "";
        btnAuto.IsEnabled = btnClear.IsEnabled = btnDelete.IsEnabled = false;
        _scanned = _hashDone = _hashTotal = 0;
        _phase = 1;
        _cts = new CancellationTokenSource();
        var cts = _cts;
        btnSearch.Content = Loc.T("BtnStop");
        _t.Start();

        Task.Run(() =>
        {
            List<DupGroup> res = null;
            try { res = Scan(root, min, cts.Token); }
            catch (OperationCanceledException) { }
            catch { }
            Dispatcher.BeginInvoke(new Action(() => Finished(res, cts.IsCancellationRequested)));
        });
    }

    private List<DupGroup> Scan(string root, long min, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<string>>();
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            if (SkipDir(dir)) continue;
            _cur = dir;

            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        _scanned++;
                        if (fi.Length < min || fi.Length == 0) continue;
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (ExclusionService.IsExcluded(f)) continue;
                        if (!bySize.TryGetValue(fi.Length, out var l)) bySize[fi.Length] = l = new List<string>();
                        l.Add(f);
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try
                    {
                        if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                        stack.Push(d);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 2 фаза: сравнение содержимого (сначала быстрый хеш начала файла, потом полный)
        var cand = bySize.Where(kv => kv.Value.Count >= 2).ToList();
        _hashTotal = cand.Sum(c => c.Value.Count);
        _phase = 2;

        var result = new List<DupGroup>();
        foreach (var kv in cand)
        {
            ct.ThrowIfCancellationRequested();
            long size = kv.Key;

            var quick = new Dictionary<string, List<string>>();
            foreach (var f in kv.Value)
            {
                ct.ThrowIfCancellationRequested();
                _hashDone++;
                _cur = f;
                try
                {
                    var h = Hash(f, Math.Min(size, 65536), ct);
                    if (!quick.TryGetValue(h, out var l)) quick[h] = l = new List<string>();
                    l.Add(f);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            foreach (var q in quick.Values.Where(v => v.Count >= 2))
            {
                IEnumerable<List<string>> sets;
                if (size <= 65536) sets = new[] { q };
                else
                {
                    var full = new Dictionary<string, List<string>>();
                    foreach (var f in q)
                    {
                        _cur = f;
                        try
                        {
                            var h = Hash(f, -1, ct);
                            if (!full.TryGetValue(h, out var l)) full[h] = l = new List<string>();
                            l.Add(f);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    }
                    sets = full.Values.Where(v => v.Count >= 2);
                }

                foreach (var set in sets)
                {
                    var g = new DupGroup { Size = size };
                    foreach (var f in set)
                    {
                        try { g.Files.Add(new DupFile { Path = f, Size = size, Modified = new FileInfo(f).LastWriteTime }); }
                        catch { }
                    }
                    if (g.Files.Count >= 2) result.Add(g);
                }
            }
        }
        return result;
    }

    private void Finished(List<DupGroup> res, bool cancelled)
    {
        _t.Stop();
        _cts = null;
        btnSearch.Content = Loc.T("DupSearch");
        _groups = res ?? new List<DupGroup>();
        txtStatus.Text = cancelled ? "" : Loc.F("DupDone", _scanned);
        Render();
    }

    private void UpdateStatus()
    {
        var cur = _cur;
        if (cur.Length > 70) cur = "…" + cur.Substring(cur.Length - 69);
        txtStatus.Text = _phase == 1
            ? Loc.F("DupScanning", cur, _scanned)
            : Loc.F("DupComparing", _hashDone, _hashTotal) + "   " + cur;
    }

    // ---------- список ----------
    private void Render()
    {
        list.Children.Clear();
        var ordered = _groups.OrderByDescending(g => g.Wasted).ToList();

        if (ordered.Count == 0)
        {
            txtSummary.Text = Loc.T("DupNone");
            btnAuto.IsEnabled = btnClear.IsEnabled = false;
            UpdateSelection();
            return;
        }

        int shown = Math.Min(300, ordered.Count);
        for (int i = 0; i < shown; i++) list.Children.Add(BuildCard(ordered[i]));
        if (ordered.Count > shown)
            list.Children.Add(new TextBlock { Text = Loc.F("DupLimit", shown, ordered.Count), Margin = new Thickness(4, 4, 0, 12), Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush") });

        txtSummary.Text = Loc.F("DupSummary", ordered.Count, ordered.Sum(g => g.Files.Count - 1), Fmt(ordered.Sum(g => g.Wasted)));
        btnAuto.IsEnabled = btnClear.IsEnabled = true;
        UpdateSelection();
    }

    private static DupFile Keeper(DupGroup g) =>
        g.Files.OrderBy(f => f.Modified).ThenBy(f => f.Path.Length).First();

    private UIElement BuildCard(DupGroup g)
    {
        var keeper = Keeper(g);
        var card = new Border { Style = (Style)FindResource("Card") };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = System.IO.Path.GetFileName(g.Files[0].Path) + "  —  " + Loc.F("DupGroup", g.Files.Count, Fmt(g.Size)),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
            TextWrapping = TextWrapping.Wrap
        });

        foreach (var f in g.Files.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase))
        {
            var text = f.Path + "   " + f.Modified.ToString("d", CultureInfo.CurrentCulture) + (f == keeper ? "   ✔ " + Loc.T("DupKeep") : "");
            var cb = new CheckBox
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                Margin = new Thickness(0, 0, 0, 4),
                Tag = g
            };
            cb.Click += Cb_Click;
            f.Cb = cb;
            sp.Children.Add(cb);
        }
        card.Child = sp;
        return card;
    }

    private void Cb_Click(object sender, RoutedEventArgs e)
    {
        var cb = (CheckBox)sender;
        var g = (DupGroup)cb.Tag;
        if (g.Files.All(f => f.Cb?.IsChecked == true))
        {
            cb.IsChecked = false;                 // хотя бы одна копия должна остаться
            txtStatus.Text = Loc.T("DupKeepOne");
        }
        UpdateSelection();
    }

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in _groups)
        {
            var keep = Keeper(g);
            foreach (var f in g.Files)
                if (f.Cb != null) f.Cb.IsChecked = f != keep;
        }
        UpdateSelection();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _groups.SelectMany(g => g.Files))
            if (f.Cb != null) f.Cb.IsChecked = false;
        UpdateSelection();
    }

    private List<DupFile> Selected() =>
        _groups.SelectMany(g => g.Files).Where(f => f.Cb?.IsChecked == true).ToList();

    private void UpdateSelection()
    {
        var sel = Selected();
        if (sel.Count > 0)
        {
            btnDelete.Content = Loc.F("DupDelete", sel.Count, Fmt(sel.Sum(f => f.Size)));
            btnDelete.IsEnabled = true;
        }
        else
        {
            btnDelete.Content = Loc.T("DupDeleteEmpty");
            btnDelete.IsEnabled = false;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (MessageBox.Show(Loc.F("DelConfirm", sel.Count, Fmt(sel.Sum(f => f.Size))), Loc.T("DelTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int failed = 0, okCount = 0;
        long okBytes = 0;
        foreach (var f in sel)
        {
            if (LockService.TryRecycle(f.Path))
            {
                foreach (var g in _groups) g.Files.Remove(f);
                okCount++; okBytes += f.Size;
            }
            else failed++;
        }
        StatsService.Add("dup", okBytes, okCount);
        _groups = _groups.Where(g => g.Files.Count >= 2).ToList();
        Render();
        if (failed > 0) txtStatus.Text = Loc.F("DupFail", failed);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
