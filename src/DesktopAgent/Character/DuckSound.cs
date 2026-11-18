using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopAgent.Character;

/// <summary>Volume is one of three steps (작게 · 보통 · 크게), stored as a percentage.</summary>
public sealed record DuckSoundPreferences(bool Enabled = true, int Volume = DuckSound.Medium);

/// <summary>
/// Short self-made 8-bit sounds for the moments the user must not miss (§8: timer end, calendar reminder).
/// Reactions and life moves stay silent. The caller decides quietness (focus mode, hidden duck).
/// Volume is applied by scaling the 16-bit samples, so no media player is needed.
/// </summary>
public static class DuckSound
{
    public const int Low = 30, Medium = 60, High = 100;
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "duck-sound.json");

    public static DuckSoundPreferences Preferences { get; private set; } = new();
    private static readonly Dictionary<string, byte[]> cache = new();
    private static SoundPlayer? playing; // kept alive until the next sound

    public static async Task LoadAsync(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Preferences = await Task.Run(() => File.Exists(path)
                ? Normalize(JsonSerializer.Deserialize<DuckSoundPreferences>(File.ReadAllText(path)) ?? new())
                : new DuckSoundPreferences());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Preferences = new(); }
    }

    public static async Task SaveAsync(DuckSoundPreferences preferences, string? path = null)
    {
        path ??= DefaultPath;
        preferences = Normalize(preferences);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(preferences));
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        });
        Preferences = preferences;
    }

    /// <summary>Plays the reaction's sound if it has one and sound is on. Never throws.</summary>
    public static void Play(DuckReaction reaction, bool force = false)
    {
        if (!DuckReactions.HasSound(reaction) || !Preferences.Enabled && !force) return;
        try
        {
            var wave = Scaled(Load(reaction == DuckReaction.TimerDone ? "timer.wav" : "reminder.wav"), Preferences.Volume / 100.0);
            playing?.Stop();
            playing = new SoundPlayer(new MemoryStream(wave));
            playing.Play();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private static DuckSoundPreferences Normalize(DuckSoundPreferences value) =>
        value with { Volume = value.Volume <= (Low + Medium) / 2 ? Low : value.Volume >= (Medium + High) / 2 ? High : Medium };

    private static byte[] Load(string name)
    {
        if (cache.TryGetValue(name, out var found)) return found;
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", name);
        if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException("소리 파일이 너무 큼");
        return cache[name] = File.ReadAllBytes(path);
    }

    // 16-bit PCM WAV only (our own files): find the data chunk and scale each sample.
    private static byte[] Scaled(byte[] wave, double volume)
    {
        if (wave.Length < 44 || wave[0] != 'R' || wave[8] != 'W' || BitConverter.ToInt16(wave, 34) != 16)
            throw new InvalidDataException("16비트 WAV가 아님");
        var copy = (byte[])wave.Clone();
        int offset = 12;
        while (offset + 8 <= copy.Length)
        {
            int size = BitConverter.ToInt32(copy, offset + 4);
            if (copy[offset] == 'd' && copy[offset + 1] == 'a' && copy[offset + 2] == 't' && copy[offset + 3] == 'a')
            {
                int end = Math.Min(copy.Length, offset + 8 + size);
                for (int i = offset + 8; i + 1 < end; i += 2)
                {
                    int sample = (int)Math.Round(BitConverter.ToInt16(copy, i) * volume);
                    BitConverter.TryWriteBytes(copy.AsSpan(i, 2), (short)Math.Clamp(sample, short.MinValue, short.MaxValue));
                }
                return copy;
            }
            offset += 8 + size + (size & 1);
        }
        throw new InvalidDataException("data 구간 없음");
    }
}
