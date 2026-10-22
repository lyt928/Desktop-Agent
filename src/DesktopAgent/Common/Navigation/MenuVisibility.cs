using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Navigation;

public static class MenuVisibility
{
    private static readonly SemaphoreSlim gate = new(1, 1);
    private static HashSet<string> hidden = new(StringComparer.Ordinal);
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "menu-visibility.json");
    private static string settingsPath = DefaultPath;
    public static string? LoadError { get; private set; }
    public static event Action? Changed;
    public static bool IsVisible(string id) => !hidden.Contains(id);

    public static async Task LoadAsync(string path)
    {
        await gate.WaitAsync();
        try
        {
            settingsPath = path; hidden = new(StringComparer.Ordinal); LoadError = null;
            if (File.Exists(path))
            {
                try
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                    if (doc.RootElement.GetProperty("version").GetInt32() != 1) throw new JsonException();
                    var ids = doc.RootElement.GetProperty("hiddenFeatureIds");
                    if (ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() > 256) throw new JsonException();
                    var known = FeatureCatalog.Groups.SelectMany(g => g.Entries).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var id in ids.EnumerateArray())
                    {
                        if (id.ValueKind != JsonValueKind.String) throw new JsonException();
                        if (known.Contains(id.GetString()!)) hidden.Add(id.GetString()!);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
                { hidden.Clear(); LoadError = "메뉴 설정을 불러오지 못했습니다. 모든 항목을 표시하고 있습니다."; }
            }
        }
        finally { gate.Release(); }
        Changed?.Invoke();
    }

    public static Task SetVisibleAsync(string id, bool visible)
    {
        if (!FeatureCatalog.Groups.Any(g => g.Entries.Any(f => f.Id == id))) throw new ArgumentException("알 수 없는 메뉴 항목입니다.");
        return SaveAsync(next => { if (visible) next.Remove(id); else next.Add(id); });
    }
    public static Task ShowAllAsync() => SaveAsync(next => next.Clear());
    private static async Task SaveAsync(Action<HashSet<string>> change)
    {
        await gate.WaitAsync(); string? temporary = null;
        try
        {
            var next = new HashSet<string>(hidden, StringComparer.Ordinal); change(next);
            string path = Path.GetFullPath(settingsPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await Task.Run(() => {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { JsonSerializer.Serialize(output, new { version = 1, hiddenFeatureIds = next.OrderBy(x => x).ToArray() }); output.Flush(true); }
                File.Move(temporary, path, true);
            });
            temporary = null; hidden = next; LoadError = null;
        }
        finally
        {
            if (temporary is not null) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            gate.Release();
        }
        Changed?.Invoke();
    }
}
