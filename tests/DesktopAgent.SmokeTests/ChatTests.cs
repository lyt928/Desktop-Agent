using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Services;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features.Chat;

internal static class ChatTests
{
    internal static void Check(bool value,string label) { if(!value) throw new Exception("Chat: "+label); Console.WriteLine("PASS Chat: "+label); }
    public static async Task RunAsync()
    {
        await ChatWorkStateTests.RunAsync();
        var root=Path.Combine(Path.GetTempPath(),"DesktopAgent-Chat-"+Guid.NewGuid());
        using var session=await ChatSession.CreateAsync(root);
        Check((await session.SendAsync("합성 질문","chat.answer"))?.Status==AiStatus.Answer,"fixed answer");
        Check((await session.SendAsync(FixedMockAiProvider.ExactSchedule,"schedule.draft"))?.Status==AiStatus.Draft && session.Draft?.Start is not null,"exact synthetic draft");
        Check((await session.SendAsync("합성 모호한 입력","schedule.draft"))?.Status==AiStatus.NeedsInput && session.Draft?.Start is null,"unknown input never invents a date");
        Check((await session.SendAsync("합성","unsupported"))?.Status==AiStatus.Rejected,"unapproved operation rejected");
        Check((await session.SendAsync(new string('가',8000),"chat.answer"))?.Status==AiStatus.Rejected,"oversize rejected");
        Check((await session.ReadAsync()).Count==3,"only successful replies retained");
        Check((await session.ReadAsync()).All(x=>x.Result.Draft is null),"pending action is not persisted with conversation history");
        using(var reopened=await ChatSession.CreateAsync(root)) Check((await reopened.ReadAsync()).Count==3 && reopened.Draft is null,"history reopens without reviving a draft");
        await session.ClearAsync(); Check((await session.ReadAsync()).Count==0 && session.Draft is null,"explicit deletion clears history and pending draft");
        var ledger=new MockUsageLedger(Path.Combine(root,"mock-usage.db"));
        Check(ledger.Read(new MockPolicy(),DateTimeOffset.UtcNow).Length>0,"deletion preserves usage ledger");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var history=new ChatHistory(Path.Combine(root,"expiry.db"));
        var exchange=new ChatExchange("합성",new AiResult(AiRequestIds.Create(now),AiStatus.Answer,"합성"));
        history.Save(exchange,now); history.Save(exchange,now.AddDays(29));
        Check(history.Read(now.AddDays(30).AddMilliseconds(-1)).Count==1,"retention boundary before expiry");
        Check(history.Read(now.AddDays(30)).Count==0,"retry does not extend 30 day expiry");
        var delayed=new Delayed(); var slowLedger=new MockUsageLedger(Path.Combine(root,"slow.db"));
        using var slow=new ChatSession(new MockAiService(slowLedger,delayed),slowLedger,new ChatHistory(Path.Combine(root,"slow-history.db")));
        var running=slow.SendAsync("합성 지연","chat.answer"); await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(await slow.SendAsync("합성 중복","chat.answer") is null,"double send blocked");
        await slow.ClearAsync(); delayed.Release.SetResult(); await running;
        Check((await slow.ReadAsync()).Count==0&&slow.Draft is null,"late reply cannot undo deletion");
        var limitLedger=new MockUsageLedger(Path.Combine(root,"limit.db"));
        using var limited=new ChatSession(new MockAiService(limitLedger,new FixedMockAiProvider(),new MockPolicy(DayLimit:1)),limitLedger,new ChatHistory(Path.Combine(root,"limit-history.db")));
        Check((await limited.SendAsync("합성","chat.answer"))?.Status==AiStatus.Rejected,"mock budget enforced without API");
        var failurePath=Path.Combine(root,"failure-history.db");
        var failureHistory=new ChatHistory(failurePath);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=failurePath,Pooling=false}.ToString())) {
            db.Open(); using var command=db.CreateCommand(); command.CommandText="DROP TABLE chat_history"; command.ExecuteNonQuery();
        }
        var failureLedger=new MockUsageLedger(Path.Combine(root,"failure-ledger.db"));
        using var failure=new ChatSession(new MockAiService(failureLedger,new FixedMockAiProvider()),failureLedger,failureHistory);
        Check(await failure.SendAsync(FixedMockAiProvider.ExactSchedule,"schedule.draft") is null&&failure.Draft is null,"history write failure cannot expose an unsaved result");
        var failureWindow=new ChatWindow(()=>Task.FromResult(failure)); failureWindow.Show(); await failureWindow.Ready;
        var inputPeer=new System.Windows.Automation.Peers.TextBoxAutomationPeer(failureWindow.Input);
        Check(inputPeer.GetName()=="메시지 입력"&&inputPeer.GetHelpText().Contains("Shift+Enter"),"input exposes purpose and keyboard instructions through UI Automation");
        failureWindow.Input.Text="합성 보존"; await failureWindow.SendAsync("chat.answer");
        Check(failureWindow.Input.Text=="합성 보존","failed local write preserves WPF input for retry"); failureWindow.Close();
        var menu=FeatureCatalog.Groups.SelectMany(x=>x.Entries).Single(x=>x.Id=="Chat");
        Check(menu.CanOpen,"chat menu enabled"); menu.Open!(); menu.Open!();
        var windows=Application.Current.Windows.OfType<ChatWindow>().ToArray(); Check(windows.Length==1,"menu reuses single chat window");
        var window=windows[0]; await window.Ready; window.Input.Text="2026-10-14 오후 3시 팀 회의"; await window.ExtractScheduleAsync();
        Check(window.CurrentDraft?.StartTime==new TimeOnly(15,0)&&window.Input.Text!="","WPF input to local schedule extraction");
        window.UpdateLayout();
        var preview=Environment.GetEnvironmentVariable("DESKTOP_AGENT_CHAT_PREVIEW");
        if(preview is not null) { var bmp=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32); bmp.Render(window); var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); using var stream=File.Create(preview); png.Save(stream); }
        await window.ClearAsync(); Check(window.CurrentDraft is null,"WPF deletion invalidates draft"); window.Close();
    }
    private sealed class Delayed : IMockAiProvider
    {
        public TaskCompletionSource Entered { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<MockReply> SendAsync(AiRequest request,CancellationToken cancellationToken)
        { Entered.SetResult(); await Release.Task; return new MockReply(AiStatus.Answer,"합성 늦은 답변",null,new AiUsage(100,40),"delayed"); }
    }
}
