using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace BigFiles.Services;

/// <summary>Определяет, можно ли удалять файл: Green — можно, Yellow — осторожно, Red — нельзя.
/// Для каждого вердикта есть короткая причина (в таблицу, ключ S_*) и подробная (в панель внизу и в подсказку, ключ R_*).</summary>
public static class RiskClassifier
{
    private static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
    private static readonly ConcurrentDictionary<string, int> Neighbors = new ConcurrentDictionary<string, int>();

    private static readonly string[] SafeDirs =
    {
        @"\windows\temp\", @"\appdata\local\temp\", @"\softwaredistribution\download\", @"\windows\minidump\",
        @"\crashdumps\", @"\inetcache\", @"\deliveryoptimization\", @"\windows\logs\", @"\cache\",
        @"\code cache\", @"\gpucache\", @"\shadercache\", @"\d3dscache\", @"\temp\", @"\tmp\"
    };

    // Кэши и тяжёлые папки разработчиков/игр: восстанавливаются сами
    private static readonly string[] DevDirs =
    {
        @"\node_modules\", @"\.gradle\caches", @"\.nuget\packages", @"\pip\cache", @"\steamapps\shadercache",
        @"\crashpad", @"\cef\cache", @"\electron\cache"
    };

    private static readonly string[] PersonalDirs = { @"\documents\", @"\desktop\", @"\pictures\", @"\videos\", @"\music\" };

    /// <summary>Расширение → ключ причины (Doc, Media, ...).</summary>
    private static readonly Dictionary<string, string> PersonalExt = BuildPersonal();

    private static Dictionary<string, string> BuildPersonal()
    {
        var d = new Dictionary<string, string>();
        void Add(string[] exts, string key) { foreach (var x in exts) d[x] = key; }
        Add(new[] { ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".odt" }, "Doc");
        Add(new[] { ".jpg", ".jpeg", ".png", ".heic", ".raw", ".psd", ".mp4", ".mkv", ".avi", ".mov", ".mp3", ".wav", ".flac" }, "Media");
        Add(new[] { ".zip", ".rar", ".7z", ".iso", ".img", ".tar", ".gz" }, "Archive");
        Add(new[] { ".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".ova" }, "Vm");
        Add(new[] { ".kdbx", ".wallet", ".pfx", ".pem", ".key", ".p12", ".gpg" }, "Keys");
        Add(new[] { ".pst", ".ost" }, "Mail");
        Add(new[] { ".db", ".sqlite", ".mdf", ".bak" }, "Db");
        return d;
    }

    public static void ClearCache() => Neighbors.Clear();

    private static int CountNeighbors(string dir)
    {
        return Neighbors.GetOrAdd(dir, k =>
        {
            int c = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(k))
                {
                    var x = Path.GetExtension(f).ToLowerInvariant();
                    if (x == ".exe" || x == ".dll") { c++; if (c >= 3) break; }
                }
            }
            catch { }
            return c;
        });
    }

    /// <summary>Вердикт и ключ причины (Loc: S_&lt;ключ&gt; — коротко, R_&lt;ключ&gt; — подробно).</summary>
    public static (string Level, string Key) ClassifyKey(string path)
    {
        var p = path.ToLowerInvariant();
        var name = Path.GetFileName(p);
        var ext = Path.GetExtension(p);
        var dir = Path.GetDirectoryName(p) ?? "";

        if (name == "hiberfil.sys") return ("Red", "Hiber");
        if (name == "pagefile.sys" || name == "swapfile.sys") return ("Red", "Pagefile");
        if (p.Contains(@"\$recycle.bin\")) return ("Green", "Recycle");
        if (p.Contains(@"\system volume information\")) return ("Red", "SysVol");
        if (name.StartsWith("ntuser.dat", StringComparison.Ordinal) || name.StartsWith("usrclass.dat", StringComparison.Ordinal)) return ("Red", "NtUser");
        if (name.StartsWith("$", StringComparison.Ordinal) || name == "bootmgr" || name == "bcd") return ("Red", "FsMeta");
        if (name == "memory.dmp") return ("Green", "MemDmp");
        foreach (var s in SafeDirs) if (p.Contains(s)) return ("Green", "Temp");
        foreach (var s in DevDirs) if (p.Contains(s)) return ("Green", "Dev");
        if (p.StartsWith(Win + "\\", StringComparison.Ordinal)) return ("Red", "WinDir");
        if (p.Contains(@"\windows.old\")) return ("Yellow", "WinOld");
        if (ext == ".tmp" || ext == ".dmp" || ext == ".etl" || ext == ".log") return ("Green", "TmpLog");
        if (p.Contains(@"\program files")) return ("Yellow", "ProgFiles");
        if (ext == ".sys" || ext == ".dll" || ext == ".drv" || ext == ".exe") return ("Yellow", "Exe");
        if (PersonalExt.TryGetValue(ext, out var pk)) return ("Yellow", pk);
        foreach (var s in PersonalDirs) if (p.Contains(s)) return ("Yellow", "PersonalDir");
        if (p.Contains(@"\downloads\")) return ("Yellow", "Downloads");
        if (p.Contains(@"\appdata\roaming\")) return ("Yellow", "Roaming");
        if (p.Contains(@"\programdata\")) return ("Yellow", "ProgData");
        if (CountNeighbors(dir) >= 3) return ("Yellow", "Neighbors");
        return ("Yellow", "Unknown");
    }

    /// <summary>Подробная причина (как раньше).</summary>
    public static (string Level, string Reason) Classify(string path)
    {
        var (level, key) = ClassifyKey(path);
        return (level, Loc.T("R_" + key));
    }
}
