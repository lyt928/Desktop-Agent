using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;

internal static class TodoStoreTests
{
    private static TodoStore Store(string root) => new(new LocalProvider(Path.Combine(root,"events.db")),Path.Combine(root,"todos.json"));
    private static List<TodoItem> Copy(TodoSnapshot s) => JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(s.Items))!;
    public static int ProcessCommand(string mode,string root)
    {
        try {
            var store=Store(root);
            if(mode=="--todo-crash-migrate") store.BeforeCommit=()=>Environment.Exit(73);
            var snapshot=store.LoadAsync().GetAwaiter().GetResult();
            if(mode=="--todo-crash-save") {
                var edit=Copy(snapshot); edit[0].Title="must roll back";
                store.BeforeCommit=()=>Environment.Exit(73);
                store.SaveAsync(snapshot,edit).GetAwaiter().GetResult(); return 74;
            }
            return snapshot.Items.Count==2&&snapshot.Items[0].Title=="재시작 유지"?0:2;
        } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static async Task<int> Child(string mode,string root)
    {
        var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true };
        start.ArgumentList.Add(mode); start.ArgumentList.Add(root);
        using var process=Process.Start(start)!;
        var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        if(process.ExitCode!=0&&process.ExitCode!=73) throw new Exception(await error);
        return process.ExitCode;
    }
    public static async Task RunAsync()
    {
        await TodoEditorTests.RunAsync();
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T17-Store-"+Guid.NewGuid()); Directory.CreateDirectory(root);
        var legacy=Path.Combine(root,"todos.json");
        var first=new TodoItem { Title="재시작 유지", DueDate=new DateTime(2026,10,12), Completed=true };
        var second=new TodoItem { Title="보관 자료", Archived=true, Deleted=true };
        File.WriteAllText(legacy,JsonSerializer.Serialize(new[]{first,second})); var bytes=File.ReadAllBytes(legacy);
        Check(await Child("--todo-crash-migrate",root)==73,"migration process terminates before commit");
        var store=Store(root); var initial=await store.LoadAsync();
        Check(initial.Items.Count==2&&initial.Items.Any(x=>x.Id==first.Id&&x.Completed&&x.DueDate==first.DueDate),"migration preserves IDs completion and date-only due");
        Check(initial.Items.Any(x=>x.Id==second.Id&&x.Archived&&x.Deleted),"migration preserves archive and trash flags");
        Check(File.ReadAllBytes(legacy).SequenceEqual(bytes),"migration and crash preserve original JSON bytes");
        Check((await Store(root).LoadAsync()).Items.Count==2,"migration receipt prevents duplicates after restart");
        Check(await Child("--todo-restart",root)==0,"separate process reloads durable Todo state");
        Check(await Child("--todo-crash-save",root)==73&&(await store.LoadAsync()).Items[0].Title==first.Title,"process interruption rolls back edited transaction");
        var provider=new LocalProvider(Path.Combine(root,"events.db"));
        var external=new WorkItem { Type=WorkItemType.Event, Title="unrelated event", StartAt=DateTimeOffset.UtcNow };
        await provider.CreateAsync(external);
        var before=await store.LoadAsync(); var edit=Copy(before); edit[0].Completed=false; edit[0].Archived=true;
        var archived=await store.SaveAsync(before,edit);
        Check((await provider.GetAsync(first.Id))!.Status==WorkItemStatus.Cancelled,"archive suppresses shared active state");
        edit=Copy(archived); edit[0].Archived=false;
        var active=await store.SaveAsync(archived,edit);
        Check((await provider.GetAsync(first.Id))!.Status==WorkItemStatus.Pending,"restored local Todo does not enable unapproved notifications");
        Check((await provider.GetAsync(external.Id))!.Title==external.Title,"Todo commit leaves calendar records unchanged");
        var stale=await Store(root).LoadAsync(); var winner=Copy(active); winner[0].Title="다른 프로세스 편집";
        await Store(root).SaveAsync(active,winner);
        await Reject(async()=>await store.SaveAsync(stale,Copy(stale)),"stale snapshot cannot overwrite another writer");
        var latest=await store.LoadAsync(); edit=Copy(latest); edit[0].Title="failed write";
        store.BeforeCommit=()=>throw new IOException("isolated failure");
        await Reject(async()=>await store.SaveAsync(latest,edit),"write failure is reported");
        store.BeforeCommit=null;
        Check((await store.LoadAsync()).Version==latest.Version,"failed commit preserves all rows and metadata");
        var invalid=Copy(latest); invalid[0].Title=" ";
        await Reject(async()=>await store.SaveAsync(latest,invalid),"blank title is rejected without loss");
        invalid=Copy(latest); invalid.Add(invalid[0]);
        await Reject(async()=>await store.SaveAsync(latest,invalid),"duplicate IDs are rejected");
        invalid=Copy(latest); invalid.RemoveAt(0);
        await Reject(async()=>await store.SaveAsync(latest,invalid),"permanent removal is rejected");
        var conflictRoot=Path.Combine(root,"collision"); Directory.CreateDirectory(conflictRoot);
        var collisionProvider=new LocalProvider(Path.Combine(conflictRoot,"events.db"));
        await collisionProvider.CreateAsync(external with { Id=first.Id });
        File.WriteAllBytes(Path.Combine(conflictRoot,"todos.json"),bytes);
        await Reject(async()=>await Store(conflictRoot).LoadAsync(),"migration ID collision preserves existing work item");
        Check((await collisionProvider.GetAsync(first.Id))!.Type==WorkItemType.Event,"collision never changes event type");
        var badRoot=Path.Combine(root,"invalid"); Directory.CreateDirectory(badRoot);
        var badFile=Path.Combine(badRoot,"todos.json"); File.WriteAllText(badFile,"invalid isolated fixture");
        await Reject(async()=>await Store(badRoot).LoadAsync(),"corrupt legacy source blocks migration");
        Check(File.ReadAllText(badFile)=="invalid isolated fixture","corrupt legacy source retained verbatim");
        File.WriteAllBytes(badFile,bytes);
        Check((await Store(badRoot).LoadAsync()).Items.Count==2,"failed migration can be retried without partial import");
        // An external provider update also invalidates an already-open editor.
        latest=await store.LoadAsync(); var shared=(await provider.GetAsync(first.Id))!;
        await provider.UpdateAsync(shared with { Title="external edit" });
        await Reject(async()=>await store.SaveAsync(latest,Copy(latest)),"shared provider edits invalidate stale Todo snapshot");
        latest=await store.LoadAsync();
        var concurrentA=Copy(latest); concurrentA[0].Title="concurrent A";
        var concurrentB=Copy(latest); concurrentB[0].Title="concurrent B";
        async Task<bool> TrySave(TodoStore writer,List<TodoItem> values) {
            try { await writer.SaveAsync(latest,values); return true; } catch(IOException) { return false; }
        }
        var results=await Task.WhenAll(TrySave(Store(root),concurrentA),TrySave(Store(root),concurrentB));
        Check(results.Count(x=>x)==1,"simultaneous writers commit exactly one snapshot without lost updates");
        var timed=new WorkItem { Type=WorkItemType.Todo,Title="external timed task",DueAt=DateTimeOffset.UtcNow.AddDays(2),RemindAt=DateTimeOffset.UtcNow.AddDays(1) };
        await provider.CreateAsync(timed); latest=await store.LoadAsync(); edit=Copy(latest);
        edit.Single(x=>x.Id==timed.Id).Archived=true; var timedArchive=await store.SaveAsync(latest,edit);
        edit=Copy(timedArchive); edit.Single(x=>x.Id==timed.Id).Archived=false; await store.SaveAsync(timedArchive,edit);
        var restored=await provider.GetAsync(timed.Id);
        Check(restored!.Status==WorkItemStatus.Confirmed&&restored.DueAt==timed.DueAt&&restored.RemindAt==timed.RemindAt,"archive restore preserves external timed reminder contract");
        Console.WriteLine("T17 fixtures: "+root);
    }
    private static async Task Reject(Func<Task> action,string label)
    {
        bool failed=false; try { await action(); } catch(IOException) { failed=true; } catch(InvalidDataException) { failed=true; }
        catch(InvalidOperationException) { failed=true; } catch(JsonException) { failed=true; }
        Check(failed,label);
    }
    private static void Check(bool passed,string label) { if(!passed) throw new Exception(label); Console.WriteLine("PASS: T17 "+label); }
}
