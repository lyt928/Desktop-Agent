using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopAgent.Character;

/// <summary>§12: whether the duck is pinned, and where (window top-left, physical screen pixels).</summary>
public sealed record DuckPlacePreferences(bool Pinned = false, int? X = null, int? Y = null);

/// <summary>Stores the pin state and place in %LOCALAPPDATA%/DesktopAgent/duck-place.json. Never throws to the caller.</summary>
public static class DuckPlace
{
    internal static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "duck-place.json");

    public static async Task<DuckPlacePreferences> LoadAsync(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            return await Task.Run(() => File.Exists(path)
                ? JsonSerializer.Deserialize<DuckPlacePreferences>(File.ReadAllText(path)) ?? new()
                : new DuckPlacePreferences());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static async Task SaveAsync(DuckPlacePreferences place, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(place));
                    File.Move(temporary, path, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the place is a convenience
    }
}
