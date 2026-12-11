using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BigFiles.Services;

public sealed class StatEntry
{
    public long Ticks { get; set; }
    public string Kind { get; set; } = "file";   // file | dup | uninstall | ram
    public long Bytes { get; set; }
    public int Count { get; set; }
}

/// <summary>Журнал: сколько BigFiles помог убрать. Хранится в %LocalAppData%\BigFiles\journal.json.</summary>
public static class StatsService
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BigFiles");
    private static readonly string FilePath = Path.Combine(Dir, "journal.json");
    private static readonly object Lock = new object();
    private static readonly JsonSerializerOptions Opt = new JsonSerializerOptions { WriteIndented = false };
    private const int MaxEntries = 5000;

    public static event Action Changed;

    /// <summary>Подписаться на очистки ОЗУ (вызывается один раз при запуске).</summary>
    public static void Init()
    {
        RamService.Cleaned += r => Add("ram", r.FreedBytes, 1);
    }

    public static List<StatEntry> Load()
    {
        lock (Lock) return LoadNoLock();
    }

    private static List<StatEntry> LoadNoLock()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<StatEntry>>(File.ReadAllText(FilePath), Opt) ?? new List<StatEntry>();
        }
        catch { }
        return new List<StatEntry>();
    }

    /// <summary>Добавить запись. Перед записью перечитываем файл — вдруг параллельно работает второй экземпляр BigFiles.</summary>
    public static void Add(string kind, long bytes, int count)
    {
        if (count <= 0 && bytes <= 0) return;
        try
        {
            lock (Lock)
            {
                var list = LoadNoLock();
                list.Add(new StatEntry { Ticks = DateTime.Now.Ticks, Kind = kind, Bytes = Math.Max(0, bytes), Count = Math.Max(0, count) });
                if (list.Count > MaxEntries) list = list.Skip(list.Count - MaxEntries).ToList();
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(list, Opt));
            }
            Changed?.Invoke();
        }
        catch { }
    }

    public static void Clear()
    {
        try { lock (Lock) { if (File.Exists(FilePath)) File.Delete(FilePath); } } catch { }
        Changed?.Invoke();
    }
}
