using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.FileOrganization;
using DesktopAgent.Features.StickyNotes;
using DesktopAgent.Features.Timer;
using Microsoft.Data.Sqlite;

internal static class ChatTaskTests
{
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T14Tasks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "ownership.txt"), "T14 synthetic fixture");
        try
        {
            string source = Path.Combine(root, "input"); Directory.CreateDirectory(source);
            string pdf = Path.Combine(source, "report.pdf"), txt = Path.Combine(source, "notes.txt");
            File.WriteAllText(pdf, "T14 synthetic PDF placeholder"); File.WriteAllText(txt, "T14 synthetic text");
            string unregistered = Path.Combine(root, "unregistered.pdf"); File.WriteAllText(unregistered, "outside registered scope");
            var hashes = new[] { pdf, txt, unregistered }.ToDictionary(p => p, Hash);
            bool failStorage = false;
            var storage = new StorageSession(new StorageRepository(Path.Combine(root, "state", "storage.json"), () => { if (failStorage) throw new IOException("T14 injected atomic save failure"); }));
            await storage.LoadAsync(); await storage.CreateCategoryAsync("보고서"); var category = storage.Categories.Single();
            await storage.RegisterAsync(await new StorageScanner().ScanAsync(new[] { source }, CancellationToken.None), new[] { source });
            var provider = new LocalProvider(Path.Combine(root, "state", "events.db"));
            var store = new LocalTaskStore(Path.Combine(root, "state", "tasks.db")); var tools = new LocalTaskService(provider, store, storage);
            await BackendAsync(root, provider, store, tools, category);
            var rule = LocalTaskExtractor.Parse("파일 규칙: PDF를 보고서 분류에 넣기", storage.Categories).Draft!;
            Check(rule.Extension == ".pdf" && rule.CategoryId == category.Id, "file phrase yields extension and existing category ID");
            await tools.ConfirmAsync(rule); Check(storage.CategoryNames(pdf) == "미분류", "saving a file rule does not apply it");
            var preview = await tools.PreviewAsync(rule);
            Check(preview.Targets.Count == 1 && preview.Targets[0].Path == pdf && preview.Excluded.Count == 0, "preview includes only registered matching files");
            await RejectAsync(() => tools.ApplyAsync(rule, preview with { Targets = new[] { new StorageItem(unregistered, false) } }), "unregistered path cannot be smuggled into preview");
            failStorage = true; await RejectAsync(() => tools.ApplyAsync(rule, preview), "atomic classification save failure is reported");
            Check(storage.CategoryNames(pdf) == "미분류", "failed classification save preserves in-memory state");
            failStorage = false; await tools.ApplyAsync(rule, preview);
            Check(storage.CategoryNames(pdf) == "보고서" && storage.CategoryNames(txt) == "미분류", "confirmed classification changes only intended app metadata");
            await RejectAsync(() => tools.ApplyAsync(rule, preview), "old preview cannot be applied twice");
            Check((await tools.PreviewAsync(rule)).Targets.Count == 0 && (await tools.PreviewAsync(rule)).AlreadyAssigned == 1, "reapplying saved rule is idempotent with explicit already-assigned count");
            Check(hashes.All(x => Hash(x.Key) == x.Value) && Directory.GetFiles(source).Length == 2, "file bytes names locations and source listing remain unchanged");
            string fresh=Path.Combine(root,"fresh.pdf"), missing=Path.Combine(root,"missing.pdf");
            File.WriteAllText(fresh,"T14 fresh fixture");File.WriteAllText(missing,"T14 disappearing fixture");
            await storage.RegisterAsync(await new StorageScanner().ScanAsync(new[]{fresh,missing},CancellationToken.None),new[]{fresh,missing});
            var disappearingPreview=await tools.PreviewAsync(rule);File.Delete(missing);
            await RejectAsync(()=>tools.ApplyAsync(rule,disappearingPreview),"file disappearance after preview aborts whole classification batch");
            Check(storage.CategoryNames(fresh)=="미분류", "failed multi-file batch cannot partially classify an earlier target");
            var refreshedPreview=await tools.PreviewAsync(rule);
            Check(refreshedPreview.Targets.Count==1&&refreshedPreview.Excluded.Count==1,"new preview separates current valid file from missing file with a reason");
            await storage.UnregisterAsync(new StorageItem(fresh,false));await storage.UnregisterAsync(new StorageItem(missing,false));File.Delete(fresh);
            var reopenedStorage = new StorageSession(new StorageRepository(Path.Combine(root, "state", "storage.json"))); await reopenedStorage.LoadAsync();
            var reopened = new LocalTaskService(new LocalProvider(provider.DatabasePath), new LocalTaskStore(Path.Combine(root, "state", "tasks.db")), reopenedStorage);
            Check((await reopened.SavedAsync()).Any(x => x.Id == rule.Id) && (await reopened.PreviewAsync(rule)).AlreadyAssigned == 1, "saved rule and classification survive fresh services");
            await RestartAsync(root);
            await reopenedStorage.RenameCategoryAsync(category.Id, "보고서 변경");
            await RejectAsync(() => reopened.ApplyAsync(rule, preview), "classification preview detects category or registration revision changes");
            await reopenedStorage.DeleteCategoryAsync(category.Id);
            await RejectAsync(() => reopened.PreviewAsync(rule), "deleted category cannot silently target a replacement");
            await storage.LoadAsync(); await storage.CreateCategoryAsync("보고서");
            await UiAsync(root, provider, tools, storage);
        }
        finally
        {
            foreach (var window in Application.Current.Windows.OfType<ChatWindow>().ToArray()) window.Close();
            SqliteConnection.ClearAllPools();
            string absolute = Path.GetFullPath(root);
            if (Path.GetDirectoryName(absolute) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(root).StartsWith("DesktopAgent-T14Tasks-", StringComparison.Ordinal) ||
                File.ReadAllText(Path.Combine(root,"ownership.txt")) != "T14 synthetic fixture" ||
                (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Any(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Refusing cleanup outside owned T14 fixtures.");
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task BackendAsync(string root, LocalProvider provider, LocalTaskStore store, LocalTaskService tools, StorageCategory category)
    {
        var todo = LocalTaskExtractor.Parse("할 일: 2026년 10월 21일 오후 3시 보고서 제출", new[] { category }).Draft!;
        Check(todo.Date == new DateOnly(2026,10,21) && todo.Time == new TimeOnly(15,0) && !todo.Reminder, "Todo phrase produces explicit date time with reminder off by default");
        Check((await provider.ListAsync()).Count == 0 && (await store.ReadAsync()).Count == 0, "draft extraction has no persistence side effect");
        await tools.ConfirmAsync(todo); await tools.ConfirmAsync(todo);
        Check((await provider.ListAsync()).Count == 1 && (await provider.GetAsync(todo.Id)) is { Status: WorkItemStatus.Pending, Type: WorkItemType.Todo }, "Todo approval creates exactly one pending Todo across repeated confirmation");
        await RejectAsync(() => tools.ConfirmAsync(todo with { Title = "changed duplicate" }), "same Todo ID cannot overwrite edited or conflicting data");
        var reminded = todo with { Id = Guid.NewGuid(), Reminder = true }; await tools.ConfirmAsync(reminded);
        Check((await provider.GetAsync(reminded.Id)) is { Status: WorkItemStatus.Confirmed, RemindAt: not null }, "explicit reminder opt-in connects existing notification contract");
        await RejectAsync(() => tools.ConfirmAsync(todo with { Id = Guid.NewGuid(), Date = null }), "time without a date is blocked");
        await RejectAsync(() => tools.ConfirmAsync(todo with { Id = Guid.NewGuid(), Time = null, Reminder = true }), "date-only Todo cannot enable timed reminder");
        var gap = todo with { Id = Guid.NewGuid(), Date = new DateOnly(2026,3,8), Time = new TimeOnly(2,30), TimeZoneId = "America/New_York" };
        await RejectAsync(() => tools.ConfirmAsync(gap), "nonexistent DST time is blocked before saving");
        await RejectAsync(() => tools.ConfirmAsync(todo with { Kind = (LocalTaskKind)99 }), "unknown structured tool kind is rejected");
        await RejectAsync(() => tools.ConfirmAsync(todo with { Seconds = 60 }), "foreign tool fields are rejected");
        foreach (string input in new[] { "{\"tool\":\"shell\",\"command\":\"x\"}", "cmd.exe /c test", "파일 삭제해줘", "할 일: 2026년 2월 30일 회의", "타이머: -5분", "타이머: 100시간" })
            Check(LocalTaskExtractor.Parse(input, new[] { category }) is { Handled: true, Draft: null }, "unsupported or invalid natural-language action is not executable: " + input);
        var timer = LocalTaskExtractor.Parse("타이머: 25분 집중", new[] { category }).Draft!;
        Check(timer.Seconds == 1500 && timer.Title == "집중", "timer phrase produces numeric duration instead of executable command");
        int opened = 0; tools.OpenTimer = _ => { opened++; return Task.CompletedTask; };
        await tools.ConfirmAsync(timer); Check(opened == 0, "saving timer does not start or open it");
        await tools.OpenTimerAsync(timer); Check(opened == 1, "saved timer is handed to explicit validated tool boundary");
        await RejectAsync(() => tools.OpenTimerAsync(timer with { Seconds = 999 }), "saved timer cannot be replaced by unconfirmed parameters");
        var memo = LocalTaskExtractor.Parse("메모: cmd.exe는 메모의 글자일 뿐입니다", new[] { category }).Draft!;
        int notes = 0; tools.OpenMemo = (_, _) => { notes++; return Task.CompletedTask; };
        await tools.ConfirmAsync(memo); await tools.ConfirmAsync(memo);
        Check(notes == 1 && !(await store.ReadAsync()).Any(x => x.Id == memo.Id), "memo data is not executed or persisted as reusable tool and double approval opens once");
        await RejectAsync(() => tools.ConfirmAsync(memo with { Title = "different body" }), "same memo identity cannot imply different successful content");
        var tasks = await store.ReadAsync();
        string dbPath = Path.Combine(root,"state","tasks.db");
        Execute(dbPath, "UPDATE confirmed_tasks SET body=json_set(body,'$.command','unsupported')");
        await RejectAsync(() => store.ReadAsync(), "unknown persisted JSON fields fail closed");
        Execute(dbPath, "UPDATE confirmed_tasks SET body=json_remove(body,'$.command')");
        Check((await store.ReadAsync()).Count == tasks.Count, "invalid stored data is not erased by read failure");
        var removable = timer with { Id = Guid.NewGuid(), Title = "삭제할 설정" }; await tools.ConfirmAsync(removable);
        await tools.DeleteSavedAsync(removable);
        Check(!(await store.ReadAsync()).Any(x => x.Id == removable.Id), "explicit deletion removes only selected reusable setting");
        await RejectAsync(() => tools.OpenTimerAsync(removable), "deleted reusable setting cannot be executed");
        string future = Path.Combine(root,"state","future.db"); Execute(future,"CREATE TABLE sentinel(value TEXT); INSERT INTO sentinel VALUES('preserve'); PRAGMA user_version=99;");
        await RejectAsync(() => new LocalTaskStore(future).ReadAsync(), "unsupported task store version is preserved and rejected");
        Check(Scalar(future,"PRAGMA user_version") == 99, "future store version is not silently reset");
    }

    private static async Task UiAsync(string root, LocalProvider provider, LocalTaskService tools, StorageSession storage)
    {
        string chatRoot = Path.Combine(root,"chat"); var spy = new Spy(); var ledger = new MockUsageLedger(Path.Combine(chatRoot,"mock.db"));
        var session = new ChatSession(new MockAiService(ledger,spy),ledger,new ChatHistory(Path.Combine(chatRoot,"history.db")));
        using var timerSession = new PomodoroSession(store: new TimerSettingsStore(Path.Combine(root,"state","timer.json")));
        StickyNoteWindow? note = null;
        tools.OpenMemo = (id,text) => { note = StickyNoteWindow.OpenDraft(id,text); return Task.CompletedTask; };
        tools.OpenTimer = timerSession.LoadCountdownDraftAsync;
        var window = new ChatWindow(() => Task.FromResult(session), workItems: provider, taskTools: tools); window.Show(); await window.Ready;
        window.Input.Text = "할 일: UI 합성 할 일"; await window.SendMessageAsync(); var draft = window.CurrentLocalDraft!;
        Check(draft.Kind == LocalTaskKind.Todo && await provider.GetAsync(draft.Id) is null, "actual chat renders Todo draft without saving");
        Check(Find<TextBox>(window).Any(x => AutomationProperties.GetName(x) == "제목"), "structured fields have accessible labels");
        SavePreview(window,"t14-todo-draft.png");
        Click(window,"초안 취소"); Check(window.CurrentLocalDraft is null && await provider.GetAsync(draft.Id) is null, "WPF draft cancel has no side effect");
        window.Input.Text = "할 일: UI 합성 저장"; await window.SendMessageAsync(); draft = window.CurrentLocalDraft!;
        Click(window,"확인하고 저장"); await WaitAsync(() => window.Input.IsEnabled);
        Check((await provider.GetAsync(draft.Id))?.Title == draft.Title, "WPF explicit approval persists validated Todo");
        window.Input.Text = "메모: UI 임시 본문"; await window.SendMessageAsync(); Click(window,"확인하고 임시 메모 열기"); await WaitAsync(() => window.Input.IsEnabled);
        Check(note is { IsVisible: true } && Find<TextBox>(note).Any(x=>x.Text=="UI 임시 본문"), "WPF memo opens editable temporary note without persistent memo record");
        note!.Close();
        window.Input.Text = "타이머: 25분 UI 집중"; await window.SendMessageAsync(); Click(window,"확인하고 저장"); await WaitAsync(() => window.Input.IsEnabled);
        Check(!timerSession.Countdown.IsActive, "WPF timer approval does not start countdown");
        Click(window,"타이머에서 열기 · 시작하지 않음"); await WaitAsync(() => window.Input.IsEnabled);
        Check(!timerSession.Countdown.IsActive && !timerSession.Engine.IsActive && timerSession.Preferences.CountdownSeconds == 1500, "actual timer tool receives saved settings while stopped");
        var timerWindow = Application.Current.Windows.OfType<TimerWindow>().Single(x => x.Hours.Value == 0 && x.Minutes.Value == 25); timerWindow.Close();
        window.Input.Text = "파일 규칙: PDF를 보고서 분류에 넣기"; await window.SendMessageAsync(); var ruleId = window.CurrentLocalDraft!.Id;
        Check((Find<ComboBox>(window).Last().SelectedItem as ComboBoxItem)?.Content as string == "보고서", "file category selector shows user-facing name instead of record internals");
        Click(window,"확인하고 저장"); await WaitAsync(() => window.Input.IsEnabled);
        Click(window,"적용 대상 미리보기"); await WaitAsync(() => window.Input.IsEnabled);
        Check(Text(window).Contains("새 적용 1건") && Find<Button>(window).Any(x => Equals(x.Content,"확인한 대상에 분류 적용") && x.IsEnabled), "WPF file preview exposes exact registered target before apply");
        SavePreview(window,"t14-rule-preview.png");
        window.Width=420; window.UpdateLayout(); await Task.Delay(30); window.UpdateLayout();
        Check(Find<Border>(window).Where(x=>x.Tag is bool).All(x=>x.TransformToAncestor(window).Transform(new Point(x.ActualWidth,0)).X<=window.ActualWidth-6),
            "narrow chat keeps action bubbles within viewport instead of clipping their right edge");
        SavePreview(window,"t14-rule-min.png"); window.Width=560;
        Click(window,"확인한 대상에 분류 적용"); await WaitAsync(() => window.Input.IsEnabled);
        Check(Text(window).Contains("창고 분류 정보를 1건 저장했습니다"), "WPF explicit file apply reports actual metadata commit");
        int saved = (await tools.SavedAsync()).Count; await window.ClearAsync(); await window.ShowSavedTasksAsync();
        Check((await tools.SavedAsync()).Count == saved && Find<Button>(window).Any(x => Equals(x.Content,"적용 대상 미리보기")), "history deletion preserves explicit saved rule listing");
        Find<Button>(window).Single(x => Equals(x.Content,"이 저장 설정 삭제") && Equals(x.Tag,ruleId)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await WaitAsync(() => window.Input.IsEnabled);
        Check(!(await tools.SavedAsync()).Any(x=>x.Id==ruleId) && storage.CategoryNames(Path.Combine(root,"input","report.pdf"))=="보고서", "WPF saved-rule deletion preserves already-applied file classification");
        var deletionItem=new WorkItem {Type=WorkItemType.Event,Title="T14 삭제회귀",StartAt=DateTimeOffset.UtcNow.AddDays(1),EndAt=DateTimeOffset.UtcNow.AddDays(1).AddHours(1),Source=WorkItemSource.Manual};
        await provider.CreateAsync(deletionItem);
        window.Input.Text="T14 삭제회귀 삭제해줘"; await window.SendMessageAsync();
        Check(await provider.GetAsync(deletionItem.Id) is not null && Find<Button>(window).Any(x=>Equals(x.Content,"영구 삭제")&&x.IsEnabled),"existing natural-language event deletion still requires explicit confirmation");
        Click(window,"유지"); Check(await provider.GetAsync(deletionItem.Id) is not null,"existing delete cancel preserves event");
        window.Input.Text="T14 삭제회귀 삭제해줘"; await window.SendMessageAsync();
        await provider.UpdateAsync(deletionItem with{Title="T14 변경회귀"}); Click(window,"영구 삭제");await WaitAsync(()=>window.Input.IsEnabled);
        Check(await provider.GetAsync(deletionItem.Id) is not null,"changed event cannot be deleted through an old chat confirmation");
        window.Input.Text="T14 변경회귀 삭제해줘"; await window.SendMessageAsync(); Click(window,"영구 삭제");await WaitAsync(()=>window.Input.IsEnabled);
        Check(await provider.GetAsync(deletionItem.Id) is null,"fresh explicit event deletion returns actual successful result");
        Check(spy.Calls == 0, "local draft confirmation and rule reuse invoke no model provider");
        window.Close();
        var reopened = new ChatWindow(() => ChatSession.CreateAsync(chatRoot), workItems: provider, taskTools: tools); reopened.Show(); await reopened.Ready;
        Check(reopened.CurrentLocalDraft is null && !Application.Current.Windows.OfType<StickyNoteWindow>().Any(), "reopened chat never revives pending actions or temporary notes");
        reopened.Close();
        string failureHistory = Path.Combine(chatRoot,"failure.db"); var brokenHistory = new ChatHistory(failureHistory);
        Execute(failureHistory,"DROP TABLE chat_history");
        var broken = new ChatSession(new MockAiService(ledger,spy),ledger,brokenHistory);
        var failedWindow = new ChatWindow(()=>Task.FromResult(broken),workItems:provider,taskTools:tools); failedWindow.Show(); await failedWindow.Ready;
        failedWindow.Input.Text="할 일: 저장 실패 입력 보존"; await failedWindow.SendMessageAsync();
        Check(failedWindow.Input.Text=="할 일: 저장 실패 입력 보존" && failedWindow.CurrentLocalDraft is null, "visible local chat preserves input and exposes no actionable draft after history save failure"); failedWindow.Close();
        string blocker=Path.Combine(root,"blocked-timer"); File.WriteAllText(blocker,"T14 blocker");
        using(var failedTimer = new PomodoroSession(store:new TimerSettingsStore(Path.Combine(blocker,"timer.json"))))
        {
            await RejectAsync(()=>failedTimer.LoadCountdownDraftAsync(60), "timer settings write failure is not reported as successful tool load");
            Check(failedTimer.Preferences.CountdownSeconds==0&&!failedTimer.Countdown.IsActive,"failed timer load preserves previous preferences and stopped engine");
            File.Delete(blocker); Directory.CreateDirectory(blocker); await failedTimer.LoadCountdownDraftAsync(60);
            Check(failedTimer.Preferences.CountdownSeconds==60&&File.Exists(Path.Combine(blocker,"timer.json")),"same timer draft retries durable save after storage recovers");
        }
        var app=(App)Application.Current;
        DesktopAgent.Common.Navigation.FeatureCatalog.Groups.SelectMany(x=>x.Entries).Single(x=>x.Id=="Chat").Open!();
        var actual=Application.Current.Windows.OfType<ChatWindow>().Single(); await actual.Ready;
        var editSeed=new WorkItem {Type=WorkItemType.Todo,Title="T14 편집 보존",Status=WorkItemStatus.Pending};await app.WorkItems.CreateAsync(editSeed);
        DesktopAgent.Features.PersonalOrganizerWindow.OpenTodos();
        var organizer=Application.Current.Windows.OfType<DesktopAgent.Features.PersonalOrganizerWindow>().Single();await organizer.Ready;
        Find<TextBox>(organizer).Single(x=>x.Text==editSeed.Title).Text="T14 편집 보존 수정";
        actual.Input.Text="할 일: T14 실제 앱 합성 저장"; await actual.SendMessageAsync(); var actualId=actual.CurrentLocalDraft!.Id;
        Click(actual,"확인하고 저장"); await WaitAsync(()=>actual.Input.IsEnabled);
        Check((await app.WorkItems.GetAsync(actualId)) is {Type:WorkItemType.Todo,Source:WorkItemSource.Chat},"actual menu chat saves Todo through App validated adapter into isolated provider");
        Check((await app.WorkItems.GetAsync(editSeed.Id))?.Title=="T14 편집 보존 수정"&&Find<TextBox>(organizer).Any(x=>x.Text=="T14 실제 앱 합성 저장"),"App chat save flushes existing Todo edits and refreshes editor without overwriting them");
        organizer.Close();await app.WorkItems.DeleteAsync(editSeed.Id);await app.WorkItems.DeleteAsync(actualId); actual.Close();
    }

    private sealed class Spy : IMockAiProvider
    { public int Calls; public Task<MockReply> SendAsync(AiRequest request,CancellationToken ct) { Calls++; throw new InvalidOperationException("Local task flow must not call a model."); } }
    public static async Task VerifyRestartAsync(string root)
    {
        root=Path.GetFullPath(root);
        if(Path.GetDirectoryName(root)!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)||!Path.GetFileName(root).StartsWith("DesktopAgent-T14Tasks-",StringComparison.Ordinal)||
            (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||File.ReadAllText(Path.Combine(root,"ownership.txt"))!="T14 synthetic fixture")throw new IOException("Not an owned T14 fixture.");
        string state=Path.Combine(root,"state");
        if((File.GetAttributes(state)&FileAttributes.ReparsePoint)!=0||!File.Exists(Path.Combine(state,"tasks.db"))||!File.Exists(Path.Combine(state,"events.db")))throw new IOException("Missing owned store.");
        var templates=await new LocalTaskStore(Path.Combine(state,"tasks.db")).ReadAsync();
        Check(templates.Any(x=>x.Kind==LocalTaskKind.FileRule)&&templates.Any(x=>x.Kind==LocalTaskKind.Timer),"separate process restores only confirmed reusable rules and timer settings");
        Check((await new LocalProvider(Path.Combine(state,"events.db")).ListAsync()).Any(x=>x.Type==WorkItemType.Todo&&x.Source==WorkItemSource.Chat),"separate process reads confirmed Todo without replaying any action");
    }
    private static async Task RestartAsync(string root)
    {
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("--t14-tasks-read");info.ArgumentList.Add(root);using var child=Process.Start(info)!;
        var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
        try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));}catch(TimeoutException){child.Kill();await child.WaitForExitAsync();throw;}
        Console.Write(await output);Check(child.ExitCode==0,"fresh process restart verification exits successfully: "+await error);
    }
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i))) yield return child; }
    private static string Text(DependencyObject root) => string.Join("\n",Find<TextBlock>(root).Select(x=>x.Text));
    private static void Click(Window window,string content) => Find<Button>(window).Last(x=>Equals(x.Content,content)&&x.IsEnabled).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task WaitAsync(Func<bool> ready) { for(int i=0;i<100&&!ready();i++)await Task.Delay(30); Check(ready(),"WPF async operation finishes"); }
    private static async Task RejectAsync(Func<Task> action,string message)
    { bool rejected=false;try { await action(); } catch(Exception ex) when(ex is IOException or ArgumentException or SqliteException or JsonException or InvalidOperationException) { rejected=true; } Check(rejected,message); }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Execute(string path,string sql)
    { using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()); db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery(); }
    private static long Scalar(string path,string sql)
    { using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()); db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture); }
    private static void SavePreview(Window window,string file)
    { window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..",".tools",file));png.Save(stream); }
    private static void Check(bool passed,string message)
    { if(!passed)throw new InvalidOperationException("FAIL T14 tasks: "+message);Console.WriteLine("PASS T14 tasks: "+message); }
}
