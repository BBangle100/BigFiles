using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BigFiles.Services;

public sealed class StartupItem
{
    public string Name = "";
    public string Command = "";
    public string FilePath = "";        // путь к exe/ярлыку (для «Показать файл»)
    public string LocationKey = "";     // ключ перевода источника
    public bool Enabled = true;

    // служебное
    public bool Machine;
    public string ApprovedSub = "Run";  // Run | Run32 | StartupFolder
    public string ValueName = "";
}

/// <summary>Автозагрузка: ключи Run (HKCU/HKLM) и папки «Автозагрузка». Включение/отключение — как в диспетчере задач (StartupApproved).</summary>
public static class StartupService
{
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private static RegistryKey Root(bool machine) => machine ? Registry.LocalMachine : Registry.CurrentUser;

    private static bool IsEnabled(bool machine, string sub, string name)
    {
        try
        {
            using var k = Root(machine).OpenSubKey(Approved + sub);
            var v = k?.GetValue(name) as byte[];
            if (v == null || v.Length == 0) return true;
            return (v[0] & 1) == 0;      // 02/06 — включено, 03/07 — отключено
        }
        catch { return true; }
    }

    private static string ExtractPath(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
        if (cmd.StartsWith("\""))
        {
            var i = cmd.IndexOf('"', 1);
            return i > 1 ? cmd.Substring(1, i - 1) : cmd.Trim('"');
        }
        var m = Regex.Match(cmd, @"^.+?\.(exe|bat|cmd|lnk|com)", RegexOptions.IgnoreCase);
        return m.Success ? m.Value : cmd;
    }

    public static List<StartupItem> GetAll()
    {
        var list = new List<StartupItem>();

        void Reg(bool machine, string path, string sub, string locKey)
        {
            try
            {
                using var k = Root(machine).OpenSubKey(path);
                if (k == null) return;
                foreach (var n in k.GetValueNames())
                {
                    if (n.Length == 0) continue;
                    var cmd = k.GetValue(n)?.ToString() ?? "";
                    list.Add(new StartupItem
                    {
                        Name = n,
                        Command = cmd,
                        FilePath = ExtractPath(cmd),
                        LocationKey = locKey,
                        Machine = machine,
                        ApprovedSub = sub,
                        ValueName = n,
                        Enabled = IsEnabled(machine, sub, n)
                    });
                }
            }
            catch { }
        }

        void Folder(string dir, bool machine, string locKey)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    var fn = Path.GetFileName(f);
                    if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new StartupItem
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        Command = f,
                        FilePath = f,
                        LocationKey = locKey,
                        Machine = machine,
                        ApprovedSub = "StartupFolder",
                        ValueName = fn,
                        Enabled = IsEnabled(machine, "StartupFolder", fn)
                    });
                }
            }
            catch { }
        }

        Reg(false, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run", "StartupLocUser");
        Reg(true, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Run", "StartupLocMachine");
        Reg(true, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "StartupLocMachine");
        Folder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), false, "StartupLocFolder");
        Folder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true, "StartupLocFolderAll");

        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    /// <summary>"" — успех; "admin" — нужны права администратора; иначе текст ошибки.</summary>
    public static string SetEnabled(StartupItem it, bool enabled)
    {
        try
        {
            using var k = Root(it.Machine).CreateSubKey(Approved + it.ApprovedSub, true);
            var b = new byte[12];
            if (enabled) b[0] = 2;
            else
            {
                b[0] = 3;
                BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(b, 4);
            }
            k.SetValue(it.ValueName, b, RegistryValueKind.Binary);
            it.Enabled = enabled;
            return "";
        }
        catch (UnauthorizedAccessException) { return "admin"; }
        catch (SecurityException) { return "admin"; }
        catch (Exception e) { return it.Machine ? "admin" : e.Message; }
    }
}
