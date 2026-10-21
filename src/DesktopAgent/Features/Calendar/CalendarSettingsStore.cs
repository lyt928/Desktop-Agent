using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Calendar;

internal sealed record CalendarPreferences(bool ShowKoreanHolidays = true);

internal sealed class CalendarSettingsStore
{
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "calendar-settings.json");
    private readonly string path;

    internal CalendarSettingsStore(string? path = null) => this.path = path ?? DefaultPath;

    internal async Task<CalendarPreferences> LoadAsync() => await Task.Run(() =>
    {
        if (!File.Exists(path)) return new CalendarPreferences();
        return JsonSerializer.Deserialize<CalendarPreferences>(File.ReadAllText(path))
            ?? throw new InvalidDataException("캘린더 설정을 읽지 못했어요.");
    });

    internal async Task SaveAsync(CalendarPreferences preferences) => await Task.Run(() =>
    {
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("설정 경로가 잘못됐어요.");
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    });
}
