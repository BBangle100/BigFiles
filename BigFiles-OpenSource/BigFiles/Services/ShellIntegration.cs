using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BigFiles.Services;

/// <summary>Пункт «Удалить со следами» в контекстном меню Проводника для .exe и ярлыков (.lnk). Только для текущего пользователя, права администратора не нужны.</summary>
public static class ShellIntegration
{
    private const string Verb = "BigFilesUninstall";

    private static readonly string[] Targets =
    {
        @"Software\Classes\SystemFileAssociations\.exe\shell\",
        @"Software\Classes\SystemFileAssociations\.lnk\shell\",
        @"Software\Classes\lnkfile\shell\",
        @"Software\Classes\exefile\shell\",
    };

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>Привести реестр в соответствие с настройкой (вызывается при запуске и при смене языка/настройки).</summary>
    public static void Apply()
    {
        if (App.Cfg.ShellMenu) Register(); else Unregister();
    }

    private static void Register()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var icon = EnsureIconFile() ?? (exe + ",0");
            foreach (var t in Targets)
            {
                using var k = Registry.CurrentUser.CreateSubKey(t + Verb);
                k.SetValue("", Loc.T("ShellMenuText"));
                k.SetValue("MUIVerb", Loc.T("ShellMenuText"));
                k.SetValue("Icon", icon);
                using var c = k.CreateSubKey("command");
                c.SetValue("", "\"" + exe + "\" --uninstall \"%1\"");
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);   // SHCNE_ASSOCCHANGED
        }
        catch { }
    }

    /// <summary>Кладём иконку приложения в постоянную папку, чтобы Проводник всегда находил её (не зависит от места exe).</summary>
    private static string EnsureIconFile()
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BigFiles");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "BigFiles.ico");
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/BigFiles.ico"));
            if (res == null) return null;
            using (var src = res.Stream)
            using (var ms = new System.IO.MemoryStream())
            {
                src.CopyTo(ms);
                var bytes = ms.ToArray();
                if (!System.IO.File.Exists(path) || new System.IO.FileInfo(path).Length != bytes.Length)
                    System.IO.File.WriteAllBytes(path, bytes);
            }
            return path;
        }
        catch { return null; }
    }

    private static void Unregister()
    {
        try
        {
            foreach (var t in Targets) Registry.CurrentUser.DeleteSubKeyTree(t + Verb, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }
}
