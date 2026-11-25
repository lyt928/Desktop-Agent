using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.FileOrganization;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Features.Chat;

/// <summary>Confirmed reusable descriptors only. Conversation deletion never replays or deletes these tools.</summary>
internal sealed class LocalTaskStore
{
    private readonly string connectionString;
    private readonly string path;
    private readonly object initializationGate = new();
    private bool initialized;
    private static readonly JsonSerializerOptions Json = new() { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    public LocalTaskStore(string path)
    {
        this.path = Path.GetFullPath(path);
        connectionString = new SqliteConnectionStringBuilder { DataSource = this.path, Pooling = false }.ToString();
    }
    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            lock (initializationGate)
            {
                if (!initialized)
                {
                    using var tx = db.BeginTransaction(deferred: false); using var command = db.CreateCommand(); command.Transaction = tx;
                    command.CommandText = "PRAGMA user_version;"; long version = (long)command.ExecuteScalar()!;
                    if (version is not (0 or 1)) throw new IOException("지원하지 않는 초안 저장소입니다. 원본을 보존했어요.");
                    if (version == 0)
                    {
                        command.CommandText = "CREATE TABLE confirmed_tasks(id TEXT PRIMARY KEY,body TEXT NOT NULL); PRAGMA user_version=1;";
                        command.ExecuteNonQuery();
                    }
                    tx.Commit(); initialized = true;
                }
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    public Task SaveAsync(LocalTaskDraft draft) => Task.Run(() =>
    {
        draft = draft.Validate();
        if (draft.Kind is not (LocalTaskKind.Timer or LocalTaskKind.FileRule)) throw new ArgumentException("재사용 설정만 저장할 수 있어요.");
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false); using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "INSERT OR IGNORE INTO confirmed_tasks VALUES($id,$body);";
        command.Parameters.AddWithValue("$id", draft.Id.ToString("D")); command.Parameters.AddWithValue("$body", JsonSerializer.Serialize(draft, Json)); command.ExecuteNonQuery();
        command.CommandText = "SELECT body FROM confirmed_tasks WHERE id=$id";
        if ((string?)command.ExecuteScalar() != JsonSerializer.Serialize(draft, Json)) throw new IOException("이미 저장된 초안과 다릅니다. 새 초안을 만드세요.");
        tx.Commit();
    });
    public Task<IReadOnlyList<LocalTaskDraft>> ReadAsync() => Task.Run<IReadOnlyList<LocalTaskDraft>>(() =>
    {
        using var db = Open(); using var command = db.CreateCommand(); command.CommandText = "SELECT id,body FROM confirmed_tasks ORDER BY rowid DESC";
        using var reader = command.ExecuteReader(); var result = new List<LocalTaskDraft>();
        while (reader.Read())
        {
            var draft = (JsonSerializer.Deserialize<LocalTaskDraft>(reader.GetString(1), Json) ?? throw new IOException("비어 있는 설정입니다.")).Validate();
            if (reader.GetString(0) != draft.Id.ToString("D")) throw new IOException("저장 설정의 ID가 다릅니다.");
            if (draft.Kind is not (LocalTaskKind.Timer or LocalTaskKind.FileRule)) throw new IOException("허용하지 않은 저장 작업입니다.");
            result.Add(draft);
        }
        return result;
    });
    public async Task<LocalTaskDraft> RequireAsync(LocalTaskDraft draft)
    {
        var saved = (await ReadAsync()).SingleOrDefault(x => x.Id == draft.Id);
        if (saved != draft.Validate()) throw new IOException("저장한 설정과 다릅니다. 목록에서 다시 선택하세요.");
        return saved;
    }
    public Task<bool> DeleteAsync(LocalTaskDraft draft) => Task.Run(() =>
    {
        using var db = Open(); using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM confirmed_tasks WHERE id=$id AND body=$body";
        command.Parameters.AddWithValue("$id", draft.Id.ToString("D"));
        command.Parameters.AddWithValue("$body", JsonSerializer.Serialize(draft.Validate(), Json));
        return command.ExecuteNonQuery() == 1;
    });
}

internal sealed class LocalTaskService(LocalProvider workItems, LocalTaskStore store, StorageSession storage)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<Guid, string> openedNotes = new();
    public StorageSession Storage => storage;
    public Func<Guid, string, Task>? OpenMemo { get; set; }
    public Func<int, Task>? OpenTimer { get; set; }
    public Func<WorkItem, Task>? SaveTodo { get; set; }
    public Task<IReadOnlyList<LocalTaskDraft>> SavedAsync() => store.ReadAsync();
    public async Task DeleteSavedAsync(LocalTaskDraft draft)
    { draft = await store.RequireAsync(draft); if (!await store.DeleteAsync(draft)) throw new IOException("저장 설정이 변경되었습니다. 목록을 다시 확인하세요."); }

