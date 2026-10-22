using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.Recording;
using DesktopAgent.Features.ScheduleAutomation;
using Microsoft.Data.Sqlite;

internal static class ScheduleInputTests
{
    private static readonly DateTimeOffset Reference = new(2026,10,19,10,0,0,TimeSpan.FromHours(9));
    private static readonly IEventExtractor Extractor = new LocalRuleExtractor();
    private static readonly List<RecordingWindow> OwnedRecordingWindows = new();
    private const string Sentence = "2026-10-22 오후 3시 합성 입력 회의";
    private static ScheduleInput Input(WorkItemSource source=WorkItemSource.Clipboard,string text=Sentence) => new(text,source,"selection-1",Reference);

    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T24Inputs-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root,"ownership.txt"),"T24 synthetic inputs");
        try
        {
            await BackendAsync(root);await RecordingAsync(root);await NotificationsAsync(root);await DeletionAsync(root);await UiAsync(root);
        }
        finally
        {
            foreach(var owned in OwnedRecordingWindows.Where(x=>Application.Current.Windows.OfType<RecordingWindow>().Contains(x)).ToArray())owned.Shutdown();
            OwnedRecordingWindows.Clear();
            foreach(var window in Application.Current.Windows.OfType<ChatWindow>().ToArray())window.Close();
            SqliteConnection.ClearAllPools();
            if(Path.GetDirectoryName(Path.GetFullPath(root))!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)||
                !Path.GetFileName(root).StartsWith("DesktopAgent-T24Inputs-",StringComparison.Ordinal)||File.ReadAllText(Path.Combine(root,"ownership.txt"))!="T24 synthetic inputs"||
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))throw new IOException("Unsafe T24 fixture cleanup.");
            Directory.Delete(root,true);
        }
    }
    private static Task<bool> Save(ScheduleRegistration registration)
    {var d=registration.Draft;return registration.SaveAsync(d.Summary,d.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),d.StartTime?.ToString("HH:mm",CultureInfo.InvariantCulture)??"",d.EndTime?.ToString("HH:mm",CultureInfo.InvariantCulture)??"",d.AllDay);}

    private static async Task BackendAsync(string root)
    {
        var provider=new LocalProvider(Path.Combine(root,"events.db"));var ids=new HashSet<Guid>();
        foreach(var source in new[]{WorkItemSource.Chat,WorkItemSource.Clipboard,WorkItemSource.Voice,WorkItemSource.Meeting})
        {
            var input=Input(source);var result=await ScheduleInputFlow.ExtractAsync(input,Extractor);
            var registration=new ScheduleRegistration(result,provider);int before=(await provider.ListAsync()).Count;
            Check(result.Source==source&&result.ReferenceTime==Reference&&ids.Add(registration.Id),"source and reference are preserved with separate identities: "+source);
            Check((await provider.ListAsync()).Count==before,"extracting source has no database write: "+source);
            Check(await Save(registration),"explicit approval saves source: "+source);
            var stored=(await provider.GetAsync(registration.Id))!;
            Check(stored.Source==source&&stored.Body is null&&stored.Status==WorkItemStatus.Confirmed,"only confirmed fields and source persist, never raw input: "+source);
            var again=new ScheduleRegistration(await ScheduleInputFlow.ExtractAsync(input,Extractor),provider);
            Check(again.Id==registration.Id&&await Save(again)&&(await provider.ListAsync()).Count==before+1,"same selection retry verifies existing row without duplication: "+source);
        }
        foreach(var invalid in new[]{Input(WorkItemSource.Email),Input(WorkItemSource.Manual),Input(text:""),Input(text:new string('x',8001)),Input(text:"내일 회의\n모레 회의"),Input() with {TimeZoneId="Invalid/Zone"},Input() with{SourceRef=""}})
            await RejectAsync(()=>ScheduleInputFlow.ExtractAsync(invalid,Extractor),"unsupported source, empty/oversized/multiline input and invalid metadata are refused");
        var uncertain=await ScheduleInputFlow.ExtractAsync(Input(text:"매주 금요일 오전 9시 합성 회의"),Extractor);
        Check((await ScheduleInputFlow.ExtractAsync(Input(text:"검토 회의"),Extractor)).Draft is null,"weekday characters inside ordinary words cannot invent an event date");
        Check(uncertain.UncertainFields.Contains(EventDraftField.Recurrence)&&uncertain.Guidance.Contains("첫 회차만"),"imports keep existing first-occurrence-only recurrence contract");
        var cancelled=new ScheduleRegistration(await ScheduleInputFlow.ExtractAsync(Input() with{SourceRef="cancelled"},Extractor),provider);cancelled.Cancel();
        Check(!await Save(cancelled)&&await provider.GetAsync(cancelled.Id) is null,"cancelled import never writes");
        var fault=new FaultProvider(provider){FailBefore=true};var retry=new ScheduleRegistration(await ScheduleInputFlow.ExtractAsync(Input() with{SourceRef="retry"},Extractor),fault);
        Check(!await Save(retry)&&!retry.Saved&&await provider.GetAsync(retry.Id) is null,"failed imported write never reports completion");
        fault.FailBefore=false;fault.FailAfter=true;Check(!await Save(retry)&&!retry.Saved&&await provider.GetAsync(retry.Id) is not null,"post-commit ambiguity retains frozen retry identity");
        fault.FailAfter=false;Check(await Save(retry)&&retry.Saved&&(await provider.ListAsync()).Count==5,"retry reads back committed import without duplicate");
        await RestartAsync(root);
    }
    private static async Task RecordingAsync(string root)
    {
        var store=new RecordingStore(Path.Combine(root,"audio"));var info=store.CreateFixture();var raw=store.TranscribeFixture(info.Id);
        raw.Segments[0]=raw.Segments[0] with{Text="내일 오후 3시 합성 전사 회의"};
        var voice=await RecordingScheduleAdapter.FromSegmentAsync(store,raw,raw.Segments[0].Id);
        var summaryResult=raw with{Summary=[new SummaryItem("내일 오전 9시 합성 요약 회의",[raw.Segments[0].Id])]};
        var meeting=await RecordingScheduleAdapter.FromSummaryAsync(store,summaryResult,0);
        Check(voice.Source==WorkItemSource.Voice&&voice.Text==raw.Segments[0].Text&&meeting.Source==WorkItemSource.Meeting&&meeting.Text==summaryResult.Summary[0].Text,"prepared adapters forward only selected segment or summary text");
        Check(voice.ReferenceTime==info.Created&&meeting.ReferenceTime==info.Created,"relative dates use recording reference rather than later import time");
        var extracted=await ScheduleInputFlow.ExtractAsync(voice,Extractor);
        Check(extracted.Draft?.Date==DateOnly.FromDateTime(info.Created.ToOffset(TimeSpan.FromHours(9)).DateTime).AddDays(1),"recording-relative tomorrow resolves from recorded date");
        Check((await RecordingScheduleAdapter.FromSegmentAsync(store,summaryResult,raw.Segments[0].Id)).Identity==voice.Identity,"adding unrelated summary does not create a new segment identity");
        await RejectAsync(()=>RecordingScheduleAdapter.FromSummaryAsync(store,summaryResult with{Summary=[new SummaryItem("합성",["missing-evidence"])]},0),"missing summary evidence cannot enter schedule flow");
        await RejectAsync(()=>RecordingScheduleAdapter.FromSummaryAsync(store,summaryResult,20),"stale summary selection is refused");
        var original=raw.Segments[0];raw.Segments[0]=original with{Text="변경된 문장"};
        await RejectAsync(()=>voice.RevalidateSource!(),"mutated prepared result invalidates pending source");raw.Segments[0]=original;
        var provider=new LocalProvider(Path.Combine(root,"recording-events.db"));
        var pending=new ScheduleRegistration(extracted,provider);store.Save(info with{DeletedAt=DateTimeOffset.UtcNow});
        Check(!await Save(pending)&&await provider.GetAsync(pending.Id) is null,"trashed recording cannot be saved through an old confirmation");store.Save(info);
        byte[] audio=File.ReadAllBytes(store.AudioPath(info.Id));File.AppendAllText(store.AudioPath(info.Id),"T24 mutation");
        Check(!await Save(pending)&&await provider.GetAsync(pending.Id) is null,"changed original bytes block old prepared source before write");File.WriteAllBytes(store.AudioPath(info.Id),audio);
        Check(await Save(pending)&&(await provider.GetAsync(pending.Id))?.Source==WorkItemSource.Voice,"restored matching source can retry same frozen event");
        Check(await Save(new ScheduleRegistration(await ScheduleInputFlow.ExtractAsync(meeting,Extractor),provider)),"prepared summary confirms through the same validated storage boundary");
        Check((await provider.ListAsync()).All(x=>x.Body is null)&&Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(store.AudioPath(info.Id))))==info.Sha256,"schedule import neither copies recording body nor changes original WAV");
    }
    private static async Task NotificationsAsync(string root)
    {
        var provider=new LocalProvider(Path.Combine(root,"notifications.db"));var registration=new ScheduleRegistration(await ScheduleInputFlow.ExtractAsync(Input(),Extractor),provider);
        Check(await Save(registration),"imported event is saved before notification scheduling");var item=(await provider.GetAsync(registration.Id))!;
        DateTimeOffset now=item.RemindAt!.Value;bool quiet=true,focus=false;var ui=new Presenter();
        await using(var service=new LocalNotificationService(provider,provider,ui,()=>quiet||focus,TimeZoneInfo.Utc,()=>now))
        {
            await service.CheckNowAsync();Check(ui.Count==0,"T18 quiet mode defers imported event reminder");quiet=false;focus=true;now=now.AddMinutes(1);
            await service.CheckNowAsync();Check(ui.Count==0,"T18 focus mode continues to defer imported event");focus=false;
            await service.CheckNowAsync();Check(ui.Count==1&&ui.Items.Any(x=>x.Key.ItemId==item.Id),"mode release delivers pending imported reminder through T18");
            await service.CheckNowAsync();Check(ui.Count==1,"subsequent checks do not duplicate imported reminder");
        }
        await using(var restarted=new LocalNotificationService(new LocalProvider(Path.Combine(root,"notifications.db")),provider,ui,()=>false,TimeZoneInfo.Utc,()=>now))
        {await restarted.CheckNowAsync();Check(ui.Count==1,"notification restart preserves delivery receipt for imported event");}
    }
    private static async Task DeletionAsync(string root)
    {
        var provider=new LocalProvider(Path.Combine(root,"deletion.db"));var first=new WorkItem{Type=WorkItemType.Event,Title="T24 검토 후보",StartAt=Reference.AddDays(1),EndAt=Reference.AddDays(1).AddHours(1)};
        var second=first with{Id=Guid.NewGuid(),StartAt=first.StartAt!.Value.AddHours(2),EndAt=first.EndAt!.Value.AddHours(2)};await provider.CreateAsync(first);await provider.CreateAsync(second);
        var service=new LocalEventDeletionService(provider,Extractor);var found=await service.FindCandidatesAsync("T24 검토 후보 삭제해줘",Reference,"Asia/Seoul");
        Check(found.Candidates.Count==2&&(await provider.ListAsync()).Count==2,"ambiguous delete search returns choices without deleting");
        Check((await service.FindCandidatesAsync("없는 일정 삭제해줘",Reference,"Asia/Seoul")).Candidates.Count==0,"missing delete search makes no candidate");
        var recurring=first with{Id=Guid.NewGuid(),Title="T24 반복 후보",RecurrenceRule="FREQ=DAILY"};await provider.CreateAsync(recurring);
        Check((await service.FindCandidatesAsync("T24 반복 후보 삭제해줘",Reference,"Asia/Seoul")).Status==EventDeletionSearchStatus.UnsupportedRecurringOnly,"recurring delete stays in explicit calendar workflow");
        var snapshot=found.Candidates.First(x=>x.Id==first.Id);await provider.UpdateAsync(snapshot with{Title="T24 변경 후보"});
        Check(await service.DeleteConfirmedAsync(snapshot)==EventDeletionStatus.Changed&&await provider.GetAsync(first.Id) is not null,"changed delete candidate cannot be removed through stale confirmation");
        var broken=new LocalEventDeletionService(new FaultProvider(provider){FailList=true},Extractor);
        await RejectAsync(()=>broken.FindCandidatesAsync("T24 검토 후보 삭제해줘",Reference,"Asia/Seoul"),"search storage failure does not delete anything");
        Check((await provider.ListAsync()).Count==3,"failed or unsupported searches preserve all events");
    }

    private static async Task UiAsync(string root)
    {
        string chatRoot=Path.Combine(root,"chat");var provider=new LocalProvider(Path.Combine(root,"ui-events.db"));
        var window=new ChatWindow(()=>ChatSession.CreateAsync(chatRoot),workItems:provider);int reads=0,aiCalls=0;
        window.AiSend=(_,_)=>{aiCalls++;throw new InvalidOperationException("Imported source must remain local.");};
        ScheduleRegistration? current=null;ScheduleReviewWindow? review=null;
        window.ForgetDrafts=()=>{review?.Close();review=null;current=null;};
        window.CanForgetDrafts=()=>current?.Busy!=true;
        window.ReviewRequested=result=>{current??=new ScheduleRegistration(result,provider);review=new ScheduleReviewWindow(current){Owner=window};review.Show();};
        window.ReadClipboardText=()=>{reads++;return "2026-10-22 오후 3시 합성 붙여넣기\n2026-10-23 오전 9시 다른 문장";};
        window.RegisterRequested=async result=>{current??=new ScheduleRegistration(result,provider);bool saved=await Save(current);return(saved,current.Notice);};
        window.Show();await window.Ready;Check(reads==0,"opening chat never reads clipboard");
        Click(window,"붙여넣어 일정 만들기");Check(reads==1&&window.CurrentDraft is null&&(await provider.ListAsync()).Count==0,"explicit paste only opens transient text selection preview");
        Click(window,"이 문장으로 일정 초안");await Task.Delay(50);Check(window.CurrentDraft is null,"multi-line paste is not silently reduced or bulk registered");
        var selection=Find<TextBox>(window).Single(x=>x!=window.Input&&x.Text.Contains("다른 문장"));selection.Select(0,selection.Text.IndexOf('\n'));
        Click(window,"이 문장으로 일정 초안");await WaitAsync(()=>window.Input.IsEnabled);
        Check(window.CurrentExtraction?.Source==WorkItemSource.Clipboard&&window.CurrentDraft?.Summary=="합성 붙여넣기"&&(await provider.ListAsync()).Count==0,"selected pasted sentence becomes unsaved source-labelled card");
        window.Width=420;await Task.Delay(40);SavePreview(window,"t24-clipboard-draft.png");
        Click(window,"수정");Check(review is not null&&Find<TextBlock>(review).Any(x=>x.Text.Contains("직접 붙여넣기")),"existing review editor shows imported source");
        review!.TitleInput.Text="수정한 합성 붙여넣기";await review.SaveAsync();review.Close();review=null;
        Click(window,"등록하기");await WaitAsync(()=>window.Input.IsEnabled);
        Check((await provider.ListAsync()).Single() is{Source:WorkItemSource.Clipboard,Body:null,Title:"수정한 합성 붙여넣기"},"edited WPF registration stores source once and no original body");
        Check(new ChatHistory(Path.Combine(chatRoot,"chat-history.db")).Read(DateTimeOffset.UtcNow).Count==0,"imported content and action are absent from persistent chat history");
        Click(window,"붙여넣어 일정 만들기");Click(window,"가져오기 취소");Check(!Find<TextBox>(window).Any(x=>x.Text.Contains("다른 문장")),"paste cancel discards temporary text preview");
        var store=new RecordingStore(Path.Combine(root,"ui-audio"));var info=store.CreateFixture();var recording=new RecordingWindow(store,enumerateDevices:()=>Array.Empty<RecordingDevice>());
        OwnedRecordingWindows.Add(recording);
        recording.ScheduleRequested=window.ImportScheduleAsync;recording.Show();await recording.InitializeAsync();
        RecordingTests.Field<ContextMenu>(recording,"libraryMenu").Items.OfType<MenuItem>().Single(x=>Equals(x.Header,"개발용 시험 도구")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        recording.UpdateLayout();
        Find<ListBox>(recording).Single().SelectedIndex=0;Click(recording,"합성 자료 전사 (모형)");await WaitAsync(()=>Find<Button>(recording).Single(x=>Equals(x.Content,"합성 자료 전사 (모형)")).IsEnabled);
        var field=typeof(RecordingWindow).GetField("transcript",BindingFlags.NonPublic|BindingFlags.Instance)!;var result=(RecordingResult)field.GetValue(recording)!;
        result.Segments[0]=result.Segments[0] with{Text="내일 오후 3시 합성 음성 회의"};typeof(RecordingWindow).GetMethod("RenderResult",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(recording,null);
        RecordingTests.ResultAction(recording,"이 전사 문장으로 일정 초안",0);await WaitAsync(()=>window.CurrentExtraction?.Source==WorkItemSource.Voice);
        Check((await provider.ListAsync()).Count==1&&window.CurrentDraft is not null,"actual recording item button forwards prepared segment with no auto-save");
        var prepared=result with{Summary=[new SummaryItem("내일 오전 9시 합성 후속 회의",[result.Segments[0].Id])]};field.SetValue(recording,prepared);
        typeof(RecordingWindow).GetMethod("RenderResult",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(recording,null);
        RecordingTests.ResultAction(recording,"이 요약으로 일정 초안",0);await WaitAsync(()=>window.CurrentExtraction?.Source==WorkItemSource.Meeting);
        Click(window,"등록하기");await WaitAsync(()=>window.Input.IsEnabled);
        Check((await provider.ListAsync()).Any(x=>x.Source==WorkItemSource.Meeting&&x.Body is null)&&(await provider.ListAsync()).Count==2,"actual summary action uses the same explicit confirmation and source-preserving storage");
        Find<ScrollViewer>(recording).First().ScrollToEnd();SavePreview(recording,"t24-recording-entry.png");
        RecordingTests.ResultAction(recording,"이 전사 문장으로 일정 초안",0);await WaitAsync(()=>window.CurrentExtraction?.Source==WorkItemSource.Voice);
        var old=window.CurrentExtraction!;Find<ListBox>(recording).Single().SelectedIndex=-1;
        Check(!await Save(new ScheduleRegistration(old,provider))&&(await provider.ListAsync()).Count==2,"changing recording selection invalidates already-open confirmation before database write");
        recording.Shutdown();await window.ClearAsync();Check(window.CurrentDraft is null&&(await provider.ListAsync()).Count==2,"clearing chat discards pending import but preserves confirmed event");
        window.ReadClipboardText=()=>throw new IOException("Synthetic locked clipboard");window.PreviewClipboard();
        Check(window.CurrentDraft is null&&window.Input.IsEnabled,"clipboard read failure keeps local composer usable without a pending action");
        Check(aiCalls==0,"clipboard, prepared recording and summary flows invoke no AI sender");
        var gate=new TaskCompletionSource();var slow=Input() with{RevalidateSource=()=>gate.Task};var importing=window.ImportScheduleAsync(slow);window.Close();gate.SetResult();await importing;
        Check((await provider.ListAsync()).Count==2,"closing during source verification discards late import without saving");
    }
    public static async Task VerifyRestartAsync(string root)
    {
        root=Path.GetFullPath(root);if(Path.GetDirectoryName(root)!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)||!Path.GetFileName(root).StartsWith("DesktopAgent-T24Inputs-",StringComparison.Ordinal)||
            (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||File.ReadAllText(Path.Combine(root,"ownership.txt"))!="T24 synthetic inputs")throw new IOException("Not an owned T24 fixture.");
        var rows=await new LocalProvider(Path.Combine(root,"events.db")).ListAsync();
        Check(rows.Count==5&&rows.All(x=>x.Body is null)&&new[]{WorkItemSource.Chat,WorkItemSource.Clipboard,WorkItemSource.Voice,WorkItemSource.Meeting}.All(s=>rows.Any(x=>x.Source==s)),"fresh process restores confirmed source metadata only, never pending text or actions");
    }
    private static async Task RestartAsync(string root)
    {
        var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add("--t24-inputs-read");start.ArgumentList.Add(root);
        using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
        try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));}catch(TimeoutException){process.Kill();throw;}
        Console.Write(await output);Check(process.ExitCode==0,"separate process source restart exits successfully: "+await error);
    }
    private sealed class Presenter:INotificationPresenter
    {public int Count;public List<NotificationCandidate> Items=new();public Task<bool> PresentAsync(NotificationBatch batch,CancellationToken ct=default){Count++;Items.AddRange(batch.Items);return Task.FromResult(true);}}
    private sealed class FaultProvider(IWorkItemProvider inner):IWorkItemProvider
    {
        public bool FailBefore,FailAfter,FailList;
        public Task InitializeAsync(CancellationToken ct=default)=>inner.InitializeAsync(ct);
        public Task<IReadOnlyList<WorkItem>> ListAsync(WorkItemQuery? query=null,CancellationToken ct=default)=>FailList?throw new IOException("T24 injected query failure"):inner.ListAsync(query,ct);
        public Task<WorkItem?> GetAsync(Guid id,CancellationToken ct=default)=>inner.GetAsync(id,ct);
        public Task<bool> UpdateAsync(WorkItem item,CancellationToken ct=default)=>inner.UpdateAsync(item,ct);
        public Task<bool> DeleteAsync(Guid id,CancellationToken ct=default)=>inner.DeleteAsync(id,ct);
        public async Task CreateAsync(WorkItem item,CancellationToken ct=default){if(FailBefore)throw new IOException("T24 before commit");await inner.CreateAsync(item,ct);if(FailAfter)throw new IOException("T24 after commit");}
    }
    private static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T match)yield return match;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var value in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return value;}
    private static void Click(Window window,string label,bool first=false){var buttons=Find<Button>(window).Where(x=>Equals(x.Content,label)&&x.IsEnabled);(first?buttons.First():buttons.Last()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static async Task WaitAsync(Func<bool> ready){for(int i=0;i<150&&!ready();i++)await Task.Delay(30);Check(ready(),"WPF operation finishes");}
    private static async Task RejectAsync(Func<Task> action,string message){bool refused=false;try{await action();}catch(Exception e)when(e is ArgumentException or InvalidOperationException or IOException or InvalidDataException){refused=true;}Check(refused,message);}
    private static void SavePreview(Window window,string file){window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..",".tools",file));png.Save(output);}
    private static void Check(bool value,string message){if(!value)throw new Exception("FAIL T24 inputs: "+message);Console.WriteLine("PASS T24 inputs: "+message);}
}
