using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace BigFiles.Services;

public sealed class Settings
{
    public string Theme { get; set; } = "system";      // system | dark | light | custom
    public string Bg { get; set; } = "#0F1115";
    public string Card { get; set; } = "#171A21";
    public string Text { get; set; } = "#E6E8EE";
    public string Accent { get; set; } = "#4C8DFF";
    public bool Autostart { get; set; }
    public bool StartMinimized { get; set; }
    public bool AutoScan { get; set; }
    public double MinMb { get; set; } = 100;
    public bool OnlyHidden { get; set; } = true;
    public string DefaultPath { get; set; } = "";
    public bool ConfirmDelete { get; set; } = true;
    public int RecentDays { get; set; } = 3;
    public string Language { get; set; } = "";         // "" (по системе) | ru | en
    public bool RamAutoPercent { get; set; }            // автоочистка ОЗУ по порогу загрузки
    public int RamPercent { get; set; } = 80;
    public bool RamAutoInterval { get; set; }           // автоочистка ОЗУ по таймеру
    public int RamIntervalMin { get; set; } = 20;
    public bool ShowTray { get; set; } = true;          // значок в трее
    public bool CloseToTray { get; set; } = true;       // крестик сворачивает в трей
    public bool TrayHintShown { get; set; }
    public bool ShellMenu { get; set; } = true;         // пункт «Удалить со следами» в меню Проводника
    public bool SysExpanded { get; set; }               // «О системе»: показан полный список
    public string LastSeenVersion { get; set; } = "";   // для окна «Что нового»
    public long LastUpdateCheck { get; set; }           // ticks последней автопроверки обновлений
    public bool Notifications { get; set; } = true;     // уведомления Windows
    public bool NotifyRam { get; set; } = true;
    public bool NotifyDisk { get; set; } = true;
    public int DiskAlertPercent { get; set; } = 90;
    public bool Mica { get; set; } = true;              // эффект Mica (Windows 11 22H2+)
    public bool Animations { get; set; } = true;        // плавные анимации окон и кнопок
    public bool Snow { get; set; }                      // снегопад на фоне главного окна
    public int SnowIntensity { get; set; } = 40;        // 1..100
    public int SnowWind { get; set; }                   // -100..100 (минус — влево, плюс — вправо)
    public bool GameModeOn { get; set; }                // игровой режим включён
    public long GameSince { get; set; }                 // ticks включения
    public string GamePrevPlan { get; set; } = "";      // схема питания до игрового режима
    public string GameTempPlan { get; set; } = "";      // схема, созданная BigFiles (удалим при выключении)
    public bool GameRam { get; set; } = true;
    public bool GamePlan { get; set; } = true;
    public List<string> Exclusions { get; set; } = new List<string>();
}

public static class SettingsService
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BigFiles");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opt) ?? new Settings();
                if (cfg.Exclusions == null) cfg.Exclusions = new List<string>();
                return cfg;
            }
        }
        catch { }
        return new Settings();
    }

    public static void Save(Settings s)
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Opt)); } catch { }
    }

    public static void Reset()
    {
        try { File.Delete(FilePath); } catch { }
    }

    public static bool GetAutostart()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("BigFiles") != null; }
        catch { return false; }
    }

    public static void SetAutostart(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (k == null) return;
            if (on) k.SetValue("BigFiles", "\"" + Environment.ProcessPath + "\" --autostart");
            else k.DeleteValue("BigFiles", false);
        }
        catch { }
    }
}
