namespace BigFiles.Services;

public static class AppInfo
{
    /// <summary>Версия программы (показывается в настройках; от неё зависит окно «Что нового»).</summary>
    public const string Version = "1.3000";

    public const string TelegramUrl = "https://t.me/bbangletg";

    /// <summary>
    /// Ссылка на файл version.json для проверки обновлений, например
    /// https://raw.githubusercontent.com/ИМЯ/РЕПО/main/version.json
    /// Содержимое: { "version": "1.2600", "url": "https://ссылка-на-скачивание" }
    /// Пока пусто — проверка не настроена, кнопка ведёт в Telegram-канал.
    /// </summary>
    public const string UpdateUrl = "";
}
