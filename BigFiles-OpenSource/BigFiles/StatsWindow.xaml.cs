using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BigFiles.Services;

namespace BigFiles;

public partial class StatsWindow : Window
{
    private List<StatEntry> _all = new List<StatEntry>();
    private long _total;
    private DispatcherTimer _anim;

    public StatsWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        Loc.Changed += Reload;
        Closed += (s, e) => { Loc.Changed -= Reload; _anim?.Stop(); };
        Reload();
    }

    private static bool IsDisk(StatEntry e) => e.Kind == "file" || e.Kind == "dup" || e.Kind == "uninstall";

    private void Reload()
    {
        _all = StatsService.Load();
        _total = _all.Where(IsDisk).Sum(e => e.Bytes);

        tFiles.Text = _all.Where(e => e.Kind == "file").Sum(e => e.Count).ToString("N0", CultureInfo.CurrentCulture);
        tDups.Text = _all.Where(e => e.Kind == "dup").Sum(e => e.Count).ToString("N0", CultureInfo.CurrentCulture);
        tProgs.Text = _all.Count(e => e.Kind == "uninstall").ToString("N0", CultureInfo.CurrentCulture);
        tRam.Text = _all.Count(e => e.Kind == "ram").ToString("N0", CultureInfo.CurrentCulture);

        txtSince.Text = _all.Count > 0
            ? Loc.F("JnSince", new DateTime(_all.Min(e => e.Ticks)).ToString("d MMMM yyyy", CultureInfo.CurrentCulture))
            : "";

        // «это примерно...» — чтобы цифра была живой
        if (_total >= 2L << 30) txtFun.Text = Loc.F("JnMovies", Math.Round(_total / (4.0 * (1L << 30)), 1).ToString("0.#", CultureInfo.CurrentCulture));
        else if (_total >= 8L << 20) txtFun.Text = Loc.F("JnPhotos", (_total / (4L << 20)).ToString("N0", CultureInfo.CurrentCulture));
        else txtFun.Text = "";
        txtFun.Visibility = txtFun.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        txtEmpty.Visibility = _all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        btnClear.IsEnabled = _all.Count > 0;

        CountUp();
        FillRecent();
        DrawChart();
    }

    /// <summary>Число плавно «набегает» от нуля до итога.</summary>
    private void CountUp()
    {
        _anim?.Stop();
        if (!App.Cfg.Animations || _total <= 0) { txtBig.Text = SizeFmt.Format(_total); return; }
        var t0 = DateTime.Now;
        const double ms = 800;
        txtBig.Text = SizeFmt.Format(0);
        _anim = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _anim.Tick += (s, e) =>
        {
            double k = Math.Min(1, (DateTime.Now - t0).TotalMilliseconds / ms);
            k = 1 - Math.Pow(1 - k, 3);
            txtBig.Text = SizeFmt.Format((long)(_total * k));
            if (k >= 1) _anim.Stop();
        };
        _anim.Start();
    }

    private void FillRecent()
    {
        recent.Children.Clear();
        foreach (var e in _all.OrderByDescending(x => x.Ticks).Take(12))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var when = new TextBlock { Text = new DateTime(e.Ticks).ToString("d MMM, HH:mm", CultureInfo.CurrentCulture) };
            when.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(when, Dock.Right);
            row.Children.Add(when);

            string kind = e.Kind switch { "dup" => "JnKDup", "uninstall" => "JnKUn", "ram" => "JnKRam", _ => "JnKFile" };
            string detail = e.Kind == "ram"
                ? (e.Bytes > 0 ? SizeFmt.Format(e.Bytes) : "")
                : Loc.F("JnItems", e.Count) + "  ·  " + SizeFmt.Format(e.Bytes);
            row.Children.Add(new TextBlock
            {
                Text = Loc.T(kind) + (detail.Length > 0 ? "  —  " + detail : ""),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            recent.Children.Add(row);
        }
    }

    // ---------- график по неделям ----------
    private static DateTime WeekStart(DateTime d)
    {
        int diff = ((int)d.DayOfWeek + 6) % 7;   // понедельник = 0
        return d.Date.AddDays(-diff);
    }

    private void Chart_SizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

    private void DrawChart()
    {
        chart.Children.Clear();
        double w = chart.ActualWidth, h = chart.ActualHeight;
        if (w < 50 || h < 50) return;

        const int weeks = 8;
        var start = WeekStart(DateTime.Now).AddDays(-7 * (weeks - 1));
        var sums = new long[weeks];
        foreach (var e in _all.Where(IsDisk))
        {
            var d = new DateTime(e.Ticks);
            int idx = (int)((WeekStart(d) - start).TotalDays / 7);
            if (idx >= 0 && idx < weeks) sums[idx] += e.Bytes;
        }

        long max = Math.Max(1, sums.Max());
        double slot = w / weeks;
        double barW = Math.Min(44, slot * 0.6);
        double top = 18, bottom = 20;
        double area = h - top - bottom;

        for (int i = 0; i < weeks; i++)
        {
            double bh = sums[i] == 0 ? 3 : Math.Max(5, area * sums[i] / max);
            double x = i * slot + (slot - barW) / 2;
            var r = new Rectangle
            {
                Width = barW, Height = bh, RadiusX = 5, RadiusY = 5,
                Opacity = sums[i] == 0 ? 0.25 : 1,
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = new ScaleTransform(1, 1)
            };
            r.SetResourceReference(Shape.FillProperty, "AccentBrush");
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, top + area - bh);
            chart.Children.Add(r);

            if (App.Cfg.Animations)
            {
                var an = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(500))
                {
                    BeginTime = TimeSpan.FromMilliseconds(i * 60),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                ((ScaleTransform)r.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, an);
            }

            if (sums[i] > 0)
            {
                var v = new TextBlock { Text = SizeFmt.Format(sums[i]), FontSize = 10, Width = slot, TextAlignment = TextAlignment.Center };
                v.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                Canvas.SetLeft(v, i * slot);
                Canvas.SetTop(v, Math.Max(0, top + area - bh - 15));
                chart.Children.Add(v);
            }

            var lab = new TextBlock
            {
                Text = start.AddDays(7 * i).ToString("d.MM", CultureInfo.CurrentCulture),
                FontSize = 10, Width = slot, TextAlignment = TextAlignment.Center
            };
            lab.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Canvas.SetLeft(lab, i * slot);
            Canvas.SetTop(lab, h - bottom + 4);
            chart.Children.Add(lab);
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Loc.T("JnClearAsk"), "BigFiles", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StatsService.Clear();
        Reload();
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
