using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BigFiles.Services;

public sealed class Locker
{
    public int Pid;
    public string Name = "";
}

/// <summary>Кто держит файл (Restart Manager), закрытие программ, удаление в корзину и при перезагрузке.</summary>
public static class LockService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint h, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint h);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint h, uint nFiles, string[] files, uint nApps, RM_UNIQUE_PROCESS[] apps, uint nSvc, string[] svcs);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] RM_PROCESS_INFO[] info, ref uint reasons);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string newName, int flags);

    private static readonly string[] Protected =
    {
        "system", "idle", "csrss", "wininit", "services", "lsass", "smss", "winlogon", "svchost", "registry", "dwm", "fontdrvhost", "explorer"
    };

    public static List<Locker> GetLockers(string path)
    {
        var res = new List<Locker>();
        var key = new StringBuilder(64);
        if (RmStartSession(out uint h, 0, key) != 0) return res;
        try
        {
            if (RmRegisterResources(h, 1, new[] { path }, 0, null, 0, null) != 0) return res;
            uint needed = 0, count = 0, reasons = 0;
            int r = RmGetList(h, out needed, ref count, null, ref reasons);
            if (r == 234 && needed > 0)   // ERROR_MORE_DATA
            {
                var info = new RM_PROCESS_INFO[needed];
                count = needed;
                r = RmGetList(h, out needed, ref count, info, ref reasons);
                if (r == 0)
                    for (int i = 0; i < count; i++)
                        res.Add(new Locker { Pid = info[i].Process.dwProcessId, Name = info[i].strAppName });
            }
        }
        catch { }
        finally { RmEndSession(h); }
        return res;
    }

    /// <summary>Возвращает "ok", "protected" или текст ошибки.</summary>
    public static string Kill(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var n = p.ProcessName.ToLowerInvariant();
            if (pid == Environment.ProcessId || Array.IndexOf(Protected, n) >= 0) return "protected";
            p.Kill(true);
            p.WaitForExit(3000);
            return "ok";
        }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>В корзину (или насовсем, если файл уже в корзине). true — файла больше нет.</summary>
    public static bool TryRecycle(string path)
    {
        try
        {
            var a = File.GetAttributes(path);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
            if (path.Contains(@"\$recycle.bin\", StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        catch { }
        return !File.Exists(path);
    }

    /// <summary>Удалить при следующей перезагрузке Windows (нужны права администратора).</summary>
    public static bool ScheduleDelete(string path) => MoveFileEx(path, null, 4);
}
