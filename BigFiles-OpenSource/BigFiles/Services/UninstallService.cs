using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BigFiles.Services;

public enum LKind { Folder, File, Shortcut, RegKey, RegValue, Task }
public enum LCat { Program, Shortcuts, Data, Registry, Tasks }

public sealed class Leftover
{
    public LKind Kind;
    public LCat Cat;
    public string Path = "";        // файл/папка; для реестра — "HKCU\..." / "HKLM\..."; для задачи — "\Папка\Имя"
    public string ValueName = "";   // для RegValue
    public string ValueData = "";
    public bool High;               // высокая уверенность — отмечено по умолчанию
    public bool NeedsAdmin;
    public long Size;
}

public sealed class UninstallEntry
{
    public string KeyPath = "";     // полный путь: HKLM\SOFTWARE\...\Uninstall\{GUID}
    public string Name = "";
    public string UninstallString = "";
}

public sealed class ProgramInfo
{
    public string ExePath = "";
    public string Name = "";
    public string Company = "";
    public string Version = "";
    public string Root;             // папка установки (null — портативный одиночный exe)
    public bool RootConfident;
    public UninstallEntry Entry;
}

/// <summary>Умное удаление программы: определяет папку установки и штатный деинсталлятор, ищет остатки (папки, ярлыки, реестр, автозапуск, задачи) и удаляет их безопасно.</summary>
public static class UninstallService
{
    // ---------- общие помощники ----------
    private static string Norm(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]", "");

    private static string Clean(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = Regex.Replace(s, @"[®™©]", "");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static bool Eq(string a, string b) => string.Equals((a ?? "").TrimEnd('\\'), (b ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return false;
        root = root.TrimEnd('\\');
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Has(string text, string needle) =>
        !string.IsNullOrEmpty(needle) && (text ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    private static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    private static readonly HashSet<string> Generic = new HashSet<string>
    {
        "setup","install","installer","update","updater","launcher","app","application","program","main","game","client","server",
        "service","tool","tools","data","common","shared","temp","cache","bin","lib","windows","microsoft","system","start","run",
        "uninstall","config","settings","helper","agent","runtime","engine","editor","viewer","player","browser","office","software",
        "files","programs","packages","drivers","default","user","users","public","x64","x86","win32","win64","release","debug"
    };

    private static readonly HashSet<string> VendorContainers = new HashSet<string>
        { "microsoft", "google", "programs", "packages", "temp", "common", "commonfiles", "windows", "windowsapps" };

    private static string VendorName(string company)
    {
        var v = Regex.Replace(company ?? "", @"\b(inc|incorporated|corp|corporation|llc|ltd|limited|gmbh|co|company|software|systems|technologies|technology)\b\.?", "", RegexOptions.IgnoreCase);
        return Clean(v.Trim(' ', ',', '.'));
    }

    // ---------- проверка и разбор входного файла ----------
    public static string LnkTarget(string lnk)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return null;
            var sh = Activator.CreateInstance(t);
            var sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            var tp = sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string;
            try { Marshal.ReleaseComObject(sc); Marshal.ReleaseComObject(sh); } catch { }
            return tp;
        }
        catch { return null; }
    }

    /// <summary>Возвращает путь к .exe (для .lnk — цель ярлыка) или null и локализованный текст ошибки.</summary>
    public static string ResolveExe(string input, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(input)) { error = Loc.F("UnNotExe", ""); return null; }
        input = input.Trim().Trim('"');
        string target = input;
        if (input.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = LnkTarget(input);
        if (string.IsNullOrEmpty(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            error = Loc.F("UnNotExe", input);
            return null;
        }
        target = Environment.ExpandEnvironmentVariables(target);
        if (!File.Exists(target)) { error = Loc.F("UnMissing", target); return null; }
        return Path.GetFullPath(target);
    }

    /// <summary>null — можно работать; иначе текст, почему нельзя.</summary>
    public static string Check(string exe)
    {
        if (IsUnder(exe, F(Environment.SpecialFolder.Windows))) return Loc.T("UnSystem");
        if (IsUnder(exe, Path.Combine(F(Environment.SpecialFolder.ProgramFiles), "WindowsApps"))) return Loc.T("UnStoreApp");
        if (Eq(exe, Environment.ProcessPath)) return Loc.T("UnSelf");
        return null;
    }

    // ---------- определение программы ----------
    public static ProgramInfo Identify(string exe)
    {
        var info = new ProgramInfo { ExePath = exe };
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(exe);
            info.Company = Clean(fvi.CompanyName);
            info.Version = Clean(fvi.ProductVersion ?? fvi.FileVersion);
            info.Name = new[] { Clean(fvi.ProductName), Clean(fvi.FileDescription) }.FirstOrDefault(x => x.Length > 0)
                        ?? Path.GetFileNameWithoutExtension(exe);
        }
        catch { info.Name = Path.GetFileNameWithoutExtension(exe); }

        var (root, confident) = FindRoot(exe, info);
        info.Root = root;
        info.RootConfident = confident;
        info.Entry = FindEntry(info);
        return info;
    }

    private static string[] ContainerRoots() => new[]
    {
        Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        F(Environment.SpecialFolder.ProgramFiles),
        F(Environment.SpecialFolder.ProgramFilesX86),
        F(Environment.SpecialFolder.LocalApplicationData),
        F(Environment.SpecialFolder.ApplicationData),
        F(Environment.SpecialFolder.CommonApplicationData),
    }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static bool IsGenericDir(string dir)
    {
        var generic = new[]
        {
            F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory),
            F(Environment.SpecialFolder.MyDocuments), F(Environment.SpecialFolder.UserProfile),
            Path.Combine(F(Environment.SpecialFolder.UserProfile), "Downloads"), Path.GetTempPath()
        };
        if (Eq(dir, Path.GetPathRoot(dir))) return true;
        if (generic.Any(g => Eq(dir, g))) return true;
        return IsUnder(dir, Path.GetTempPath());
    }

    private static (string, bool) FindRoot(string exe, ProgramInfo info)
    {
        var dir = Path.GetDirectoryName(exe) ?? "";

        foreach (var c in ContainerRoots())
        {
            if (!IsUnder(dir, c) || Eq(dir, c)) continue;
            var rel = dir.Substring(c.TrimEnd('\\').Length + 1);
            var segs = rel.Split('\\');
            var root = Path.Combine(c, segs[0]);
            if (VendorContainers.Contains(Norm(segs[0])) && segs.Length > 1) root = Path.Combine(root, segs[1]);
            return (root, true);
        }

        if (IsGenericDir(dir)) return (null, false);

        try
        {
            var dn = Norm(Path.GetFileName(dir));
            var nameMatch = dn.Length >= 3 && (dn == Norm(info.Name) || dn == Norm(Path.GetFileNameWithoutExtension(exe)) ||
                                               Norm(info.Name).Contains(dn) || dn.Contains(Norm(Path.GetFileNameWithoutExtension(exe))));
            int exes = Directory.GetFiles(dir, "*.exe").Length;
            bool dll = Directory.GetFiles(dir, "*.dll").Length > 0;
            if (nameMatch) return (dir, true);
            if (exes <= 3 && dll) return (dir, false);     // похоже на папку программы, но не уверены
        }
        catch { }
        return (null, false);
    }

    // ---------- штатный деинсталлятор ----------
    private static string ExtractExe(string cmd)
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

    private static readonly string[] UninstallSubs =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    };

