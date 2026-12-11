using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace BigFiles.Services;

public enum UpdateState { NotConfigured, UpToDate, Available, Failed }

public sealed class UpdateResult
{
    public UpdateState State;
    public string Version = "";
    public string Url = "";
}

public sealed class UpdateInfo
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>Проверка обновлений по version.json (см. AppInfo.UpdateUrl).</summary>
public static class UpdateService
{
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task<UpdateResult> CheckAsync()
    {
        if (string.IsNullOrWhiteSpace(AppInfo.UpdateUrl))
            return new UpdateResult { State = UpdateState.NotConfigured };
        try
        {
            var json = await Http.GetStringAsync(AppInfo.UpdateUrl).ConfigureAwait(false);
            var info = JsonSerializer.Deserialize<UpdateInfo>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (info == null || !System.Version.TryParse(info.Version, out var nv) || !System.Version.TryParse(AppInfo.Version, out var cv))
                return new UpdateResult { State = UpdateState.Failed };
            return new UpdateResult
            {
                State = nv > cv ? UpdateState.Available : UpdateState.UpToDate,
                Version = info.Version,
                Url = info.Url ?? ""
            };
        }
        catch { return new UpdateResult { State = UpdateState.Failed }; }
    }

    /// <summary>Тихая проверка при запуске — не чаще раза в сутки. Если есть новая версия — уведомление в трее.</summary>
    public static async void StartupCheck()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(AppInfo.UpdateUrl)) return;
            var last = new DateTime(App.Cfg.LastUpdateCheck > 0 ? App.Cfg.LastUpdateCheck : DateTime.MinValue.Ticks);
            if ((DateTime.Now - last).TotalHours < 24) return;

            var r = await CheckAsync();
            if (r.State == UpdateState.Failed) return;
            App.Cfg.LastUpdateCheck = DateTime.Now.Ticks;
            SettingsService.Save(App.Cfg);
            if (r.State == UpdateState.Available)
                TrayService.Notify("BigFiles", Loc.F("UpdBalloon", r.Version));
        }
        catch { }
    }
}
