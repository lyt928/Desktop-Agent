using System.IO;
using System.Text.Json;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;
using Xunit;

namespace DesktopAgent.Tests;

// Data-loss rules of the to-do store (menu-redesign 7-1b): memos are written and kept, and only items already
// in the trash can be removed for good.
public class TodoStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "DesktopAgent.Tests", Guid.NewGuid().ToString("N"));
    private readonly TodoStore store;

    public TodoStoreTests()
    {
        Directory.CreateDirectory(folder);
        store = new TodoStore(new LocalProvider(Path.Combine(folder, "items.db")), Path.Combine(folder, "absent-legacy.json"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    private static List<TodoItem> Copy(List<TodoItem> items) =>
        JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(items))!;

    private async Task<TodoSnapshot> SaveAsync(TodoSnapshot baseline, Action<List<TodoItem>> edit)
    {
        var edited = Copy(baseline.Items);
        edit(edited);
        return await store.SaveAsync(baseline, edited);
    }

    [Fact]
    public async Task Memo_place_and_start_are_saved_and_survive_other_edits()
    {
        var snapshot = await SaveAsync(await store.LoadAsync(), items => items.Add(new TodoItem { Title = "보고서", Body = "첫 메모" }));
        snapshot = await SaveAsync(snapshot, items => items[0].Body = "고친 메모\n둘째 줄");
        var start = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
        snapshot = await SaveAsync(snapshot, items => { items[0].Location = "공학관 301"; items[0].StartAt = start; });
        snapshot = await SaveAsync(snapshot, items => items[0].Title = "보고서 제출");

        // Memo, place and series start (7-1c shared panel) survive an unrelated edit.
        var reloaded = (await store.LoadAsync()).Items.Single();
        Assert.Equal("보고서 제출", reloaded.Title);
        Assert.Equal("고친 메모\n둘째 줄", reloaded.Body);
        Assert.Equal("공학관 301", reloaded.Location);
        Assert.Equal(start, reloaded.StartAt);
    }

    [Fact]
    public async Task Only_trashed_items_can_be_removed_for_good()
    {
        var snapshot = await SaveAsync(await store.LoadAsync(), items =>
        {
            items.Add(new TodoItem { Title = "남길 일" });
            items.Add(new TodoItem { Title = "지울 일" });
        });

        // Not in the trash yet: removing it is refused and nothing changes.
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(snapshot, items => items.RemoveAll(x => x.Title == "지울 일")));
        Assert.Equal(2, (await store.LoadAsync()).Items.Count);

        snapshot = await SaveAsync(await store.LoadAsync(), items => items.Single(x => x.Title == "지울 일").Deleted = true);
        await SaveAsync(snapshot, items => items.RemoveAll(x => x.Title == "지울 일"));

        Assert.Equal(new[] { "남길 일" }, (await store.LoadAsync()).Items.Select(x => x.Title));
    }
}
