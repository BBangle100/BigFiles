using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BigFiles.Services;

public sealed class SysItem
{
    public string Key;
    public Func<string> Val;
    public SysItem(string key, Func<string> val) { Key = key; Val = val; }
}

/// <summary>Характеристики ПК (WMI + реестр). Вызывать из фонового потока.</summary>
public static class SystemInfoService
{
    public static List<SysItem> Cached;

    private static List<ManagementBaseObject> Q(string cls)
    {
        var l = new List<ManagementBaseObject>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT * FROM " + cls);
            foreach (ManagementBaseObject o in s.Get()) l.Add(o);
        }
        catch { }
        return l;
    }

    private static string S(ManagementBaseObject o, string prop)
    {
        try { return Regex.Replace((o[prop]?.ToString() ?? "").Trim(), @"\s+", " "); }
        catch { return ""; }
    }

    private static ulong U(ManagementBaseObject o, string prop)
    {
        try { return o[prop] == null ? 0UL : Convert.ToUInt64(o[prop]); }
        catch { return 0UL; }
    }

    private static long? L(ManagementBaseObject o, string prop)
    {
        try { return o[prop] == null ? (long?)null : Convert.ToInt64(o[prop]); }
        catch { return null; }
    }

    private static bool Junk(string s) =>
        string.IsNullOrWhiteSpace(s) ||
        s.IndexOf("O.E.M", StringComparison.OrdinalIgnoreCase) >= 0 ||
        s.IndexOf("System manufacturer", StringComparison.OrdinalIgnoreCase) >= 0 ||
        s.IndexOf("System Product Name", StringComparison.OrdinalIgnoreCase) >= 0 ||
        s.IndexOf("Default string", StringComparison.OrdinalIgnoreCase) >= 0;

    private static string Num(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Десятичные единицы, как пишут производители дисков (500 ГБ, 1 ТБ).</summary>
    private static string DiskSize(double bytes) =>
        bytes >= 1e12 ? Num(bytes / 1e12) + " " + Loc.T("UnitTB") : Math.Round(bytes / 1e9).ToString(CultureInfo.InvariantCulture) + " " + Loc.T("UnitGB");

    private static string RamType(uint t) => t switch
    {
        20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => ""
    };

    private static long RegVram(string gpuName)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (k == null) return 0;
            foreach (var sub in k.GetSubKeyNames())
            {
                if (sub.Length == 0 || !sub.All(char.IsDigit)) continue;
                using var s = k.OpenSubKey(sub);
                if (s == null) continue;
                if (!string.Equals(s.GetValue("DriverDesc") as string, gpuName, StringComparison.OrdinalIgnoreCase)) continue;
                var v = s.GetValue("HardwareInformation.qwMemorySize");
                if (v is long l && l > 0) return l;
                if (v is ulong ul && ul > 0) return (long)ul;
                if (v is byte[] b && b.Length >= 8) { var x = BitConverter.ToInt64(b, 0); if (x > 0) return x; }
            }
        }
        catch { }
        return 0;
    }

    public static List<SysItem> Collect()
    {
        var list = new List<SysItem>();
        void Add(string key, string val) { if (!string.IsNullOrWhiteSpace(val)) list.Add(new SysItem(key, () => val)); }
        void AddF(string key, Func<string> f) => list.Add(new SysItem(key, f));

        try { Add("SI_PC", Environment.MachineName); Add("SI_User", Environment.UserName); } catch { }

        // модель ПК / ноутбука
        try
        {
            var cs = Q("Win32_ComputerSystem").FirstOrDefault();
            if (cs != null)
            {
                var mk = S(cs, "Manufacturer"); var md = S(cs, "Model");
                if (!Junk(md)) Add("SI_Model", (Junk(mk) ? "" : mk + " ") + md);
            }
        }
        catch { }

        // Windows
        try
        {
            var os = Q("Win32_OperatingSystem").FirstOrDefault();
            if (os != null)
            {
                var cap = S(os, "Caption").Replace("Microsoft ", "");
                Add("SI_OS", $"{cap}, {S(os, "OSArchitecture")}, {S(os, "Version")}");
            }
        }
        catch { }
        AddF("SI_Uptime", () =>
        {
            var t = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return Loc.F("SI_UptimeFmt", (int)t.TotalDays, t.Hours, t.Minutes);
        });

        // процессор
        try
        {
            var cpus = Q("Win32_Processor");
            if (cpus.Count > 0)
            {
                var name = S(cpus[0], "Name");
                int cores = cpus.Sum(c => (int)U(c, "NumberOfCores"));
                int threads = cpus.Sum(c => (int)U(c, "NumberOfLogicalProcessors"));
                var mhz = U(cpus[0], "MaxClockSpeed");
                AddF("SI_CPU", () => name + " — " + Loc.F("SI_Cores", cores, threads) +
                                     (mhz > 0 ? ", " + Num(mhz / 1000.0) + " " + (Loc.Lang == "en" ? "GHz" : "ГГц") : ""));
            }
            else
            {
                string n = "";
                try { using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"); n = (k?.GetValue("ProcessorNameString") as string ?? "").Trim(); } catch { }
                int th = Environment.ProcessorCount;
                if (n.Length > 0) AddF("SI_CPU", () => n + " — " + th + (Loc.Lang == "en" ? " threads" : " потоков"));
            }
        }
        catch { }

        // ОЗУ
        try
        {
            var mods = Q("Win32_PhysicalMemory");
            if (mods.Count > 0)
            {
                double total = mods.Sum(m => (double)U(m, "Capacity"));
                var types = mods.Select(m => RamType((uint)U(m, "SMBIOSMemoryType"))).Where(t => t.Length > 0).Distinct().ToList();
                var speed = mods.Select(m => U(m, "ConfiguredClockSpeed") > 0 ? U(m, "ConfiguredClockSpeed") : U(m, "Speed")).FirstOrDefault();
                var each = mods.Select(m => Math.Round(U(m, "Capacity") / 1073741824.0)).Distinct().ToList();
                AddF("SI_RAM", () =>
                {
                    var s = Num(Math.Round(total / 1073741824.0)) + " " + Loc.T("UnitGB");
                    var det = mods.Count + " × " + (each.Count == 1 ? Num(each[0]) + " " + Loc.T("UnitGB") : "…");
                    if (types.Count > 0) det += " " + string.Join("/", types);
                    if (speed > 0) det += " @ " + speed + " " + Loc.T("UnitMHz");
                    return s + " (" + det + ")";
                });
            }
            else
            {
                var info = RamService.GetInfo();
                AddF("SI_RAM", () => Num(Math.Round(info.Total / 1073741824.0, 1)) + " " + Loc.T("UnitGB"));
            }
        }
        catch { }

        // видеокарты
        try
        {
            foreach (var g in Q("Win32_VideoController"))
            {
                var name = S(g, "Name");
                if (name.Length == 0) continue;
                long vram = RegVram(name);
                if (vram <= 0) { var a = U(g, "AdapterRAM"); if (a > 0 && a < uint.MaxValue) vram = (long)a; }
                AddF("SI_GPU", () => name + (vram > 0
                    ? ", " + (vram >= 1073741824L ? Num(Math.Round(vram / 1073741824.0, 1)) + " " + Loc.T("UnitGB") : Math.Round(vram / 1048576.0) + " " + Loc.T("UnitMB"))
                    : ""));
            }
        }
        catch { }

        // материнская плата и BIOS
        try
        {
            var bb = Q("Win32_BaseBoard").FirstOrDefault();
            if (bb != null)
            {
                var mk = S(bb, "Manufacturer"); var pr = S(bb, "Product");
                if (!Junk(pr)) Add("SI_Board", (Junk(mk) ? "" : mk + " ") + pr);
            }
            var bios = Q("Win32_BIOS").FirstOrDefault();
            if (bios != null) Add("SI_BIOS", (S(bios, "Manufacturer") + " " + S(bios, "SMBIOSBIOSVersion")).Trim());
        }
        catch { }

        // накопители
        try
        {
            foreach (var d in Q("Win32_DiskDrive"))
            {
                var model = S(d, "Model"); var size = (double)U(d, "Size");
                if (model.Length == 0) continue;
                AddF("SI_Disk", () => model + (size > 0 ? " — " + DiskSize(size) : ""));
            }
        }
        catch { }

        // состояние накопителей (Storage Management API; без прав администратора часть счётчиков может быть недоступна)
        try
        {
            bool any = false;
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk")))
            {
                foreach (ManagementObject d in q.Get())
                {
                    var name = S(d, "FriendlyName");
                    if (name.Length == 0) continue;
                    long hs = L(d, "HealthStatus") ?? 5;
                    long media = L(d, "MediaType") ?? 0;
                    long bus = L(d, "BusType") ?? 0;
                    string kind = bus == 17 ? "NVMe" : media == 4 ? "SSD" : media == 3 ? "HDD" : "";
                    long? temp = null, wear = null, hours = null;
                    try
                    {
                        foreach (ManagementObject rc in d.GetRelated("MSFT_StorageReliabilityCounter"))
                        {
                            temp = L(rc, "Temperature"); wear = L(rc, "Wear"); hours = L(rc, "PowerOnHours");
                            break;
                        }
                    }
                    catch { }
                    any = true;
                    AddF("SI_DiskHealth", () =>
                    {
                        var st = hs == 0 ? Loc.T("HealthOk") : hs == 1 ? Loc.T("HealthWarn") : hs == 2 ? Loc.T("HealthBad") : Loc.T("HealthNA");
                        var parts = new List<string> { st };
                        if (temp.HasValue && temp > 0) parts.Add(temp + " °C");
                        if (wear.HasValue && wear >= 0 && wear <= 100) parts.Add(Loc.F("DiskWear", wear));
                        if (hours.HasValue && hours > 0) parts.Add(Loc.F("DiskHours", hours));
                        return name + (kind.Length > 0 ? " (" + kind + ")" : "") + ": " + string.Join(", ", parts);
                    });
                }
            }
            if (!any) throw new InvalidOperationException();
        }
        catch
        {
            // запасной вариант: простой статус из Win32_DiskDrive
            foreach (var d in Q("Win32_DiskDrive"))
            {
                var model = S(d, "Model"); var status = S(d, "Status");
                if (model.Length == 0) continue;
                AddF("SI_DiskHealth", () => model + ": " + (status.Equals("OK", StringComparison.OrdinalIgnoreCase) ? Loc.T("HealthOk") : status.Length > 0 ? Loc.T("HealthWarn") : Loc.T("HealthNA")));
            }
        }

        // батарея (только если есть — ноутбуки и планшеты)
        try
        {
            var bat = Q("Win32_Battery").FirstOrDefault();
            if (bat != null)
            {
                int charge = (int)U(bat, "EstimatedChargeRemaining");
                bool onBattery = U(bat, "BatteryStatus") == 1;
                long? design = null, full = null;
                try
                {
                    using var s1 = new ManagementObjectSearcher(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData");
                    foreach (ManagementBaseObject o in s1.Get()) { design = L(o, "DesignedCapacity"); break; }
                    using var s2 = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
                    foreach (ManagementBaseObject o in s2.Get()) { full = L(o, "FullChargedCapacity"); break; }
                }
                catch { }
                AddF("SI_Battery", () =>
                {
                    var t = Loc.F("BatCharge", charge) + ", " + (onBattery ? Loc.T("BatOnBattery") : Loc.T("BatOnAC"));
                    if (design > 0 && full > 0) t += ", " + Loc.F("BatHealth", Math.Min(100, (int)Math.Round(100.0 * full.Value / design.Value)));
                    return t;
                });
            }
        }
        catch { }

        // разделы
        try
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                if (!dr.IsReady || dr.DriveType != DriveType.Fixed) continue;
                var letter = dr.Name.TrimEnd('\\');
                double free = dr.AvailableFreeSpace, total = dr.TotalSize;
                // подпись «Диск C:» собирается при отрисовке (ключ вида SI_Volume|C:)
                list.Add(new SysItem("SI_Volume|" + letter, () => Loc.F("SI_FreeOf", DiskSize(free), DiskSize(total))));
            }
        }
        catch { }

        // экраны
        try
        {
            var scr = System.Windows.Forms.Screen.AllScreens;
            if (scr.Length > 0)
                Add("SI_Screen", string.Join("  +  ", scr.Select(s => s.Bounds.Width + "×" + s.Bounds.Height)));
        }
        catch { }

        Cached = list;
        return list;
    }

    /// <summary>Подпись строки (учитывает ключи вида SI_Volume|C:).</summary>
    public static string Label(string key)
    {
        var i = key.IndexOf('|');
        if (i < 0) return Loc.T(key);
        return Loc.F(key.Substring(0, i), key.Substring(i + 1));
    }
}
