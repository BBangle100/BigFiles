using System;
using System.Collections.Generic;
using System.IO;

namespace BigFiles.Services;

/// <summary>Список исключений: файлы и папки, которые никогда не показываются в результатах.</summary>
public static class ExclusionService
{
    private static List<string> Items
    {
        get
        {
            if (App.Cfg.Exclusions == null) App.Cfg.Exclusions = new List<string>();
            return App.Cfg.Exclusions;
        }
    }

    private static string Norm(string p) => (p ?? "").Trim().TrimEnd('\\', '/');

    public static string[] Snapshot()
    {
        var r = new List<string>();
        foreach (var x in Items) { var n = Norm(x); if (n.Length > 0) r.Add(n); }
        return r.ToArray();
    }

    public static bool IsExcluded(string path)
    {
        foreach (var e in Snapshot())
            if (string.Equals(path, e, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(e + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>true — добавлено (не было в списке).</summary>
    public static bool Add(string path)
    {
        var n = Norm(path);
        if (n.Length == 0) return false;
        foreach (var x in Items) if (string.Equals(Norm(x), n, StringComparison.OrdinalIgnoreCase)) return false;
        Items.Add(n);
        return true;
    }

    public static void Remove(string path)
    {
        Items.RemoveAll(x => string.Equals(Norm(x), Norm(path), StringComparison.OrdinalIgnoreCase));
    }
}