    private static UninstallEntry FindEntry(ProgramInfo p)
    {
        var exeDir = Path.GetDirectoryName(p.ExePath);
        foreach (var (hive, hn) in new[] { (Registry.LocalMachine, "HKLM"), (Registry.CurrentUser, "HKCU") })
        {
            foreach (var sub in UninstallSubs)
            {
                try
                {
                    using var k = hive.OpenSubKey(sub);
                    if (k == null) continue;
                    foreach (var n in k.GetSubKeyNames())
                    {
                        using var s = k.OpenSubKey(n);
                        if (s == null) continue;
                        string name = s.GetValue("DisplayName") as string ?? "";
                        string loc = (s.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                        string icon = ExtractExe((s.GetValue("DisplayIcon") as string ?? "").Split(',')[0]);
                        string un = s.GetValue("UninstallString") as string ?? "";
                        string up = ExtractExe(un);
                        if (un.Length == 0) continue;

                        bool match =
                            (loc.Length > 3 && (Eq(loc, p.Root) || Eq(loc, exeDir))) ||
                            (icon.Length > 0 && (Eq(icon, p.ExePath) || (p.Root != null && IsUnder(icon, p.Root)))) ||
                            (up.Length > 0 && p.Root != null && IsUnder(up, p.Root)) ||
                            (name.Length > 0 && Norm(name).Length >= 3 && Norm(name) == Norm(p.Name) && !Generic.Contains(Norm(name)));
                        if (match)
                            return new UninstallEntry { KeyPath = hn + "\\" + sub + "\\" + n, Name = name, UninstallString = un };
                    }
                }
                catch { }
            }
        }
        return null;
    }

    // ---------- процессы ----------
    public static List<Process> RunningProcesses(string exe)
    {
        var res = new List<Process>();
        foreach (var pr in Process.GetProcesses())
        {
            try { if (Eq(pr.MainModule?.FileName, exe)) { res.Add(pr); continue; } } catch { }
            pr.Dispose();
        }
        return res;
    }

    // ---------- поиск следов ----------
    private static List<string> SafeDirs(string root)
    {
        try { return Directory.EnumerateDirectories(root).ToList(); } catch { return new List<string>(); }
    }

    private static long DirSize(string dir)
    {
        long total = 0; int cnt = 0;
        var st = new Stack<string>();
        st.Push(dir);
        while (st.Count > 0 && cnt < 200000)
        {
            var d = st.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(d)) { try { total += new FileInfo(f).Length; cnt++; } catch { } }
                foreach (var s in Directory.EnumerateDirectories(d))
                {
                    try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) == 0) st.Push(s); } catch { }
                }
            }
            catch { }
        }
        return total;
    }

    private static bool PathNeedsAdmin(string path) =>
        IsUnder(path, F(Environment.SpecialFolder.ProgramFiles)) || IsUnder(path, F(Environment.SpecialFolder.ProgramFilesX86)) ||
        IsUnder(path, F(Environment.SpecialFolder.Windows));

    public static List<Leftover> Scan(ProgramInfo p)
    {
        var res = new List<Leftover>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Leftover l)
        {
            if (seen.Add(l.Kind + "|" + l.Path + "|" + l.ValueName)) res.Add(l);
        }

        string exeName = Path.GetFileNameWithoutExtension(p.ExePath);
        string rootName = p.Root != null ? Path.GetFileName(p.Root.TrimEnd('\\')) : "";

        // ключевые слова для сопоставления имён папок
        var keys = new HashSet<string>();
        void K(string s)
        {
            var n = Norm(s);
            if (n.Length >= 3 && !Generic.Contains(n)) keys.Add(n);
            var stripped = Norm(Regex.Replace(s ?? "", @"[\s_\-\.]*v?\d+([\.\d]*)$", ""));
            if (stripped.Length >= 3 && !Generic.Contains(stripped)) keys.Add(stripped);
        }
        K(p.Name); K(exeName); K(rootName); if (p.Entry != null) K(p.Entry.Name);

        string vendor = Norm(VendorName(p.Company));

        // 1. сама программа
        if (p.Root != null && Directory.Exists(p.Root))
            Add(new Leftover { Kind = LKind.Folder, Cat = LCat.Program, Path = p.Root, High = p.RootConfident, NeedsAdmin = PathNeedsAdmin(p.Root), Size = DirSize(p.Root) });
        else if (File.Exists(p.ExePath))
            Add(new Leftover { Kind = LKind.File, Cat = LCat.Program, Path = p.ExePath, High = true, NeedsAdmin = PathNeedsAdmin(p.ExePath), Size = SafeLen(p.ExePath) });

        // 2. данные и настройки
        var roots = new List<string>
        {
            F(Environment.SpecialFolder.ApplicationData),
            F(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            F(Environment.SpecialFolder.CommonApplicationData),
            F(Environment.SpecialFolder.ProgramFiles),
            F(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetTempPath(),
        };
        var addedData = new List<string>();
        foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var dir in SafeDirs(root))
            {
                var nm = Norm(Path.GetFileName(dir));
                if (nm.Length == 0) continue;
                if (p.Root != null && Eq(dir, p.Root)) continue;

                if (keys.Contains(nm))
                {
                    if (!IsSafePath(dir)) continue;
                    Add(new Leftover { Kind = LKind.Folder, Cat = LCat.Data, Path = dir, High = true, NeedsAdmin = PathNeedsAdmin(dir), Size = DirSize(dir) });
                    addedData.Add(dir);
                }
                else if (vendor.Length >= 4 && (nm == vendor || (nm.Length >= 4 && (vendor.StartsWith(nm) || nm.StartsWith(vendor)))))
                {
                    foreach (var sub in SafeDirs(dir))
                    {
                        if (!keys.Contains(Norm(Path.GetFileName(sub))) || !IsSafePath(sub)) continue;
                        Add(new Leftover { Kind = LKind.Folder, Cat = LCat.Data, Path = sub, High = true, NeedsAdmin = PathNeedsAdmin(sub), Size = DirSize(sub) });
                        addedData.Add(sub);
                    }
                }
            }
        }

        // пустые «папки издателя», которые останутся после удаления
        foreach (var d in addedData.Concat(p.Root != null ? new[] { p.Root } : new string[0]).ToList())
        {
            try
            {
                var parent = Path.GetDirectoryName(d.TrimEnd('\\'));
                if (string.IsNullOrEmpty(parent) || !IsSafePath(parent)) continue;
                if (Directory.GetFileSystemEntries(parent).Length == 1)
                    Add(new Leftover { Kind = LKind.Folder, Cat = LCat.Data, Path = parent, High = true, NeedsAdmin = PathNeedsAdmin(parent) });
            }
            catch { }
        }

        // 3. ярлыки
        var lnkDirs = new[]
        {
            (F(Environment.SpecialFolder.DesktopDirectory), false),
            (F(Environment.SpecialFolder.CommonDesktopDirectory), false),
            (F(Environment.SpecialFolder.Programs), true),
            (F(Environment.SpecialFolder.CommonPrograms), true),
        };
        foreach (var (dir, recursive) in lnkDirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            var matchedByParent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                int n = 0;
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                {
                    if (++n > 3000) break;
                    var t = LnkTarget(lnk);
                    if (string.IsNullOrEmpty(t)) continue;
                    if (!Eq(t, p.ExePath) && !(p.Root != null && IsUnder(t, p.Root))) continue;
                    Add(new Leftover { Kind = LKind.Shortcut, Cat = LCat.Shortcuts, Path = lnk, High = true, NeedsAdmin = IsUnder(lnk, F(Environment.SpecialFolder.CommonPrograms)) || IsUnder(lnk, F(Environment.SpecialFolder.CommonDesktopDirectory)), Size = SafeLen(lnk) });
                    var par = Path.GetDirectoryName(lnk);
                    matchedByParent[par] = matchedByParent.TryGetValue(par, out var c) ? c + 1 : 1;
                }
            }
            catch { }

            // папка в меню «Пуск», где остались только ярлыки этой программы
            foreach (var kv in matchedByParent)
            {
                if (Eq(kv.Key, dir) || !recursive) continue;
                try
                {
                    if (Directory.GetFileSystemEntries(kv.Key).Length == kv.Value)
                        Add(new Leftover { Kind = LKind.Folder, Cat = LCat.Shortcuts, Path = kv.Key, High = true, NeedsAdmin = IsUnder(kv.Key, F(Environment.SpecialFolder.CommonPrograms)) });
                }
                catch { }
            }
        }

        // 4. реестр
        ScanRegistry(p, keys, rootName, exeName, Add);

        // 5. задачи планировщика
        try
        {
            var tdir = Path.Combine(F(Environment.SpecialFolder.Windows), "System32", "Tasks");
            if (Directory.Exists(tdir))
            {
                int n = 0;
                foreach (var f in Directory.EnumerateFiles(tdir, "*", SearchOption.AllDirectories))
                {
                    if (++n > 4000) break;
                    try
                    {
                        if (new FileInfo(f).Length > 300000) continue;
                        var txt = File.ReadAllText(f);
                        if (Has(txt, p.ExePath) || (p.Root != null && Has(txt, p.Root.TrimEnd('\\') + "\\")))
                            Add(new Leftover { Kind = LKind.Task, Cat = LCat.Tasks, Path = "\\" + f.Substring(tdir.Length + 1), High = true, NeedsAdmin = true });
                    }
                    catch { }
                }
            }
        }
        catch { }

        return res;
    }

    private static long SafeLen(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

    private static void ScanRegistry(ProgramInfo p, HashSet<string> keys, string rootName, string exeName, Action<Leftover> add)
    {
        // запись об установке (если деинсталлятор ещё не убрал её)
        if (p.Entry != null && RegExists(p.Entry.KeyPath))
            add(new Leftover { Kind = LKind.RegKey, Cat = LCat.Registry, Path = p.Entry.KeyPath, High = true, NeedsAdmin = p.Entry.KeyPath.StartsWith("HKLM") });

        // разделы Software\<имя> и Software\<издатель>\<имя>
        var raws = new[] { p.Name, exeName, rootName, p.Entry?.Name }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(Clean).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var variants = new List<(string name, bool strong)>();
        foreach (var r in raws)
        {
            bool strong = Norm(r) == Norm(p.Name) || (rootName.Length > 0 && Norm(r) == Norm(rootName));
            foreach (var v in new[] { r, r.Replace(" ", "") }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var n = Norm(v);
                if (n.Length >= 3 && !Generic.Contains(n)) variants.Add((v, strong));
            }
        }
        var vendorRaw = VendorName(p.Company);

        var bases = new[] { @"HKCU\Software", @"HKLM\SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node" };
        foreach (var b in bases)
        {
            foreach (var (name, strong) in variants)
            {
                var path = b + "\\" + name;
                if (RegExists(path))
                    add(new Leftover { Kind = LKind.RegKey, Cat = LCat.Registry, Path = path, High = strong, NeedsAdmin = b.StartsWith("HKLM") });

                if (vendorRaw.Length >= 3 && !Generic.Contains(Norm(vendorRaw)))
                {
                    var vp = b + "\\" + vendorRaw + "\\" + name;
                    if (RegExists(vp))
                    {
                        add(new Leftover { Kind = LKind.RegKey, Cat = LCat.Registry, Path = vp, High = strong, NeedsAdmin = b.StartsWith("HKLM") });
                        // ключ издателя, если в нём больше ничего нет
                        try
                        {
                            var (hive, sub) = SplitReg(b + "\\" + vendorRaw);
                            using var vk = hive?.OpenSubKey(sub);
                            if (vk != null && vk.SubKeyCount == 1 && vk.ValueCount == 0)
                                add(new Leftover { Kind = LKind.RegKey, Cat = LCat.Registry, Path = b + "\\" + vendorRaw, High = strong, NeedsAdmin = b.StartsWith("HKLM") });
                        }
                        catch { }
                    }
                }
            }
        }

        // автозапуск (Run / RunOnce) и App Paths
        var runPaths = new[]
        {
            @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        };
        foreach (var (hive, hn) in new[] { (Registry.CurrentUser, "HKCU"), (Registry.LocalMachine, "HKLM") })
        {
            foreach (var rp in runPaths)
            {
                try
                {
                    using var k = hive.OpenSubKey(rp);
                    if (k == null) continue;
                    foreach (var vn in k.GetValueNames())
                    {
                        var data = Environment.ExpandEnvironmentVariables(k.GetValue(vn)?.ToString() ?? "");
                        if (Has(data, p.ExePath) || (p.Root != null && Has(data, p.Root.TrimEnd('\\') + "\\")))
                            add(new Leftover { Kind = LKind.RegValue, Cat = LCat.Registry, Path = hn + "\\" + rp, ValueName = vn, ValueData = data, High = true, NeedsAdmin = hn == "HKLM" });
                    }
                }
                catch { }
            }

            try
            {
                var ap = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + Path.GetFileName(p.ExePath);
                using var k = hive.OpenSubKey(ap);
                if (k != null)
                {
                    var def = Environment.ExpandEnvironmentVariables(k.GetValue("")?.ToString() ?? "");
                    if (Has(def, p.ExePath) || Eq(def.Trim('"'), p.ExePath))
                        add(new Leftover { Kind = LKind.RegKey, Cat = LCat.Registry, Path = hn + "\\" + ap, High = true, NeedsAdmin = hn == "HKLM" });
                }
            }
            catch { }
        }
    }

    // ---------- реестр: разбор путей ----------
    private static (RegistryKey, string) SplitReg(string full)
    {
        int i = full.IndexOf('\\');
        if (i < 0) return (null, "");
        var h = full.Substring(0, i);
        var sub = full.Substring(i + 1);
        return (h == "HKCU" ? Registry.CurrentUser : h == "HKLM" ? Registry.LocalMachine : null, sub);
    }

    private static bool RegExists(string full)
    {
        try
        {
            var (hive, sub) = SplitReg(full);
            if (hive == null) return false;
            using var k = hive.OpenSubKey(sub);
            return k != null;
        }
        catch { return false; }
    }

    // ---------- защита от случайных потерь ----------
    public static bool IsSafePath(string path)
    {
        try
        {
            path = (path ?? "").TrimEnd('\\');
            if (path.Length < 8) return false;
            var prot = new[]
            {
                F(Environment.SpecialFolder.Windows), F(Environment.SpecialFolder.System), F(Environment.SpecialFolder.ProgramFiles),
                F(Environment.SpecialFolder.ProgramFilesX86), F(Environment.SpecialFolder.CommonApplicationData),
                F(Environment.SpecialFolder.UserProfile), F(Environment.SpecialFolder.ApplicationData),
                F(Environment.SpecialFolder.LocalApplicationData), Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory),
                F(Environment.SpecialFolder.MyDocuments), F(Environment.SpecialFolder.StartMenu), F(Environment.SpecialFolder.CommonStartMenu),
                F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms), Path.GetTempPath(),
                Path.GetPathRoot(path),
            }.Where(x => !string.IsNullOrEmpty(x)).ToArray();

            if (prot.Any(x => Eq(path, x))) return false;                  // сама защищённая папка
            if (prot.Any(x => IsUnder(x, path))) return false;             // родитель защищённой папки (например C:\Users)
            if (IsUnder(path, F(Environment.SpecialFolder.Windows))) return false;
            return true;
        }
        catch { return false; }
    }

    private static bool IsSafeReg(string full)
    {
        var (hive, sub) = SplitReg(full);
        if (hive == null || string.IsNullOrWhiteSpace(sub)) return false;
        var segs = sub.Split('\\');
        if (!segs[0].Equals("Software", StringComparison.OrdinalIgnoreCase)) return false;
        if (segs.Length < 2) return false;
        var s1 = Norm(segs[1]);
        if (segs.Length == 2 && (s1 == "microsoft" || s1 == "wow6432node" || s1 == "classes" || s1 == "policies" || s1 == "windows" || s1 == "google")) return false;
        if (segs.Length == 3 && Norm(segs[1]) == "wow6432node" && Norm(segs[2]) == "microsoft") return false;
        var last = Norm(segs[segs.Length - 1]);
        if (last == "uninstall" || last == "run" || last == "runonce" || last == "currentversion" || last == "apppaths") return false;
        return true;
    }

    // ---------- удаление ----------
    private static string _backupDir;

    public static string BackupDir(ProgramInfo p)
    {
        if (_backupDir == null)
        {
            var safe = Regex.Replace(p.Name, @"[^\w\-\. ]", "_");
            _backupDir = Path.Combine(F(Environment.SpecialFolder.LocalApplicationData), "BigFiles", "Backups",
                DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + " " + safe);
        }
        return _backupDir;
    }

    private static void EnsureBackupDir(string dir) { try { Directory.CreateDirectory(dir); } catch { } }

    /// <summary>null — успешно, иначе короткая причина.</summary>
    public static string Delete(Leftover l, string backupDir)
    {
        try
        {
            switch (l.Kind)
            {
                case LKind.Folder:
                    if (!IsSafePath(l.Path)) return "protected";
                    if (!Directory.Exists(l.Path)) return null;
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(l.Path,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    return Directory.Exists(l.Path) ? "in use" : null;

                case LKind.File:
                case LKind.Shortcut:
                    if (!IsSafePath(l.Path)) return "protected";
                    if (!File.Exists(l.Path)) return null;
                    return LockService.TryRecycle(l.Path) ? null : "in use";

                case LKind.RegKey:
                {
                    if (!IsSafeReg(l.Path)) return "protected";
                    var (hive, sub) = SplitReg(l.Path);
                    if (!RegExists(l.Path)) return null;
                    EnsureBackupDir(backupDir);
                    var file = Path.Combine(backupDir, Regex.Replace(l.Path, @"[^\w\-\.]", "_") + ".reg");
                    RunHidden("reg.exe", "export \"" + l.Path + "\" \"" + file + "\" /y");
                    hive.DeleteSubKeyTree(sub, false);
                    return null;
                }

                case LKind.RegValue:
                {
                    var (hive, sub) = SplitReg(l.Path);
                    if (hive == null) return "protected";
                    EnsureBackupDir(backupDir);
                    File.AppendAllText(Path.Combine(backupDir, "startup-values.txt"),
                        l.Path + " | " + l.ValueName + " = " + l.ValueData + Environment.NewLine, Encoding.UTF8);
                    using var k = hive.OpenSubKey(sub, true);
                    k?.DeleteValue(l.ValueName, false);
                    return null;
                }

                case LKind.Task:
                    return RunHidden("schtasks.exe", "/Delete /TN \"" + l.Path + "\" /F") == 0 ? null : "admin";
            }
        }
        catch (UnauthorizedAccessException) { return "admin"; }
        catch (System.Security.SecurityException) { return "admin"; }
        catch (Exception e) { return e.Message; }
        return null;
    }

    private static int RunHidden(string file, string args)
    {
        try
        {
            using var pr = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true });
            pr?.WaitForExit(30000);
            return pr?.ExitCode ?? -1;
        }
        catch { return -1; }
    }
}
