using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace BigFiles.Services;

public sealed class GameApp
{
    public int Pid;
    public string Name = "";
    public string Title = "";
    public long MemBytes;
}

public sealed class GameResult
{
    public int Closed;
    public bool PlanTried;
    public bool PlanOk;
}

/// <summary>Игровой режим: чистка ОЗУ, схема питания «Максимальная производительность», аккуратное закрытие лишних программ.</summary>
public static class GameModeService
{
    private const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e2e7ca0c44";

    // Программы, которые никогда не предлагаем закрывать
    private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "services", "lsass", "svchost", "searchhost", "searchapp",
        "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "applicationframehost", "systemsettings",
        "taskmgr", "sihost", "ctfmon", "runtimebroker", "widgets", "lockapp", "bigfiles", "devenv"
    };

    public static bool IsOn => App.Cfg.GameModeOn;
    public static event Action Changed;

    /// <summary>Открытые окна программ (без системных), по убыванию памяти.</summary>
    public static List<GameApp> ListApps()
    {
        var list = new List<GameApp>();
        int self = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self || p.SessionId != session) continue;
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                var title = p.MainWindowTitle;
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (Skip.Contains(p.ProcessName)) continue;
                list.Add(new GameApp { Pid = p.Id, Name = p.ProcessName, Title = title, MemBytes = p.WorkingSet64 });
            }
            catch { }
            finally { p.Dispose(); }
        }
        return list.OrderByDescending(a => a.MemBytes).Take(14).ToList();
    }

    private static (int Code, string Output) Run(string file, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var pr = Process.Start(psi);
            if (pr == null) return (-1, "");
            var o = pr.StandardOutput.ReadToEnd();
            pr.WaitForExit(15000);
            return (pr.ExitCode, o);
        }
        catch { return (-1, ""); }
    }

    private static string ParseGuid(string text)
    {
        var m = Regex.Match(text ?? "", @"[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    /// <summary>Включить (вызывать не из UI-потока: powercfg и закрытие программ могут занять пару секунд).</summary>
    public static GameResult Enable(bool cleanRam, bool highPerf, IEnumerable<int> closePids)
    {
        var res = new GameResult();
        var cfg = App.Cfg;

        if (highPerf)
        {
            res.PlanTried = true;
            if (string.IsNullOrEmpty(cfg.GamePrevPlan))
            {
                var prev = ParseGuid(Run("powercfg.exe", "/getactivescheme").Output);
                if (prev != null && prev != HighPerf) cfg.GamePrevPlan = prev;
            }

            if (Run("powercfg.exe", "/setactive " + HighPerf).Code == 0) res.PlanOk = true;
            else
            {
                // на некоторых ПК схемы нет — создаём её копию из встроенного шаблона
                var (code, outp) = Run("powercfg.exe", "/duplicatescheme " + HighPerf);
                var g = code == 0 ? ParseGuid(outp) : null;
                if (g != null && Run("powercfg.exe", "/setactive " + g).Code == 0)
                {
                    cfg.GameTempPlan = g;
                    res.PlanOk = true;
                }
            }
        }

        if (closePids != null)
        {
            foreach (var pid in closePids)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.CloseMainWindow()) { p.WaitForExit(2500); res.Closed++; }
                }
                catch { }
            }
        }

        if (cleanRam) RamService.CleanAsync(false);

        cfg.GameModeOn = true;
        cfg.GameSince = DateTime.Now.Ticks;
        SettingsService.Save(cfg);
        Fire();
        return res;
    }

    /// <summary>Выключить и вернуть прежнюю схему питания.</summary>
    public static void Disable()
    {
        var cfg = App.Cfg;
        if (!string.IsNullOrEmpty(cfg.GamePrevPlan))
            Run("powercfg.exe", "/setactive " + cfg.GamePrevPlan);
        if (!string.IsNullOrEmpty(cfg.GameTempPlan))
            Run("powercfg.exe", "/delete " + cfg.GameTempPlan);
        cfg.GamePrevPlan = "";
        cfg.GameTempPlan = "";
        cfg.GameModeOn = false;
        cfg.GameSince = 0;
        SettingsService.Save(cfg);
        Fire();
    }

    /// <summary>Быстрое переключение из трея (без закрытия программ).</summary>
    public static void QuickToggle()
    {
        var wasOn = IsOn;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (wasOn) Disable(); else Enable(App.Cfg.GameRam, App.Cfg.GamePlan, null);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                TrayService.Notify("BigFiles", Loc.T(wasOn ? "TrayGameOff" : "TrayGameOn"))));
        });
    }

    private static void Fire()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d != null) d.BeginInvoke(new Action(() => Changed?.Invoke()));
    }
}
