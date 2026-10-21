using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.AiRelay;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.FileOrganization;

internal static class ChatAiTests
{
    private const string Token = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private static AiTaskDraft Todo => new("todo", "합성 보고서", "2026-10-22", "15:00", null, null, null, null, "확인하세요.");
    private static AiRequest Request(string text = "합성 현재 문장")
    { var now = DateTimeOffset.UtcNow; return new(AiRequestIds.Create(now), "task.draft", 1, text, now, "Asia/Seoul", now.AddSeconds(100), TaskAiContract.Scope, Mode: "live"); }

    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T14Ai-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "ownership.txt"), "T14 AI synthetic fixture");
        try { await BoundaryAsync(root); await UiAsync(root); }
        finally
        {
            foreach(var window in Application.Current.Windows.OfType<ChatWindow>().ToArray())window.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Path.GetDirectoryName(Path.GetFullPath(root)) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(root).StartsWith("DesktopAgent-T14Ai-", StringComparison.Ordinal) ||
                (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0) ||
                File.ReadAllText(Path.Combine(root, "ownership.txt")) != "T14 AI synthetic fixture") throw new IOException("Unsafe cleanup.");
            Directory.Delete(root, true);
        }
    }

    // Explicit opt-in diagnostic only; never part of the ordinary/full smoke run.
    // A verified conflicting existing ID must be rejected BEFORE any reservation/provider call.
    public static async Task CheckConfiguredConnectionAsync()
    {
        string path=Path.Combine(RelaySecrets.DefaultDirectory,"live-usage.db");
        if(!File.Exists(path))throw new IOException("Existing trial ledger required; never create a fresh grant.");
        var ledger=new LiveUsageLedger(path);var before=ledger.Read(LiveTrial.Policy,DateTimeOffset.UtcNow);
        var existing=before.First(x=>x.Operation=="task.draft"&&x.State=="settled");
        var request=Request("합성 연결 경계 검사") with {RequestId=existing.RequestId,InputVersion=2};
        string fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        if(fingerprint==existing.Fingerprint)throw new InvalidOperationException("Probe must conflict with an already charged request.");
        using var connection=new ChatAiConnection();var result=await connection.SendAsync(request,CancellationToken.None);
        var after=ledger.Read(LiveTrial.Policy,DateTimeOffset.UtcNow);
        Check(result.ErrorCode=="request_conflict"&&after.Sum(x=>x.Attempts)==before.Sum(x=>x.Attempts)&&
            after.Sum(x=>x.CommittedMicroUsd)==before.Sum(x=>x.CommittedMicroUsd),"configured App gateway starts fixed companion, reads DPAPI access token and reaches relay without another provider call or budget change");
    }

    private static async Task BoundaryAsync(string root)
    {
        var handler = new ProviderHandler(); using var http = new HttpClient(handler);
        var ledger = new LiveUsageLedger(Path.Combine(root, "shared.db"));
        var provider = new OpenAiTextProvider(http, () => "sk-synthetic-only", allowChatTasks: true);
        var service = new LiveAiService(ledger, provider, allowChatTasks: true);
        var request = Request();
        var legacyOnly = new LiveAiService(ledger, provider);
        Check((await legacyOnly.SendAsync(new("team"), request)).Status == AiStatus.Rejected && handler.Calls == 0, "old fixture service rejects new chat scope before provider");
        var noGrant = request with { ConsentScopeId = "synthetic-text-v1" };
        Check((await service.SendAsync(new("team"), noGrant)).ErrorCode == "scope_denied" && handler.Calls == 0, "task operation requires exact approved scope");
        var result = await service.SendAsync(new("team"), request);
        Check(result.Status == AiStatus.Draft && result.TaskDraft == Todo && !result.IsExecutionSuccess && result.SettledMicroUsd == 104, "typed task draft uses existing durable reservation and usage settlement");
        using (var body = JsonDocument.Parse(handler.Body!))
        {
            var sent = body.RootElement;
            Check(sent.GetProperty("input").GetString() == request.SelectedText && !handler.Body!.Contains("history"), "only current text is sent with no conversation or file context");
            Check(sent.GetProperty("model").GetString() == "gpt-4.1-mini" && !sent.GetProperty("store").GetBoolean() &&
                sent.GetProperty("tools").GetArrayLength() == 0 && sent.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean(), "provider request fixes approved model, store false, strict schema and zero tools");
        }
        await service.SendAsync(new("team"), request);
        Check(handler.Calls == 1 && (await service.SendAsync(new("team"), request with { SelectedText = "changed" })).ErrorCode == "request_conflict", "duplicate or altered request cannot cause another provider send");
        foreach (var bad in new[] {
            Todo with { Kind="shell" }, Todo with { Date="2026-02-30" }, Todo with { Date=null },
            Todo with { Seconds=1 }, Todo with { EndTime="16:00" }, Todo with { Category="smuggled" },
            new AiTaskDraft("schedule","합성", "2026-10-22","15:00","14:00",null,null,null,""),
            new AiTaskDraft("timer","합성",null,null,null,0,null,null,"") })
            Check(!bad.Valid(), "invalid kind or irrelevant/invalid fields are rejected: " + bad.Kind);
        foreach (var badJson in new[] { JsonSerializer.Serialize(Todo).TrimEnd('}') + ",\"command\":\"cmd.exe\"}", "{\"kind\":\"todo\",\"title\":\"합성\"}" })
        {
            handler.Output = badJson;
            var bad = await service.SendAsync(new("team"), Request());
            Check(bad.Status == AiStatus.Rejected && bad.TaskDraft is null && bad.SettledMicroUsd == 104, "unknown or missing JSON fields reject output after observed usage is charged");
        }
        handler.Output = JsonSerializer.Serialize(Todo with { Kind="shell" });
        Check((await service.SendAsync(new("team"), Request())).ErrorCode == "invalid_output", "malicious model output never becomes an execution request");
        handler.Output = JsonSerializer.Serialize(Todo);
        using (var disabledHttp = new HttpClient(handler, disposeHandler:false))
        {
            bool refused = false;
            try { await new OpenAiTextProvider(disabledHttp, () => throw new Exception("must not read key")).SendAsync(Request(), CancellationToken.None); }
            catch (AiNotSentException) { refused=true; }
            Check(refused, "provider also defaults to fixture-only without new grant");
        }
        string db = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root,"shared.db")));
        Check(!db.Contains(request.SelectedText) && !db.Contains("sk-synthetic") && !db.Contains(Todo.Title), "shared usage ledger stores no input, output or credentials");

        var hostProvider = new Probe(); string authority=Path.Combine(root,"host");
        await using(var host=RelayHost.Build(authority,Token,hostProvider,0,allowChatTasks:true))
        {
            await host.StartAsync();
            using var client=new LocalAiRelayClient(new Uri(host.Urls.Single()),Token,new LocalAiResultStore(Path.Combine(root,"no-cache.db")),cacheResults:false);
            var legacy=Request(LiveTrial.Chat) with { Operation="chat.answer",ConsentScopeId="synthetic-text-v1" };
            Check((await client.SendAsync(legacy)).Status==AiStatus.Answer,"old approved fixture and new chat scope use the same relay authority");
            var one=Request();var reply=await client.SendAsync(one);
            Check(reply.TaskDraft==Todo&&hostProvider.Calls==2,"real loopback client transfers typed draft through authenticated relay");
            Check((await client.SendAsync(one)).Status==AiStatus.ResultUnavailable&&hostProvider.Calls==2,"session-only task result cannot replay an action or resend after duplicate");
            Check(new LocalAiResultStore(Path.Combine(root,"no-cache.db")).Read(one.RequestId,DateTimeOffset.UtcNow) is null,"chat path keeps no second content cache after conversation deletion");
            for(int i=2;i<10;i++)await client.SendAsync(Request());
            Check((await client.SendAsync(Request())).ErrorCode=="budget_exceeded"&&hostProvider.Calls==10,"new scope still shares original ten-send trial cap");
            await host.StopAsync();
        }
        await using(var restarted=RelayHost.Build(authority,Token,hostProvider,0,allowChatTasks:true))
        {
            await restarted.StartAsync();
            using var client=new LocalAiRelayClient(new Uri(restarted.Urls.Single()),Token,new LocalAiResultStore(Path.Combine(root,"restart-cache.db")),false);
            Check((await client.SendAsync(Request())).ErrorCode=="budget_exceeded"&&hostProvider.Calls==10,"restart preserves consumed shared budget without new pool");
            await restarted.StopAsync();
        }
        var expired = new LiveAiService(new LiveUsageLedger(Path.Combine(root,"expired.db")), hostProvider,()=>LiveTrial.ExpiresAt, true);
        Check((await expired.SendAsync(new("team"),Request())).Status==AiStatus.Rejected&&hostProvider.Calls==10,"expired grant cannot send current chat text");
    }

    private static async Task UiAsync(string root)
    {
        var storage=new StorageSession();await storage.LoadAsync();await storage.CreateCategoryAsync("보고서");var category=storage.Categories.Single();
        var local=new LocalProvider(Path.Combine(root,"events.db"));
        var tools=new LocalTaskService(local,new LocalTaskStore(Path.Combine(root,"tasks.db")),storage);
        var window=new ChatWindow(()=>ChatSession.CreateAsync(Path.Combine(root,"chat")),workItems:local,taskTools:tools);
        int sends=0;AiTaskDraft next=Todo;
        window.AiSend=(r,_)=> { sends++;return Task.FromResult(new AiResult(r.RequestId,AiStatus.Draft,SettledMicroUsd:104){TaskDraft=next,CostBasis="provider_usage_estimate"}); };
        window.Show();await window.Ready;
        window.Input.Text="합성 자유 문장";window.PreviewAi();
        window.Width=420;window.UpdateLayout();SavePreview(window,"t14-ai-consent.png");
        Check(sends==0&&Find<Button>(window).Any(x=>Equals(x.Content,"이 문장 전송")),"actual WPF preview never sends before explicit confirmation");
        window.Input.Text="합성 수정 문장";Click(window,"이 문장 전송");await Task.Delay(30);
        Check(sends==0,"edited input cannot be sent through stale preview");
        window.PreviewAi();Click(window,"이 문장 전송");await WaitAsync(()=>window.Input.IsEnabled);
        var id=window.CurrentLocalDraft!.Id;
        Check(sends==1&&window.CurrentLocalDraft.Kind==LocalTaskKind.Todo&&await local.GetAsync(id) is null,"AI Todo is editable draft with zero writes before confirmation");
        SavePreview(window,"t14-ai-draft.png");
        Click(window,"확인하고 저장");await WaitAsync(()=>window.Input.IsEnabled);
        Check((await local.GetAsync(id)) is {Type:WorkItemType.Todo,RemindAt:null},"explicit WPF confirm stores Todo through validated local tool without automatic reminder");
        next=new("timer","집중",null,null,null,1500,null,null,"");window.Input.Text="합성 타이머";await window.SendAiAsync(window.Input.Text);
        Click(window,"확인하고 저장");await WaitAsync(()=>window.Input.IsEnabled);
        Check((await tools.SavedAsync()).Single().Seconds==1500,"AI timer only saves reusable stopped settings");
        next=new("file_rule","합성 규칙",null,null,null,null,".pdf","보고서","");window.Input.Text="합성 파일 분류";await window.SendAiAsync(window.Input.Text);
        Check(window.CurrentLocalDraft?.CategoryId==category.Id,"AI category name maps locally without sending warehouse list");
        Click(window,"확인하고 저장");await WaitAsync(()=>window.Input.IsEnabled);
        Check((await tools.SavedAsync()).Count==2,"AI file rule stores only after confirm, without applying it");
        next=new("schedule","합성 회의","2026-10-22","15:00","15:30",null,null,null,"");window.Input.Text="합성 일정";await window.SendAiAsync(window.Input.Text);
        Check(window.CurrentDraft?.StartTime==new TimeOnly(15,0)&&window.CurrentDraft?.EndTime==new TimeOnly(15,30)&&(await local.ListAsync()).Count==1,"AI schedule uses existing review card and never auto-registers");
        next=new("memo","합성 임시 메모",null,null,null,null,null,null,"");window.Input.Text="합성 메모";await window.SendAiAsync(window.Input.Text);
        Check(window.CurrentLocalDraft?.Kind==LocalTaskKind.Memo,"AI memo routes to temporary local note draft");
        next=Todo with {Kind="shell"};window.Input.Text="합성 잘못된 출력";await window.SendAiAsync(window.Input.Text);
        Check(window.CurrentLocalDraft is null&&window.Input.Text=="합성 잘못된 출력","WPF independently refuses out-of-scope provider output and preserves input");
        var gate=new TaskCompletionSource<AiResult>();AiRequest? captured=null;
        window.AiSend=(r,_)=> { captured=r;sends++;return gate.Task; };
        window.Input.Text="합성 늦은 응답";var pending=window.SendAiAsync(window.Input.Text);
        await window.ClearAsync();gate.SetResult(new AiResult(captured!.RequestId,AiStatus.Draft){TaskDraft=Todo});await pending;
        Check(window.CurrentLocalDraft is null&&window.Input.Text==""&&new ChatHistory(Path.Combine(root,"chat","chat-history.db")).Read(DateTimeOffset.UtcNow).Count==0,"clear cancels pending request and discards late response with empty history");
        gate = new TaskCompletionSource<AiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken shutdownToken = default;
        window.AiSend = (r, token) => { captured = r; shutdownToken = token; sends++; return gate.Task; };
        window.Input.Text = "합성 종료 대기";
        pending = window.SendAiAsync(window.Input.Text);
        int beforeDuplicate = sends;
        await window.SendAiAsync(window.Input.Text);
        Check(sends == beforeDuplicate, "RF05 duplicate AI invocation does not reach provider");
        var shutdown = window.ShutdownAsync();
        Check(shutdownToken.IsCancellationRequested && !shutdown.IsCompleted && window.IsVisible,
            "RF05 window shutdown cancels AI but waits for its actual completion");
        gate.SetResult(new AiResult(captured!.RequestId, AiStatus.Draft) { TaskDraft = Todo });
        await pending; await shutdown;
        Check(!window.IsVisible && window.CurrentLocalDraft is null,
            "RF05 shutdown ignores late AI draft and closes after draining work");
        Check(File.Exists(ChatAiConnection.RelayExecutable()),"App resolves fixed built companion without arbitrary command input");
    }

    private sealed class Probe : IAiProvider
    { public int Calls;public Task<MockReply> SendAsync(AiRequest r,CancellationToken ct){Calls++;return Task.FromResult(r.Operation=="chat.answer"
        ? new MockReply(AiStatus.Answer,"합성 답변",null,new(100,40),"model-response")
        : new MockReply(AiStatus.Draft,null,null,new(100,40),"model-response"){TaskDraft=Todo});} }
    private sealed class ProviderHandler : HttpMessageHandler
    {
        public int Calls;public string? Body;public string Output=JsonSerializer.Serialize(Todo);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;Body=await request.Content!.ReadAsStringAsync(ct);
            string json=JsonSerializer.Serialize(new {id="model-response",status="completed",usage=new {input_tokens=100,output_tokens=40},
                output=new[]{new {type="message",content=new[]{new {type="output_text",text=Output}}}}});
            return new(HttpStatusCode.OK){Content=new StringContent(json)};
        }
    }
    private static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    { if(root is T match)yield return match;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var value in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return value; }
    private static void Click(Window window,string label)=>Find<Button>(window).Last(x=>Equals(x.Content,label)&&x.IsEnabled).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task WaitAsync(Func<bool> ready){for(int i=0;i<100&&!ready();i++)await Task.Delay(30);Check(ready(),"WPF operation finishes");}
    private static void SavePreview(Window window,string file)
    {window.UpdateLayout();var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..",".tools",file));png.Save(output);}
    private static void Check(bool value,string message){if(!value)throw new Exception("FAIL T14 AI: "+message);Console.WriteLine("PASS T14 AI: "+message);}
}
