using System;
using System.Linq;
using System.Threading;
using System.Windows;
using BigFiles.Services;

namespace BigFiles;

public partial class App : Application
{
    public static Settings Cfg { get; set; } = new Settings();

    /// <summary>true — программа действительно закрывается (иначе крестик сворачивает в трей).</summary>
    public static bool Exiting;

    private const string MutexName = "BigFiles_SingleInstance_8f3a1c";
    private const string ShowEventName = "BigFiles_ShowWindow_8f3a1c";
    private static Mutex _mutex;
    private static EventWaitHandle _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // режим «Удалить со следами»: BigFiles.exe --uninstall "путь к программе или ярлыку" (запускается из меню Проводника)
        int ui = Array.IndexOf(e.Args, "--uninstall");
        if (ui >= 0)
        {
            StartUninstallMode(ui + 1 < e.Args.Length ? e.Args[ui + 1] : null);
            return;
        }

        if (!AcquireSingleInstance(e.Args))
        {
            Exiting = true;
            Shutdown();
            return;
        }

        Cfg = SettingsService.Load();
        if (SettingsService.GetAutostart()) SettingsService.SetAutostart(true); // обновить путь, если exe переехал
        Loc.SetLang(Cfg.Language == "ru" || Cfg.Language == "en" ? Cfg.Language : Loc.Detect());
        ThemeService.Init();
        ShellIntegration.Apply();
        Loc.Changed += ShellIntegration.Apply;
        StatsService.Init();
        RamService.Start();
        TrayService.Init();
        UpdateService.StartupCheck();
        SessionEnding += (s, a) => Exiting = true;

        bool auto = e.Args.Contains("--autostart");
        bool hide = auto && Cfg.StartMinimized;
        var w = new MainWindow(hide);
        MainWindow = w;
        w.Show();
        if (hide && Cfg.ShowTray) w.Hide();   // автозапуск «свёрнутым» — сразу в трей
    }

    private void StartUninstallMode(string path)
    {
        Cfg = SettingsService.Load();
        Loc.SetLang(Cfg.Language == "ru" || Cfg.Language == "en" ? Cfg.Language : Loc.Detect());
        ThemeService.Init();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var w = new UninstallWindow(path);
        MainWindow = w;
        w.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TrayService.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }

    /// <summary>Только один запущенный BigFiles: второй запуск просто показывает окно первого.</summary>
    private bool AcquireSingleInstance(string[] args)
    {
        bool created = false;
        try { _mutex = new Mutex(true, MutexName, out created); }
        catch (UnauthorizedAccessException) { _mutex = null; created = false; }
        catch { return true; }

        // перезапуск «от администратора»: старый экземпляр ещё закрывается — подождём его
        if (!created && _mutex != null && args.Contains("--elevated"))
        {
            try { created = _mutex.WaitOne(8000); }
            catch (AbandonedMutexException) { created = true; }
            catch { }
        }

        if (created)
        {
            try
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                ThreadPool.RegisterWaitForSingleObject(_showEvent,
                    (state, timedOut) => Dispatcher.BeginInvoke(new Action(TrayService.ShowMain)),
                    null, -1, false);
            }
            catch { }
            return true;
        }

        try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
        return false;
    }
}
