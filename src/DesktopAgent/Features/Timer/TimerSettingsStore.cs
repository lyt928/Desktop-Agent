using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Timer;

public sealed record TimerPreferences(int FocusMinutes = 0, int BreakMinutes = 0, int ExtraRepeats = 0,
    bool LongBreakEnabled = true, int LongBreakMinutes = 0, int CountdownSeconds = 0)
{
    public TimerPreferences Normalize() => this with {
        FocusMinutes = Math.Clamp(FocusMinutes, 0, 5999), BreakMinutes = Math.Clamp(BreakMinutes, 0, 5999),
        ExtraRepeats = Math.Clamp(ExtraRepeats, 0, 99), LongBreakMinutes = Math.Clamp(LongBreakMinutes, 0, 5999),
        CountdownSeconds = Math.Clamp(CountdownSeconds, 0, 359999) };
}

public sealed class TimerSettingsStore
{
    private readonly string path;
    private Task pending = Task.CompletedTask;
    public string? Error { get; private set; }
    public TimerSettingsStore(string path) => this.path = path;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "timer-settings.json");
    public Task<TimerPreferences> LoadAsync() => Task.Run(() => {
        try {
            Error = null;
            return File.Exists(path) ? (JsonSerializer.Deserialize<TimerPreferences>(File.ReadAllText(path))
                ?? new TimerPreferences()).Normalize() : new TimerPreferences();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
            Error = "설정을 읽지 못해 기본값으로 열었습니다.";
            return new TimerPreferences();
        }
    });
    // Calls originate on the UI thread; serialized worker tasks keep disk IO off it.
    public Task SaveAsync(TimerPreferences preferences)
    {
        var previous = pending;
        pending = Task.Run(async () => {
            await previous.ConfigureAwait(false);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(preferences.Normalize())).ConfigureAwait(false);
                File.Move(temp, path, true);
                Error = null;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Error = "설정을 저장하지 못했습니다. 이번 실행에서는 계속 사용할 수 있습니다.";
            } finally {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        });
        return pending;
    }
    public Task FlushAsync() => pending;
}
