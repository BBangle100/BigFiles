using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace BigFiles.Services;

public sealed class RamInfo
{
    public long Total;
    public long Avail;
    public int Percent;
    public long Used => Total - Avail;
}

public sealed class RamResult
{
    public int BeforePercent;
    public int AfterPercent;
    public long FreedBytes;
    public bool Auto;
    public DateTime Time = DateTime.Now;
}

/// <summary>Очистка ОЗУ (сброс рабочих наборов процессов + кэш Windows при правах администратора) и автоочистка.</summary>
public static class RamService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TOKEN_PRIVILEGES
    {
        public int Count;
        public long Luid;
        public int Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX s);
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);
    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int len, IntPtr prev, IntPtr retLen);

    private const int PROCESS_SET_QUOTA = 0x0100;
    private const int PROCESS_QUERY_INFORMATION = 0x0400;
    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryPurgeStandbyList = 4;

    private static DispatcherTimer _timer;
    private static int _busy;
    private static DateTime _lastThreshold = DateTime.MinValue;
    private static DateTime _nextInterval = DateTime.MaxValue;
    private static bool _started;

    public static RamResult LastResult { get; private set; }
    public static bool IsBusy => _busy == 1;
    public static event Action<RamResult> Cleaned;

    public static bool IsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static RamInfo GetInfo()
    {
        var s = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref s)) return new RamInfo();
        return new RamInfo { Total = (long)s.ullTotalPhys, Avail = (long)s.ullAvailPhys, Percent = (int)s.dwMemoryLoad };
    }

    /// <summary>Через сколько сработает плановая очистка (null — выключена).</summary>
    public static TimeSpan? UntilNextInterval =>
        App.Cfg.RamAutoInterval && _nextInterval != DateTime.MaxValue
            ? (TimeSpan?)(_nextInterval - DateTime.Now)
            : null;

    // ---------- автоочистка ----------
    public static void Start()
    {
        if (_started) return;
        _started = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (s, e) => Tick();
        _timer.Start();
        Reschedule();
    }

    /// <summary>Вызывать после изменения настроек автоочистки.</summary>
    public static void Reschedule()
    {
        int min = Math.Max(1, App.Cfg.RamIntervalMin);
        _nextInterval = App.Cfg.RamAutoInterval ? DateTime.Now.AddMinutes(min) : DateTime.MaxValue;
    }

    private static void Tick()
    {
        if (IsBusy) return;
        var cfg = App.Cfg;
        var now = DateTime.Now;

        if (cfg.RamAutoPercent && (now - _lastThreshold).TotalMinutes >= 5 && GetInfo().Percent >= cfg.RamPercent)
        {
            _lastThreshold = now;
            if (cfg.RamAutoInterval) Reschedule();
            CleanAsync(true);
            return;
        }

        if (cfg.RamAutoInterval && now >= _nextInterval)
        {
            Reschedule();
            CleanAsync(true);
        }
    }

    // ---------- очистка ----------
    public static void CleanAsync(bool auto)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        Task.Run(() =>
        {
            RamResult r;
            try { r = Clean(); }
            catch { var i = GetInfo(); r = new RamResult { BeforePercent = i.Percent, AfterPercent = i.Percent }; }
            r.Auto = auto;

            var disp = Application.Current?.Dispatcher;
            void Finish()
            {
                LastResult = r;
                Interlocked.Exchange(ref _busy, 0);
                Cleaned?.Invoke(r);
            }
            if (disp != null) disp.BeginInvoke(new Action(Finish));
            else Interlocked.Exchange(ref _busy, 0);
        });
    }

    private static RamResult Clean()
    {
        var before = GetInfo();
        int self = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == 0 || p.Id == 4 || p.Id == self) continue;
                var h = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION, false, p.Id);
                if (h != IntPtr.Zero)
                {
                    EmptyWorkingSet(h);
                    CloseHandle(h);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        if (IsAdmin())
        {
            try
            {
                if (EnablePrivilege("SeProfileSingleProcessPrivilege"))
                {
                    Command(MemoryEmptyWorkingSets);
                    Command(MemoryPurgeStandbyList);
                }
            }
            catch { }
        }

        Thread.Sleep(800);   // дать системе обновить счётчики
        var after = GetInfo();
        return new RamResult
        {
            BeforePercent = before.Percent,
            AfterPercent = after.Percent,
            FreedBytes = Math.Max(0, after.Avail - before.Avail),
        };
    }

    private static void Command(int cmd)
    {
        IntPtr p = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(p, cmd);
            NtSetSystemInformation(SystemMemoryListInformation, p, 4);
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    private static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x20 | 0x08, out var tok)) return false;   // ADJUST_PRIVILEGES | QUERY
        try
        {
            if (!LookupPrivilegeValue(null, name, out long luid)) return false;
            var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };   // SE_PRIVILEGE_ENABLED
            AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            return Marshal.GetLastWin32Error() == 0;
        }
        finally { CloseHandle(tok); }
    }
}
