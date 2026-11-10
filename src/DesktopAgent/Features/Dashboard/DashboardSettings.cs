using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Dashboard;

public sealed record DashboardShortcut(string Id, string Name, string Url);

/// <summary>Tile order and visibility (sizes are fixed) plus user-chosen shortcuts.</summary>
public sealed class DashboardSettings
{
    public static readonly string[] Tiles = { "todos", "weather", "pc", "pending", "next-event", "timer", "holiday", "news", "shortcuts" };
    /// <summary>Off until the user turns them on (news: user decision 2026-11-11).</summary>
    public static readonly string[] DefaultHidden = { "news" };
    /// <summary>Tiles that existed before files recorded an order (i.e. which tiles the user had seen).</summary>
    private static readonly string[] LegacyTiles = { "todos", "weather", "pc", "pending", "next-event", "holiday", "shortcuts" };
    public const int MaxShortcuts = 8;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "dashboard.json");

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string path;
    private HashSet<string> hidden = new(DefaultHidden, StringComparer.Ordinal);
    private List<string> order = Tiles.ToList();
    private List<DashboardShortcut> shortcuts = new();

    public DashboardSettings(string? path = null) => this.path = Path.GetFullPath(path ?? DefaultPath);
    public string? LoadError { get; private set; }
    public IReadOnlyCollection<string> HiddenTiles => hidden;
    public IReadOnlyList<string> Order => order;
    public IReadOnlyList<DashboardShortcut> Shortcuts => shortcuts;

    public async Task LoadAsync()
    {
        await gate.WaitAsync();
        try
        {
            hidden = new(DefaultHidden, StringComparer.Ordinal); order = Tiles.ToList(); shortcuts = new(); LoadError = null;
            if (!File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                var root = doc.RootElement;
                if (root.GetProperty("version").GetInt32() != 1) throw new JsonException();
                // A tile the saved file never knew about starts with its default; a known tile follows the file.
                var saved = root.TryGetProperty("order", out var orderList)
                    ? orderList.EnumerateArray().Select(k => k.GetString()).OfType<string>().ToList()
                    : LegacyTiles.ToList();
                var known = saved.ToHashSet(StringComparer.Ordinal);
                order = NormalizeOrder(saved);
                hidden = new(DefaultHidden.Where(t => !known.Contains(t)), StringComparer.Ordinal);
                foreach (var id in root.GetProperty("hiddenTiles").EnumerateArray())
                    if (id.GetString() is string tile && Tiles.Contains(tile)) hidden.Add(tile);
                foreach (var item in root.GetProperty("shortcuts").EnumerateArray().Take(MaxShortcuts))
                {
                    string id = item.GetProperty("id").GetString() ?? throw new JsonException();
                    if (TryNormalize(item.GetProperty("name").GetString(), item.GetProperty("url").GetString(), out var name, out var url) == null &&
                        shortcuts.All(s => s.Id != id))
                        shortcuts.Add(new DashboardShortcut(id, name, url));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            { hidden = new(DefaultHidden, StringComparer.Ordinal); order = Tiles.ToList(); shortcuts.Clear(); LoadError = "대시보드 설정을 불러오지 못해 기본값으로 표시합니다."; }
        }
        finally { gate.Release(); }
    }

    public Task<bool> SetTileVisibleAsync(string tile, bool visible)
    {
        if (!Tiles.Contains(tile)) return Task.FromResult(false);
        return SaveAsync((h, _, _) => { if (visible) h.Remove(tile); else h.Add(tile); });
    }

    /// <summary>Saves the edit screen's order and on/off state. Unknown ids are dropped, missing tiles keep a place at the end.</summary>
    public Task<bool> SaveLayoutAsync(IEnumerable<string> newOrder, IEnumerable<string> newHidden)
    {
        var cleanOrder = NormalizeOrder(newOrder);
        var cleanHidden = newHidden.Where(Tiles.Contains).ToHashSet(StringComparer.Ordinal);
        return SaveAsync((h, o, _) => { h.Clear(); h.UnionWith(cleanHidden); o.Clear(); o.AddRange(cleanOrder); });
    }

    /// <summary>"기본값으로": default order, only the default-off tiles hidden. Shortcuts are the user's data and stay.</summary>
    public Task<bool> ResetLayoutAsync() => SaveLayoutAsync(Tiles, DefaultHidden);

    internal static List<string> NormalizeOrder(IEnumerable<string> saved)
    {
        var result = saved.Where(Tiles.Contains).Distinct(StringComparer.Ordinal).ToList();
        result.AddRange(Tiles.Where(t => !result.Contains(t)));
        return result;
    }

    /// <summary>Returns an error message, or null when the shortcut was saved.</summary>
    public async Task<string?> AddShortcutAsync(string? name, string? url)
    {
        if (TryNormalize(name, url, out var cleanName, out var cleanUrl) is string error) return error;
        if (shortcuts.Count >= MaxShortcuts) return $"바로가기는 {MaxShortcuts}개까지 둘 수 있습니다.";
        bool saved = await SaveAsync((_, _, s) => { if (s.Count < MaxShortcuts) s.Add(new DashboardShortcut(Guid.NewGuid().ToString("N"), cleanName, cleanUrl)); });
        return saved ? null : "바로가기를 저장하지 못했습니다.";
    }

    public Task<bool> RemoveShortcutAsync(string id) => SaveAsync((_, _, s) => s.RemoveAll(x => x.Id == id));

    /// <summary>Only plain http/https addresses without embedded credentials are accepted.</summary>
    internal static string? TryNormalize(string? name, string? url, out string cleanName, out string cleanUrl)
    {
        cleanName = ""; cleanUrl = "";
        string raw = (url ?? "").Trim();
        if (raw.Length == 0) return "주소를 입력하세요.";
        if (!raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
        if (raw.Length > 2048 || !Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            return "http 또는 https 웹 주소만 등록할 수 있습니다.";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "아이디·비밀번호가 들어 있는 주소는 등록할 수 없습니다.";
        string label = (name ?? "").Trim();
        if (label.Length == 0) label = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        if (label.Length > 40) return "이름은 40자 이내로 입력하세요.";
        cleanName = label; cleanUrl = uri.AbsoluteUri;
        return null;
    }

    private async Task<bool> SaveAsync(Action<HashSet<string>, List<string>, List<DashboardShortcut>> change)
    {
        await gate.WaitAsync(); string? temporary = null;
        try
        {
            var nextHidden = new HashSet<string>(hidden, StringComparer.Ordinal);
            var nextOrder = new List<string>(order);
            var nextShortcuts = new List<DashboardShortcut>(shortcuts);
            change(nextHidden, nextOrder, nextShortcuts);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string target = temporary;
            await Task.Run(() =>
            {
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, new
                    {
                        version = 1,
                        hiddenTiles = nextHidden.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                        order = nextOrder.ToArray(),
                        shortcuts = nextShortcuts.Select(s => new { id = s.Id, name = s.Name, url = s.Url }).ToArray()
                    });
                    output.Flush(true);
                }
                File.Move(target, path, true);
            });
            temporary = null; hidden = nextHidden; order = nextOrder; shortcuts = nextShortcuts; LoadError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            if (temporary is not null) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            gate.Release();
        }
    }
}
