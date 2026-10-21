using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed record StorageCategory(string Id, string Name);
public sealed class StorageRegistration
{
    public string Root { get; set; } = "";
    public List<StorageItem> Members { get; set; } = new();
    public List<string> Categories { get; set; } = new();
    public Dictionary<string, List<string>> CategoryExclusions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public sealed class StorageData
{
    public int Version { get; set; } = 1;
    public List<StorageCategory> Categories { get; set; } = new();
    public List<StorageRegistration> Registrations { get; set; } = new();
    public List<string> Exclusions { get; set; } = new();
    public DateTime? LastRefreshUtc { get; set; }
    public string RefreshSummary { get; set; } = "아직 갱신하지 않았습니다.";
    public Dictionary<string, DateTime> AddedUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

// Commit a fully flushed sibling file atomically. A crash before replacement leaves the old document intact.
public sealed class StorageRepository(string path, Action? beforeReplace = null)
{
    private string? loadedText;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "storage.json");
    public StorageData Load()
    {
        if (!File.Exists(path)) return new();
        loadedText = File.ReadAllText(path);
        var data = JsonSerializer.Deserialize<StorageData>(loadedText) ?? throw new IOException("창고 저장 정보가 비어 있습니다.");
        if (data.Version != 1 || data.Categories is null || data.Registrations is null || data.Exclusions is null || data.AddedUtc is null ||
            data.Categories.Any(x => x is null || string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Name)) ||
            data.Categories.Select(x => x.Id).Distinct().Count() != data.Categories.Count ||
            data.Registrations.Any(x => x is null || x.Members is null || x.Categories is null || x.CategoryExclusions is null || x.Members.Any(m => m is null)))
            throw new IOException("지원하지 않거나 손상된 창고 저장 정보입니다. 원본 저장 파일을 보존했습니다.");
        foreach (var r in data.Registrations)
        {
            StorageScanner.Normalize(r.Root);
            foreach (var m in r.Members)
            {
                StorageScanner.Normalize(m.Path);
                if (!StorageSession.Within(m.Path, r.Root)) throw new IOException("등록 범위를 벗어난 저장 항목입니다.");
            }
            if (r.Categories.Any(c => !data.Categories.Any(category => category.Id == c))) throw new IOException("알 수 없는 분류 연결입니다.");
            foreach (var excluded in r.CategoryExclusions)
            {
                StorageScanner.Normalize(excluded.Key);
                if (excluded.Value is null || excluded.Value.Any(c => !data.Categories.Any(category => category.Id == c))) throw new IOException("손상된 분류 제외 정보입니다.");
            }
        }
        foreach (string excluded in data.Exclusions) StorageScanner.Normalize(excluded);
        foreach (string added in data.AddedUtc.Keys) StorageScanner.Normalize(added);
        data.AddedUtc = new(data.AddedUtc, StringComparer.OrdinalIgnoreCase);
        return data;
    }
    public void Save(StorageData data)
    {
        if (data.Registrations.Any(r => StorageSession.Within(Path.GetFullPath(path), r.Root)))
            throw new IOException("앱 저장소를 포함하는 폴더는 등록할 수 없습니다. 원본 밖에 로컬 저장 정보를 보관해야 합니다.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Prevent two running app instances from silently overwriting each other's registrations.
        using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if ((File.Exists(path) ? File.ReadAllText(path) : null) != loadedText)
            throw new IOException("다른 실행에서 창고 정보가 변경되었습니다. 창고를 다시 시작하세요.");
        string temporary = path + ".pending-" + Guid.NewGuid().ToString("N");
        string serialized = JsonSerializer.Serialize(data);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(serialized);
                stream.Write(bytes);
                stream.Flush(true);
            }
            beforeReplace?.Invoke();
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            loadedText = serialized;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public sealed partial class StorageSession
{
    private StorageData data = new();
    private readonly StorageRepository? repository;
    private readonly SemaphoreSlim gate = new(1, 1);
    private long revision;
    public DateTime? LastRefreshUtc => data.LastRefreshUtc;
    public string RefreshSummary => data.RefreshSummary;
    public string? LoadError { get; private set; }
    public event Action<bool, string>? SaveCompleted;
    public int ObserverErrors { get; private set; }
    private void NotifySaved(bool success, string message)
    {
        if (SaveCompleted is null) return;
        foreach (Action<bool, string> observer in SaveCompleted.GetInvocationList())
        {
            try { observer(success, message); }
            catch (Exception) { ObserverErrors++; }
        }
    }
    public StorageSession(StorageRepository? repository = null) => this.repository = repository;
    public IReadOnlyList<StorageCategory> Categories => data.Categories.ToArray();
    public IReadOnlyList<StorageItem> Items => Query();
    public DateTime? AddedAt(string path) => data.AddedUtc.TryGetValue(path, out var time) ? time : null;
    public string CategoryNames(string path)
    {
        var ids = data.Registrations.SelectMany(r => r.Members.Where(i => Same(i.Path, path) && Included(r, i)).SelectMany(i => Classes(r, i))).Distinct();
        string names = string.Join(", ", data.Categories.Where(c => ids.Contains(c.Id)).Select(c => c.Name));
        return names.Length > 0 ? names : "미분류";
    }
    public async Task LoadAsync()
    {
        await gate.WaitAsync();
        try { if (repository is not null) data = await Task.Run(repository.Load); LoadError = null; revision++; }
        catch (Exception ex) { LoadError = "저장 정보 읽기 실패 · 변경을 잠갔습니다. " + ex.Message; }
        finally { gate.Release(); }
    }
    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static bool Within(string path, string root) => Same(path, root) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    private bool Included(StorageRegistration r, StorageItem item) => !data.Exclusions.Any(e => Within(item.Path, e) && !(!Same(r.Root, e) && Within(r.Root, e)));
    private IEnumerable<string> Classes(StorageRegistration r, StorageItem item) => r.Categories.Where(c =>
        !r.CategoryExclusions.Any(e => Within(item.Path, e.Key) && e.Value.Contains(c)));
    public IReadOnlyList<StorageItem> Query(string? category = null, string format = "구조")
    {
        var entries = data.Registrations.SelectMany(r => r.Members.Where(i => Included(r, i)).Select(i => (Item: i, Classes: Classes(r, i))));
        return entries.GroupBy(x => x.Item.Path, StringComparer.OrdinalIgnoreCase)
            .Where(g => category is null || (category == "" ? !g.SelectMany(x => x.Classes).Any() : g.Any(x => x.Classes.Contains(category))))
            .Select(g => g.First().Item).Where(i => Matches(i, format)).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static bool Matches(StorageItem item, string format)
    {
        if (format == "구조") return true;
        if (format == "폴더") return item.IsDirectory;
        if (item.IsDirectory) return false;
        string ext = Path.GetExtension(item.Path).ToLowerInvariant();
        string kind = ext == ".pdf" ? "PDF" : ext is ".doc" or ".docx" ? "Word" :
            ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".ico" or ".svg" ? "이미지" : "기타";
        return format == "전체 파일" || format == kind;
    }
    private Task MutateAsync(Action<StorageData> change) => MutateAsync(d => { change(d); return Task.CompletedTask; });
    private async Task MutateAsync(Func<StorageData, Task> change, CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            if (LoadError is not null) throw new IOException(LoadError);
            var next = JsonSerializer.Deserialize<StorageData>(JsonSerializer.Serialize(data))!;
            await change(next);
            // Optional metadata: old version-1 files load with unknown dates, never invented import times.
            next.AddedUtc = new(next.AddedUtc, StringComparer.OrdinalIgnoreCase);
            var before = data.Registrations.SelectMany(r => r.Members.Where(i => Included(r, i))).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var active = next.Registrations.SelectMany(r => r.Members.Where(i => !next.Exclusions.Any(e => Within(i.Path, e) && !(!Same(r.Root,e) && Within(r.Root,e)))))
                .Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            DateTime importedUtc = DateTime.UtcNow;
            foreach (string path in active.Where(p => !before.Contains(p))) next.AddedUtc[path] = importedUtc;
            foreach (string path in next.AddedUtc.Keys.Where(p => !active.Contains(p)).ToArray()) next.AddedUtc.Remove(path);
            token.ThrowIfCancellationRequested();
            if (repository is not null) await Task.Run(() => repository.Save(next));
            data = next;
            revision++;
            NotifySaved(true, "로컬 저장 완료");
        }
        catch (Exception ex) { NotifySaved(false, ex.Message); throw; }
        finally { gate.Release(); }
    }
    public Task RegisterAsync(ScanResult result, IEnumerable<string> roots, string? category = null) => MutateAsync(next =>
    {
        if (result.Cancelled || result.Limited) throw new InvalidOperationException("취소/제한된 조회는 등록하지 않습니다.");
        foreach (var raw in roots)
        {
            string root;
            try { root = StorageScanner.Normalize(raw); }
            catch (ArgumentException) { continue; }
            var members = result.Items.Where(i => i.Accessible && Within(i.Path, root)).ToList();
            if (members.Count == 0) continue;
            var r = next.Registrations.FirstOrDefault(r => Same(r.Root, root));
            if (r is null) { r = new() { Root = root }; next.Registrations.Add(r); }
            r.Members = r.Members.Concat(members).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
            next.Exclusions.RemoveAll(e => Same(e, root));
            if (!string.IsNullOrEmpty(category))
            {
                if (!next.Categories.Any(c => c.Id == category)) throw new InvalidOperationException("분류를 찾을 수 없습니다.");
                if (!r.Categories.Contains(category)) r.Categories.Add(category);
                foreach (var e in r.CategoryExclusions.Values) e.Remove(category);
            }
        }
    });
    // In-memory compatibility for isolated UI fixtures only; production commits are asynchronous.
    public void Add(ScanResult result)
    {
        if (repository is not null) throw new InvalidOperationException("영구 등록은 RegisterAsync를 사용하세요.");
        RegisterAsync(result, result.Items.Where(i => i.Accessible).Select(i => i.Path)).GetAwaiter().GetResult();
    }
    public Task CreateCategoryAsync(string name) => MutateAsync(d => d.Categories.Add(new(Guid.NewGuid().ToString("N"), ValidName(d, name))));
    private static string ValidName(StorageData d, string name, string? id = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40 || name is "전체" or "미분류" || d.Categories.Any(c => c.Id != id && Same(c.Name, name)))
            throw new InvalidOperationException("분류 이름은 1~40자로, 전체·미분류와 중복 이름을 제외하세요.");
        return name;
    }
    public Task RenameCategoryAsync(string id, string name) => MutateAsync(d =>
    {
        int index = d.Categories.FindIndex(c => c.Id == id);
        if (index < 0) throw new InvalidOperationException("분류를 선택하세요.");
        d.Categories[index] = new(id, ValidName(d, name, id));
    });
    public Task DeleteCategoryAsync(string id) => MutateAsync(d =>
    {
        d.Categories.RemoveAll(c => c.Id == id);
        foreach (var r in d.Registrations) { r.Categories.Remove(id); foreach (var e in r.CategoryExclusions.Values) e.Remove(id); }
    });
    public Task AssignAsync(StorageItem item, string category) => RegisterAsync(new(Items.Where(i => Within(i.Path, item.Path)).ToArray(), false, false), new[] { item.Path }, category);
    public Task RemoveCategoryAsync(StorageItem item, string category) => MutateAsync(d =>
    {
        foreach (var r in d.Registrations)
        {
            if (Same(r.Root, item.Path)) r.Categories.Remove(category);
            if (!r.CategoryExclusions.TryGetValue(item.Path, out var excluded)) r.CategoryExclusions[item.Path] = excluded = new();
            if (!excluded.Contains(category)) excluded.Add(category);
        }
    });
    public Task UnregisterAsync(StorageItem item) => MutateAsync(d =>
    {
        d.Registrations.RemoveAll(r => Same(r.Root, item.Path));
        if (!d.Exclusions.Any(e => Same(e, item.Path))) d.Exclusions.Add(item.Path);
    });

    public Task UnregisterManyAsync(IEnumerable<string> paths)
    {
        string[] selected = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length is < 1 or > 48) throw new InvalidOperationException("현재 페이지에서 1~48개 항목을 선택하세요.");
        return MutateAsync(d =>
        {
            var registered = Items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selected.Any(p => !registered.Contains(p))) throw new InvalidOperationException("선택한 자료가 바뀌었습니다. 다시 선택하세요.");
            var removed = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            d.Registrations.RemoveAll(r => removed.Contains(r.Root));
            foreach (string path in selected)
                if (!d.Exclusions.Any(e => Same(e, path))) d.Exclusions.Add(path);
        });
    }
}
