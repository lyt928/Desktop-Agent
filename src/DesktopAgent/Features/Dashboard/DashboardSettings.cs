using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Dashboard;

public sealed record DashboardShortcut(string Id, string Name, string Url);

/// <summary>Tile visibility and user-chosen shortcuts. Order and auto-open settings arrive in later steps.</summary>
public sealed class DashboardSettings
{
    public static readonly string[] Tiles = { "todos", "weather", "pc", "pending", "next-event", "holiday", "shortcuts" };
    public const int MaxShortcuts = 8;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "dashboard.json");

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string path;
    private HashSet<string> hidden = new(StringComparer.Ordinal);
    private List<DashboardShortcut> shortcuts = new();

    public DashboardSettings(string? path = null) => this.path = Path.GetFullPath(path ?? DefaultPath);
    public string? LoadError { get; private set; }
    public IReadOnlyCollection<string> HiddenTiles => hidden;
    public IReadOnlyList<DashboardShortcut> Shortcuts => shortcuts;

    public async Task LoadAsync()
    {
        await gate.WaitAsync();
        try
        {
            hidden = new(StringComparer.Ordinal); shortcuts = new(); LoadError = null;
            if (!File.Exists(path)) return;
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                var root = doc.RootElement;
                if (root.GetProperty("version").GetInt32() != 1) throw new JsonException();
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
            { hidden.Clear(); shortcuts.Clear(); LoadError = "대시보드 설정을 불러오지 못해 기본값으로 표시합니다."; }
        }
        finally { gate.Release(); }
    }

    public Task<bool> SetTileVisibleAsync(string tile, bool visible)
    {
        if (!Tiles.Contains(tile)) return Task.FromResult(false);
        return SaveAsync((h, _) => { if (visible) h.Remove(tile); else h.Add(tile); });
    }

    /// <summary>Returns an error message, or null when the shortcut was saved.</summary>
    public async Task<string?> AddShortcutAsync(string? name, string? url)
    {
        if (TryNormalize(name, url, out var cleanName, out var cleanUrl) is string error) return error;
        if (shortcuts.Count >= MaxShortcuts) return $"바로가기는 {MaxShortcuts}개까지 둘 수 있습니다.";
        bool saved = await SaveAsync((_, s) => { if (s.Count < MaxShortcuts) s.Add(new DashboardShortcut(Guid.NewGuid().ToString("N"), cleanName, cleanUrl)); });
        return saved ? null : "바로가기를 저장하지 못했습니다.";
    }

    public Task<bool> RemoveShortcutAsync(string id) => SaveAsync((_, s) => s.RemoveAll(x => x.Id == id));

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

    private async Task<bool> SaveAsync(Action<HashSet<string>, List<DashboardShortcut>> change)
    {
        await gate.WaitAsync(); string? temporary = null;
        try
        {
            var nextHidden = new HashSet<string>(hidden, StringComparer.Ordinal);
            var nextShortcuts = new List<DashboardShortcut>(shortcuts);
            change(nextHidden, nextShortcuts);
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
                        shortcuts = nextShortcuts.Select(s => new { id = s.Id, name = s.Name, url = s.Url }).ToArray()
                    });
                    output.Flush(true);
                }
                File.Move(target, path, true);
            });
            temporary = null; hidden = nextHidden; shortcuts = nextShortcuts; LoadError = null;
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
