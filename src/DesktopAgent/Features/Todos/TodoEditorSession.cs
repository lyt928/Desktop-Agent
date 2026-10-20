using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Todos;

internal sealed record TodoExternalResult(bool Reloaded, Exception? ReloadError = null);

// The owning UI context edits Items; asynchronous persistence is serialized here.
internal sealed class TodoEditorSession
{
    private readonly Func<Task<TodoSnapshot>> load;
    private readonly Func<TodoSnapshot, List<TodoItem>, Task<TodoSnapshot>> save;
    private readonly SemaphoreSlim gate = new(1, 1);
    private TodoSnapshot? baseline;
    private int editVersion;
    public List<TodoItem> Items { get; } = new();
    public HashSet<TodoItem> ScheduleDrafts { get; } = new();
    public bool IsLoaded => baseline is not null;
    public bool IsDirty { get; private set; }
    public bool IsBusy => gate.CurrentCount == 0;

    public TodoEditorSession(TodoStore store) : this(store.LoadAsync, store.SaveAsync) { }
    internal TodoEditorSession(Func<Task<TodoSnapshot>> load,
        Func<TodoSnapshot, List<TodoItem>, Task<TodoSnapshot>> save)
    { this.load = load; this.save = save; }

    public void MarkEdited() { editVersion++; IsDirty = true; }

    public async Task<bool> SaveAsync()
    {
        await gate.WaitAsync();
        try { return await SaveCoreAsync(); }
        finally { gate.Release(); }
    }

    private async Task<bool> SaveCoreAsync()
    {
        if (!IsDirty) return false;
        if (baseline is null) throw new IOException("할 일 목록을 불러온 뒤 저장해 주세요.");
        int version = editVersion;
        var saved = await save(baseline, Copy(Items));
        baseline = saved;
        IsDirty = editVersion != version;
        return true;
    }

    public async Task<bool> ReloadAsync(bool discard = false)
    {
        await gate.WaitAsync();
        try { return await ReloadCoreAsync(discard); }
        finally { gate.Release(); }
    }

    private async Task<bool> ReloadCoreAsync(bool discard = false)
    {
        if ((IsDirty || ScheduleDrafts.Count > 0) && !discard) return false;
        int version = editVersion;
        var loaded = await load();
        if (version != editVersion || (!discard && ScheduleDrafts.Count > 0)) return false;
        var items = Copy(loaded.Items);
        baseline = loaded;
        Items.Clear(); Items.AddRange(items);
        ScheduleDrafts.Clear(); IsDirty = false;
        return true;
    }

    public async Task<TodoExternalResult> AddExternalAsync(Func<Task> write, bool rejectScheduleDrafts,
        Action? editorSaved = null)
    {
        await gate.WaitAsync();
        try
        {
            if (rejectScheduleDrafts && ScheduleDrafts.Count > 0)
                throw new IOException("할 일 창의 적용 전 기한/알림 변경을 먼저 적용하거나 취소해 주세요.");
            if (await SaveCoreAsync()) editorSaved?.Invoke();
            if (IsDirty) throw new IOException("추가 편집이 있습니다. 저장 후 다시 시도해 주세요.");
            await write();
            // The write already succeeded. A refresh error must not invite a duplicate write.
            try { return new(await ReloadCoreAsync()); }
            catch (Exception ex) { return new(false, ex); }
        }
        finally { gate.Release(); }
    }

    private static List<TodoItem> Copy(List<TodoItem> items) =>
        JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(items))!;
}
