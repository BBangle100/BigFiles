using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace BigFiles.Services;

/// <summary>
/// Падающий снег поверх окна. Не перехватывает мышь, рисуется одним DrawingVisual (без перерасчёта разметки).
/// Анимация останавливается, когда окно свёрнуто или скрыто в трей, поэтому процессор не грузит.
/// </summary>
public sealed class SnowLayer : FrameworkElement
{
    private sealed class Flake
    {
        public double X, Y, R, Speed, Phase, Freq, D, Fade, Target;
        public int B;
    }

    private readonly DrawingVisual _dv = new DrawingVisual();
    private readonly List<Flake> _f = new List<Flake>();
    private readonly Random _rnd = new Random();
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private Brush[] _brushes;
    private bool _brushesLight;
    private bool _enabled;
    private int _intensity = 40;   // 1..100
    private int _wind;             // -100..100 (минус — влево, плюс — вправо)
    private bool _hooked;
    private bool _have;
    private TimeSpan _last;
    private Window _win;

    public SnowLayer()
    {
        IsHitTestVisible = false;
        AddVisualChild(_dv);
        Loaded += (s, e) =>
        {
            _win = Window.GetWindow(this);
            if (_win != null) _win.StateChanged += WinStateChanged;
            UpdateRunning();
        };
        Unloaded += (s, e) =>
        {
            if (_win != null) _win.StateChanged -= WinStateChanged;
            _win = null;
            Hook(false);
        };
        IsVisibleChanged += (s, e) => UpdateRunning();
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _dv;

    private void WinStateChanged(object sender, EventArgs e) => UpdateRunning();

    /// <summary>Применить настройки: включено, интенсивность 1..100, ветер -100..100.</summary>
    public void Configure(bool on, int intensity, int wind)
    {
        _enabled = on;
        _intensity = Math.Max(1, Math.Min(100, intensity));
        _wind = Math.Max(-100, Math.Min(100, wind));
        UpdateRunning();
    }

    private void UpdateRunning()
    {
        bool visible = IsLoaded && IsVisible && (_win == null || _win.WindowState != WindowState.Minimized);
        bool need = _enabled || _f.Count > 0;
        if (visible && need) Hook(true);
        else
        {
            Hook(false);
            if (!_enabled && !visible && _f.Count > 0) { _f.Clear(); using (_dv.RenderOpen()) { } }
        }
    }

    private void Hook(bool on)
    {
        if (on == _hooked) return;
        _hooked = on;
        if (on) { _have = false; CompositionTarget.Rendering += OnFrame; }
        else CompositionTarget.Rendering -= OnFrame;
    }

    private void BuildBrushes()
    {
        _brushesLight = ThemeService.IsLight;
        byte[] a = _brushesLight ? new byte[] { 80, 115, 150, 185, 215 } : new byte[] { 70, 110, 150, 190, 230 };
        var c = _brushesLight ? Color.FromRgb(110, 140, 185) : Color.FromRgb(255, 255, 255);
        _brushes = new Brush[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb(a[i], c.R, c.G, c.B));
            b.Freeze();
            _brushes[i] = b;
        }
    }

    private Flake NewFlake(double w, double h)
    {
        double d = Math.Pow(_rnd.NextDouble(), 1.4);   // больше мелких (дальних) снежинок
        return new Flake
        {
            D = d,
            R = 1.1 + d * 2.2,
            Speed = 28 + d * 62 + _rnd.NextDouble() * 10,
            Phase = _rnd.NextDouble() * Math.PI * 2,
            Freq = 0.6 + _rnd.NextDouble() * 1.2,
            B = Math.Min(4, (int)(d * 5)),
            X = _rnd.NextDouble() * (w + 160) - 80,
            Y = _rnd.NextDouble() * h,
            Fade = 0,
            Target = 1
        };
    }

    private void OnFrame(object sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_have && now == _last) return;
        double dt = _have ? (now - _last).TotalSeconds : 0.016;
        _last = now; _have = true;
        if (dt <= 0) return;
        if (dt > 0.05) dt = 0.05;

        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        if (_brushes == null || _brushesLight != ThemeService.IsLight) BuildBrushes();

        // сколько снежинок нужно
        int desired = _enabled ? (int)Math.Round(_intensity * 3.2) : 0;
        int active = 0;
        foreach (var f in _f) if (f.Target > 0) active++;
        for (; active < desired; active++) _f.Add(NewFlake(w, h));
        if (active > desired)
            for (int i = _f.Count - 1; i >= 0 && active > desired; i--)
                if (_f[i].Target > 0) { _f[i].Target = 0; active--; }

        double wind = _wind * 1.5;
        double t = _sw.Elapsed.TotalSeconds;

        using (var dc = _dv.RenderOpen())
        {
            for (int i = _f.Count - 1; i >= 0; i--)
            {
                var f = _f[i];
                f.Fade += (f.Target > f.Fade ? 1 : -1) * 1.7 * dt;
                if (f.Fade > 1) f.Fade = 1;
                if (f.Target <= 0 && f.Fade <= 0) { _f.RemoveAt(i); continue; }

                f.X += (wind * (0.35 + 0.65 * f.D) + Math.Sin(t * f.Freq + f.Phase) * 14) * dt;
                f.Y += f.Speed * dt;
                if (f.Y > h + 6) { f.Y = -6; f.X = _rnd.NextDouble() * (w + 160) - 80; }
                if (f.X > w + 10) f.X -= w + 20;
                else if (f.X < -10) f.X += w + 20;

                bool fading = f.Fade < 0.999;
                if (fading) dc.PushOpacity(f.Fade);
                dc.DrawEllipse(_brushes[f.B], null, new Point(f.X, f.Y), f.R, f.R);
                if (fading) dc.Pop();
            }
        }

        if (!_enabled && _f.Count == 0) Hook(false);
    }
}
