using System;
using System.IO;

namespace DesktopAgent.Features.Todos;

internal static class TodoStoragePaths
{
    internal static string LegacyTodoPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "todos.json");
}
