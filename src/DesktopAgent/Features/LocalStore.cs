using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DesktopAgent.Features;

internal static class LocalStore
{
    internal static string LegacyTodoPath => Path.Combine(Folder, "todos.json");
    private static string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent");

    public static List<T> Load<T>(string name)
    {
        var path = Path.Combine(Folder, name + ".json");
        if (!File.Exists(path)) return new List<T>();
        return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path)) ?? new List<T>();
    }

    public static void Save<T>(string name, List<T> items)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name + ".json");
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(items));
        File.Move(temp, path, true);
    }
}
