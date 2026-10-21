using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DesktopAgent.Features.Todos;

internal static class TodoEditorTests
{
    public static async Task RunAsync()
    {
        var disk = new TodoSnapshot(new List<TodoItem> { new() { Title = "initial" } }, "0");
        TaskCompletionSource? saveEntered = null, saveRelease = null, loadEntered = null, loadRelease = null;
        bool fail = false;
        var editor = new TodoEditorSession(async () =>
        {
            loadEntered?.TrySetResult();
            if (loadRelease is not null) await loadRelease.Task;
            return disk;
        }, async (_, items) =>
        {
            saveEntered?.TrySetResult();
            if (saveRelease is not null) await saveRelease.Task;
            if (fail) throw new IOException("synthetic save failure");
            return disk = new TodoSnapshot(items, Guid.NewGuid().ToString());
        });
        await editor.ReloadAsync();
        editor.Items[0].Title = "first"; editor.MarkEdited();
        saveEntered = Signal(); saveRelease = Signal();
        var saving = editor.SaveAsync(); await saveEntered.Task;
        editor.Items[0].Title = "second"; editor.MarkEdited();
        Check(disk.Items[0].Title == "initial", "editing does not mutate loaded baseline");
        saveRelease.SetResult(); await saving;
        Check(editor.IsDirty && disk.Items[0].Title == "first", "edit during save remains pending and snapshot stays stable");
        saveRelease = null; saveEntered = null;
        await editor.SaveAsync();
        Check(!editor.IsDirty && disk.Items[0].Title == "second", "next save persists pending edits");

        loadEntered = Signal(); loadRelease = Signal();
        var loading = editor.ReloadAsync(); await loadEntered.Task;
        editor.Items[0].Title = "third"; editor.MarkEdited();
        loadRelease.SetResult();
        Check(!await loading && editor.Items[0].Title == "third" && editor.IsDirty, "late reload cannot overwrite new edits");
        loadEntered = null; loadRelease = null;
        fail = true;
        int writes = 0;
        try { await editor.AddExternalAsync(() => { writes++; return Task.CompletedTask; }, true); }
        catch (IOException) { }
        Check(writes == 0 && editor.IsDirty && !editor.IsBusy, "failed editor save blocks external addition and releases gate");
        fail = false;
        await editor.AddExternalAsync(() =>
        {
            Check(disk.Items[0].Title == "third", "external addition starts only after editor save");
            disk.Items.Add(new TodoItem { Title = "external" }); writes++; return Task.CompletedTask;
        }, true);
        Check(writes == 1 && editor.Items.Count == 2 && !editor.IsDirty, "retry refreshes external addition after durable save");
        editor.ScheduleDrafts.Add(editor.Items[0]);
        try { await editor.AddExternalAsync(() => { writes++; return Task.CompletedTask; }, true); }
        catch (IOException) { }
        Check(writes == 1 && editor.ScheduleDrafts.Count == 1, "unapplied schedule blocks chat addition without discarding draft");
        Check(!await editor.ReloadAsync(), "ordinary reload preserves unapplied schedule");
        Check(await editor.ReloadAsync(true) && editor.ScheduleDrafts.Count == 0, "explicit discard reload clears schedule draft");
        var reopened = new TodoEditorSession(() => Task.FromResult(disk), (_, items) => Task.FromResult(new TodoSnapshot(items, "next")));
        await reopened.ReloadAsync();
        Check(reopened.Items.Count == 2 && reopened.Items[0].Title == "third", "fresh editor restores latest saved data");
        loadEntered = Signal(); loadRelease = Signal();
        loading = editor.ReloadAsync(); await loadEntered.Task;
        var flush = editor.SaveAsync();
        Check(!flush.IsCompleted, "clean editor flush waits for outstanding reload before shutdown");
        loadRelease.SetResult(); await loading; await flush;
        var refreshFailure = new TodoEditorSession(() => throw new IOException("synthetic reload failure"),
            (_, items) => Task.FromResult(new TodoSnapshot(items, "unused")));
        var result = await refreshFailure.AddExternalAsync(() => { writes++; return Task.CompletedTask; }, false);
        Check(result.ReloadError is IOException && !result.Reloaded && writes == 2,
            "post-write reload failure is distinct from failed external write");
        editor.Items[0].Title = "fourth"; editor.MarkEdited();
        int notifications = 0;
        try
        {
            await editor.AddExternalAsync(() => throw new IOException("synthetic external failure"), true,
                () => notifications++);
        }
        catch (IOException) { }
        Check(notifications == 1 && disk.Items[0].Title == "fourth" && !editor.IsDirty && !editor.IsBusy,
            "successful editor save is published even if the subsequent external write fails");
    }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS RF04: " + message);
    }
}
