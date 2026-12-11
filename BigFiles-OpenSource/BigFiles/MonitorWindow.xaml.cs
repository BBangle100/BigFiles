using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BigFiles.Services;

namespace BigFiles;

public partial class MonitorWindow : Window
{
    private const int N = 60;                         // секунд истории на графике
    private readonly double[] _cpu = new double[N];
    private readonly double[] _ram = new double[N];
    private readonly double[] _disk = new double[N];
    private readonly DispatcherTimer _t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    private static ulong U64(FILETIME f) => ((ulong)(uint)f.dwHighDateTime << 32) | (uint)f.dwLowDateTime;

    private ulong _pIdle, _pKernel, _pUser;
    private bool _havePrev;
    private int _tick;

    // данные, которые обновляются в фоне
    private volatile bool _diskBusy, _tempBusy, _topBusy, _tempUnavailable;
    private double _diskPct, _readBps, _writeBps;
    private double? _tempC;
    private string _top = "";

    public MonitorWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => ThemeService.ApplyTitleBar(this);
        txtCpuSub.Text = Loc.F("MonThreads", Environment.ProcessorCount);
        _t.Tick += (s, e) => Tick();
        Closed += (s, e) => _t.Stop();
        _t.Start();
        Tick();
    }

    private static void Push(double[] a, double v)
    {
        Array.Copy(a, 1, a, 0, a.Length - 1);
        a[a.Length - 1] = Math.Max(0, Math.Min(100, v));
    }

    private double ReadCpu()
    {
        if (!GetSystemTimes(out var i, out var k, out var u)) return 0;
        ulong idle = U64(i), kernel = U64(k), user = U64(u);
        double pct = 0;
        if (_havePrev)
        {
            double total = (kernel - _pKernel) + (user - _pUser);   // kernel уже включает простой
            double idl = idle - _pIdle;
            if (total > 0) pct = (1.0 - idl / total) * 100.0;
        }
        _pIdle = idle; _pKernel = kernel; _pUser = user; _havePrev = true;
        return pct;
    }

    private void Tick()
    {
        _tick++;

        double cpu = ReadCpu();
        var ram = RamService.GetInfo();
        Push(_cpu, cpu);
        Push(_ram, ram.Percent);
        Push(_disk, _diskPct);

        txtCpu.Text = Math.Round(cpu) + "%";
        txtRam.Text = ram.Percent + "%";
        txtRamSub.Text = Loc.F("RamUsage", Gb(ram.Used), Gb(ram.Total), Gb(ram.Avail));
        txtDisk.Text = Math.Round(_diskPct) + "%";
        txtDiskSub.Text = Loc.F("MonRead", Rate(_readBps)) + "\n" + Loc.F("MonWrite", Rate(_writeBps));
        txtTop.Text = _top;

        if (_tempC.HasValue)
        {
            txtTemp.Text = Loc.F("MonTemp", Math.Round(_tempC.Value));
            txtTemp.Visibility = Visibility.Visible;
        }

        RedrawAll();

        if (_tick % 2 == 1) QueryDisk();
        if (_tick % 3 == 1) QueryTop();
        if (_tick % 5 == 1 && !_tempUnavailable) QueryTemp();
    }

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0", CultureInfo.CurrentCulture);

    private static string Rate(double bps) =>
        bps >= 1048576
            ? (bps / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture) + " " + Loc.T("UnitMB")
            : Math.Round(bps / 1024.0).ToString("0", CultureInfo.CurrentCulture) + " " + Loc.T("UnitKB");

    // ---------- фоновые запросы ----------
    private void QueryDisk()
    {
        if (_diskBusy) return;
        _diskBusy = true;
        Task.Run(() =>
        {
            try
            {
                using var q = new ManagementObjectSearcher(
                    "SELECT PercentDiskTime, DiskReadBytesPersec, DiskWriteBytesPersec FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'");
                foreach (ManagementBaseObject o in q.Get())
                {
                    _diskPct = Math.Min(100, Convert.ToDouble(o["PercentDiskTime"] ?? 0));
                    _readBps = Convert.ToDouble(o["DiskReadBytesPersec"] ?? 0);
                    _writeBps = Convert.ToDouble(o["DiskWriteBytesPersec"] ?? 0);
                    break;
                }
            }
            catch { }
            finally { _diskBusy = false; }
        });
    }

    private void QueryTemp()
    {
        if (_tempBusy) return;
        _tempBusy = true;
        Task.Run(() =>
        {
            try
            {
                using var q = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                double? best = null;
                foreach (ManagementBaseObject o in q.Get())
                {
                    double c = Convert.ToDouble(o["CurrentTemperature"]) / 10.0 - 273.15;
                    if (c > 0 && c < 150 && (!best.HasValue || c > best)) best = c;
                }
                if (best.HasValue) _tempC = best; else _tempUnavailable = true;
            }
            catch { _tempUnavailable = true; }   // нужны права администратора или датчик не отдаётся — больше не пробуем
            finally { _tempBusy = false; }
        });
    }

    private void QueryTop()
    {
        if (_topBusy) return;
        _topBusy = true;
        Task.Run(() =>
        {
            try
            {
                var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in Process.GetProcesses())
                {
                    try { map[p.ProcessName] = (map.TryGetValue(p.ProcessName, out var v) ? v : 0) + p.WorkingSet64; }
                    catch { }
                    finally { p.Dispose(); }
                }
                var top = map.OrderByDescending(kv => kv.Value).Take(5)
                    .Select(kv => kv.Key + " — " + Gb(kv.Value) + " " + Loc.T("UnitGB"));
                _top = string.Join("\n", top);
            }
            catch { }
            finally { _topBusy = false; }
        });
    }

    // ---------- графики ----------
    private void Cv_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawAll();

    private void RedrawAll()
    {
        Draw(cvCpu, _cpu);
        Draw(cvRam, _ram);
        Draw(cvDisk, _disk);
    }

    private static void Draw(Canvas c, double[] data)
    {
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w < 2 || h < 2) return;
        c.Children.Clear();

        var mid = new Line { X1 = 0, X2 = w, Y1 = h / 2, Y2 = h / 2, StrokeThickness = 1, Opacity = 0.6 };
        mid.SetResourceReference(Shape.StrokeProperty, "LineBrush");
        c.Children.Add(mid);

        double last = data[data.Length - 1];
        string key = last >= 90 ? "RedBrush" : last >= 75 ? "YellowBrush" : "AccentBrush";

        var pts = new PointCollection();
        for (int i = 0; i < data.Length; i++)
            pts.Add(new Point(i * w / (data.Length - 1), h - data[i] / 100.0 * h));

        var fillPts = new PointCollection(pts);
        fillPts.Insert(0, new Point(0, h));
        fillPts.Add(new Point(w, h));

        var fill = new Polygon { Points = fillPts, Opacity = 0.18 };
        fill.SetResourceReference(Shape.FillProperty, key);
        var line = new Polyline { Points = pts, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        line.SetResourceReference(Shape.StrokeProperty, key);

        c.Children.Add(fill);
        c.Children.Add(line);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