    public async Task<string> ConfirmAsync(LocalTaskDraft draft)
    {
        draft = draft.Validate();
        await gate.WaitAsync();
        try
        {
            if (draft.Kind == LocalTaskKind.Todo)
            {
                WorkItem expected = draft.ToTodo(); WorkItem? existing = await workItems.GetAsync(draft.Id);
                if (existing is null)
                {
                    try { if (SaveTodo is null) await workItems.CreateAsync(expected); else await SaveTodo(expected); }
                    catch (Exception ex) when (ex is SqliteException or IOException)
                    { if (await workItems.GetAsync(draft.Id) is null) throw; }
                    existing = await workItems.GetAsync(draft.Id);
                }
                if (existing is null || existing.Type != expected.Type || existing.Title != expected.Title || existing.DueAt != expected.DueAt ||
                    existing.DueDate != expected.DueDate || existing.RemindAt != expected.RemindAt || existing.Status != expected.Status || existing.TimeZoneId != expected.TimeZoneId || existing.Source != expected.Source)
                    throw new IOException("같은 ID의 할 일이 변경되었습니다. 목록에서 확인하세요.");
                return "할 일을 저장했습니다.";
            }
            if (draft.Kind == LocalTaskKind.Memo)
            {
                if (openedNotes.TryGetValue(draft.Id, out string? previous))
                {
                    if (previous != draft.Title) throw new IOException("이미 연 메모와 내용이 다릅니다. 새 초안을 만드세요.");
                    return "이미 연 임시 메모입니다.";
                }
                if (OpenMemo is null) throw new IOException("임시 메모 도구가 연결되지 않았어요.");
                await OpenMemo(draft.Id, draft.Title); openedNotes.Add(draft.Id, draft.Title);
                return "임시 메모를 열었습니다. 닫거나 앱을 종료하면 사라져요.";
            }
            if (draft.Kind == LocalTaskKind.FileRule && !storage.Categories.Any(x => x.Id == draft.CategoryId))
                throw new IOException("기존 창고 분류를 선택하세요.");
            await store.SaveAsync(draft);
            return draft.Kind == LocalTaskKind.Timer ? "타이머 설정을 저장했습니다. 아직 시작하지 않았어요." : "파일 분류 규칙을 저장했습니다. 적용 전 미리보기를 확인하세요.";
        }
        finally { gate.Release(); }
    }

    public async Task<ClassificationPreview> PreviewAsync(LocalTaskDraft rule)
    { rule = await store.RequireAsync(rule); if (rule.Kind != LocalTaskKind.FileRule) throw new ArgumentException("파일 분류 규칙이 아닙니다."); return await storage.PreviewClassificationAsync(rule.Extension!, rule.CategoryId!); }
    public async Task ApplyAsync(LocalTaskDraft rule, ClassificationPreview preview)
    {
        rule = await store.RequireAsync(rule);
        if (rule.Kind != LocalTaskKind.FileRule || rule.Extension != preview.Extension || rule.CategoryId != preview.Category.Id)
            throw new IOException("저장 규칙과 미리보기가 다릅니다.");
        await storage.ApplyClassificationAsync(preview);
    }
    public async Task OpenTimerAsync(LocalTaskDraft draft)
    {
        draft = await store.RequireAsync(draft);
        if (draft.Kind != LocalTaskKind.Timer || OpenTimer is null) throw new IOException("타이머 도구가 연결되지 않았어요.");
        await OpenTimer(draft.Seconds);
    }
}
