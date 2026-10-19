using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DesktopAgent.AiRelay;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Recording;
using DesktopAgent.Features.ScheduleAutomation;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using NAudio.Wave;
using DesktopAgent.Features.Chat;

internal static class RecordingProcessingTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.UtcNow;
    private const string Sentence="2026-10-22 오후 3시 합성 보고서 검토";
    private static void Check(bool ok,string message){if(!ok)throw new Exception("T13 AI: "+message);Console.WriteLine("PASS: T13 AI "+message);}
    private sealed class Provider(Func<RecordingAiRequest,CancellationToken,Task<RecordingProviderReply>>? handler=null):IRecordingAiProvider
    {
        public int Calls;
        public Task<RecordingProviderReply> SendAsync(RecordingAiRequest r,CancellationToken c)
        {Interlocked.Increment(ref Calls);return handler?.Invoke(r,c)??Task.FromResult(Reply(r));}
    }
    private static RecordingProviderReply Reply(RecordingAiRequest r)=>r.Operation=="recording.transcribe"
        ?new([new(r.RecordingId+":0",0,r.SourceSeconds,Sentence)],null,new(0,0,(decimal)Math.Ceiling(r.SourceSeconds)),"synthetic-audio")
        :new(null,[new(Sentence,[r.Segments![0].Id])],new(150,40),"synthetic-summary");
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> act):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken c)=>act(r);}
    private sealed class TextProvider:IAiProvider{public Task<MockReply> SendAsync(AiRequest r,CancellationToken c)=>throw new Exception("text must not be called");}
    private static RecordingAiRequest Request(RecordingStore store,RecordingInfo info,bool summary=false)=>
        new(AiRequestIds.Create(Now),summary?"recording.summary":"recording.transcribe",info.Id,info.Sha256!,info.DurationSeconds,Now.AddMinutes(1),
            summary?null:store.ProcessingAudio(info),summary?[new(info.Id+":0",0,info.DurationSeconds,Sentence)]:null);
    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T13Processing-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root,"ownership.txt"),"synthetic T13");
        try
        {
            var store=new RecordingStore(root);var info=store.CreateFixture();var request=Request(store,info);
            await ServiceAsync(root,store,info,request);await ProviderAsync(request);await HttpAsync(root,request);
            await StoreAsync(root,store,info);await UiAsync(root,store);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if(Path.GetDirectoryName(Path.GetFullPath(root))!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)||
                !Path.GetFileName(root).StartsWith("DesktopAgent-T13Processing-")||File.ReadAllText(Path.Combine(root,"ownership.txt"))!="synthetic T13"||
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))throw new IOException();
            Directory.Delete(root,true);
        }
    }
    public static async Task CheckConfiguredConnectionAsync()
    {
        string directory=RelaySecrets.DefaultDirectory;var ledger=new RecordingUsageLedger(Path.Combine(directory,"live-usage.db"));
        string before=JsonSerializer.Serialize(ledger.Read());
        using(var connection=new ChatAiConnection())
        {
            // Deliberately invalid operation: host must reject before reserving or calling a provider.
            var r=new RecordingAiRequest(AiRequestIds.Create(DateTimeOffset.UtcNow),"connection.probe","invalid","",0,DateTimeOffset.UtcNow.AddSeconds(60));
            var outcome=await connection.SendRecordingAsync(r,CancellationToken.None);
            Check(outcome.Status==AiStatus.Rejected,"configured app connection launches fixed relay and authenticates without provider call");
        }
        Check(JsonSerializer.Serialize(ledger.Read())==before,"configured connection check consumes no extra T13 calls or cost");
        string root=Path.Combine(directory,"T13SyntheticDev");
        if(File.ReadAllText(Path.Combine(root,"development-trial.once"))!="T13 synthetic speech only; maximum two calls / USD .01")throw new IOException();
        string id=Directory.GetDirectories(root).Select(Path.GetFileName).Single(x=>Guid.TryParseExact(x,"N",out _))!;
        var store=new RecordingStore(root);var info=store.Read(id);
        if(!info.Synthetic||info.Device!="T13 offline synthetic speech")throw new IOException();
        var state=await new RecordingProcessor(store,(_,_)=>throw new Exception("no more sends")).ReopenAsync(id);
        int index=Array.FindIndex(state.Result!.Summary,x=>x.Text.Contains("10월"));
        var input=await RecordingScheduleAdapter.FromSummaryAsync(store,state.Result,index);await input.RevalidateSource!();
        Check(input.Source==DesktopAgent.Common.Events.WorkItemSource.Meeting&&input.Text==state.Result.Summary[index].Text,"actual synthetic provider result reopens and feeds T24 without another model call");
    }
    private static async Task ServiceAsync(string root,RecordingStore store,RecordingInfo info,RecordingAiRequest request)
    {
        var ledger=new RecordingUsageLedger(Path.Combine(root,"service.db"));var provider=new Provider();var service=new RecordingAiService(ledger,provider,()=>Now);
        var result=await service.SendAsync(request);Check(result.Status==AiStatus.Answer&&result.SettledMicroUsd==400,"duration usage settles at whisper rate");
        var duplicate=await new RecordingAiService(new RecordingUsageLedger(Path.Combine(root,"service.db")),provider,()=>Now).SendAsync(request);
        Check(duplicate.Status==AiStatus.ResultUnavailable&&provider.Calls==1,"restart duplicate does not call provider");
        Check((await service.SendAsync(request with{SourceHash=new string('A',64)})).ErrorCode=="request_conflict","same ID changed content rejected");
        var invalid=new[]{request with{RequestId="bad"},request with{Scope="other"},request with{SourceSeconds=301},request with{Audio=[1,2,3]},request with{Operation="shell"},request with{Deadline=Now.AddMinutes(3)},request with{RecordingId="../outside"},request with{SourceHash="bad"}};
        foreach(var bad in invalid)Check((await service.SendAsync(bad)).Status==AiStatus.Rejected,"invalid input rejected before reserve: "+(bad.Operation=="shell"?"operation":bad.RequestId=="bad"?"id":bad.Scope=="other"?"scope":bad.SourceSeconds==301?"duration":bad.Audio?.Length==3?"audio":bad.Deadline>Now.AddMinutes(2)?"deadline":bad.RecordingId.Contains('/')?"recording id":"hash"));
        Check(ledger.Read().Length==1&&provider.Calls==1,"invalid inputs consume no grant");
        Check((await new RecordingAiService(ledger,provider,()=>RecordingAiPolicy.ExpiresAt).SendAsync(request)).Status==AiStatus.Rejected,"grant expires at approved KST boundary");
        var summary=Request(store,info,true);var summarized=await service.SendAsync(summary);
        Check(summarized.Status==AiStatus.Answer&&summarized.SettledMicroUsd==124&&summarized.Result!.Summary[0].SegmentIds[0]==info.Id+":0","summary text usage and evidence validated");
        var badCitation=new Provider((r,c)=>Task.FromResult(new RecordingProviderReply(null,[new("invented",["unknown"])],new(100,10),"bad")));
        var charged=await new RecordingAiService(ledger,badCitation,()=>Now).SendAsync(summary with{RequestId=AiRequestIds.Create(Now)});
        Check(charged.Status==AiStatus.Rejected&&charged.SettledMicroUsd==56,"invalid citations still settle actual usage");
        var impossible=new Provider((r,c)=>Task.FromResult(Reply(r)with{Usage=new(0,0,9999)}));
        var unknown=await new RecordingAiService(ledger,impossible,()=>Now).SendAsync(request with{RequestId=AiRequestIds.Create(Now)});
        Check(unknown.Status==AiStatus.PendingSettlement&&unknown.SettledMicroUsd is null,"impossible usage preserves reservation");
        var noSend=new Provider((r,c)=>throw new AiNotSentException());
        var notSent=await new RecordingAiService(ledger,noSend,()=>Now).SendAsync(request with{RequestId=AiRequestIds.Create(Now)});
        Check(notSent.Status==AiStatus.NotSent&&notSent.SettledMicroUsd==0,"proof of no transmission releases cost only");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        int before=ledger.Read().Length;Check((await service.SendAsync(request with{RequestId=AiRequestIds.Create(Now)},cancelled.Token)).Status==AiStatus.NotSent&&ledger.Read().Length==before,"pre-send cancellation reserves nothing");
        var arrived=new TaskCompletionSource();var release=new TaskCompletionSource<RecordingProviderReply>();
        var delayed=new Provider(async(r,c)=>{arrived.SetResult();return await release.Task;});
        var lateService=new RecordingAiService(ledger,delayed,()=>Now);using var cancel=new CancellationTokenSource();var lateRequest=request with{RequestId=AiRequestIds.Create(Now)};
        var pending=lateService.SendAsync(lateRequest,cancel.Token);await arrived.Task;cancel.Cancel();var stopped=await pending;
        Check(stopped.Status==AiStatus.Cancelled&&ledger.Read().Single(x=>x.RequestId==lateRequest.RequestId).State=="pending","cancel after send holds durable reservation");
        release.SetResult(Reply(lateRequest));await lateService.WaitForObservedRequestsAsync();
        Check(ledger.Read().Single(x=>x.RequestId==lateRequest.RequestId).SettledMicroUsd==400,"late observed response settles without exposing cancelled result");
        var timedRelease=new TaskCompletionSource<RecordingProviderReply>();var timedProvider=new Provider((r,c)=>timedRelease.Task);
        var timed=new RecordingAiService(ledger,timedProvider);var shortRequest=request with{RequestId=AiRequestIds.Create(DateTimeOffset.UtcNow),Deadline=DateTimeOffset.UtcNow.AddMilliseconds(120)};
        var timeout=await timed.SendAsync(shortRequest);Check(timeout.Status==AiStatus.PendingSettlement,"deadline returns even when provider ignores cancellation");timedRelease.SetResult(Reply(shortRequest));await timed.WaitForObservedRequestsAsync();
        var counts=new RecordingUsageLedger(Path.Combine(root,"count.db"));var countProvider=new Provider();var countService=new RecordingAiService(counts,countProvider,()=>Now);
        for(int i=0;i<10;i++)await countService.SendAsync(request with{RequestId=AiRequestIds.Create(Now)});
        Check((await countService.SendAsync(request with{RequestId=AiRequestIds.Create(Now)})).ErrorCode=="recording_budget_exceeded"&&countProvider.Calls==10,"ten-call grant cannot be reset by new IDs");
        var money=new RecordingUsageLedger(Path.Combine(root,"money.db"));var longStore=new RecordingStore(Path.Combine(root,"long"));var longInfo=longStore.Create("synthetic 300s",true);
        using(var writer=new WaveFileWriter(longStore.AudioPath(longInfo.Id),new WaveFormat(16000,16,1)))writer.Write(new byte[9_600_000],0,9_600_000);
        longInfo=longStore.Finish(longInfo.Id,"Saved");var longRequest=Request(longStore,longInfo);var unknownProvider=new Provider((r,c)=>throw new HttpRequestException());var moneyService=new RecordingAiService(money,unknownProvider,()=>Now);
        for(int i=0;i<3;i++)await moneyService.SendAsync(longRequest with{RequestId=AiRequestIds.Create(Now)});
        Check((await moneyService.SendAsync(longRequest with{RequestId=AiRequestIds.Create(Now)})).ErrorCode=="recording_budget_exceeded"&&money.Read().Sum(x=>x.CommittedMicroUsd)==90_300,"unknown transmission cost counts toward USD .10 cap");
        string json=JsonSerializer.Serialize(ledger.Read());Check(!json.Contains(Sentence)&&!json.Contains("\"Audio\":")&&!json.Contains("\"Segments\":")&&!json.Contains(root),"usage ledger contains no source body or path");
        var old=new LiveUsageLedger(Path.Combine(root,"service.db"));string oldBefore=JsonSerializer.Serialize(old.Read(LiveTrial.Policy,Now));ledger.Read();Check(JsonSerializer.Serialize(old.Read(LiveTrial.Policy,Now))==oldBefore,"additional grant leaves legacy chat tables unchanged");
        var concurrentLedger=new RecordingUsageLedger(Path.Combine(root,"concurrent.db"));var concurrentProvider=new Provider();var concurrent=new RecordingAiService(concurrentLedger,concurrentProvider,()=>Now);
        var repeated=request with{RequestId=AiRequestIds.Create(Now)};
        await Task.WhenAll(Enumerable.Range(0,8).Select(_=>concurrent.SendAsync(repeated)));
        Check(concurrentProvider.Calls==1&&concurrentLedger.Read().Length==1,"simultaneous clients reserve one provider call atomically");
        using(var db=new SqliteConnection("Data Source="+Path.Combine(root,"concurrent.db")))
        {db.Open();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE recording_ai_meta SET policy='changed'";cmd.ExecuteNonQuery();}
        Check((await concurrent.SendAsync(request with{RequestId=AiRequestIds.Create(Now)})).ErrorCode=="ledger_unavailable"&&concurrentProvider.Calls==1,"changed grant policy fails closed instead of resetting budget");
    }
    private static async Task ProviderAsync(RecordingAiRequest r)
    {
        string? multipart=null,body=null;int calls=0;
        using var http=new HttpClient(new Handler(async m=>
        {
            calls++;Check(m.Headers.Authorization?.Parameter=="synthetic-key"&&m.Method==HttpMethod.Post,"provider uses scoped authenticated POST");
            if(m.RequestUri!.AbsolutePath.EndsWith("transcriptions"))
            {
                multipart=await m.Content!.ReadAsStringAsync();
                return new(HttpStatusCode.OK){Content=new StringContent("{\"usage\":{\"type\":\"duration\",\"seconds\":4},\"segments\":[{\"start\":0,\"end\":4,\"text\":\"synthetic report\"}]}")};
            }
            body=await m.Content!.ReadAsStringAsync();
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{id="synthetic",status="completed",usage=new{input_tokens=100,output_tokens=25},output=new[]{new{type="message",content=new[]{new{type="output_text",text=JsonSerializer.Serialize(new{items=new[]{new{text=Sentence,segmentIds=new[]{r.RecordingId+":0"}}}})}}}}}))};
        }));
        var provider=new OpenAiRecordingProvider(http,()=>"synthetic-key");var audio=await provider.SendAsync(r,CancellationToken.None);
        Check(audio.Segments![0].Id==r.RecordingId+":0"&&audio.Usage.AudioSeconds==4,"provider assigns stable segment IDs and duration usage");
        Check(multipart!.Contains("whisper-1")&&multipart.Contains("verbose_json")&&multipart.Contains("timestamp_granularities[]")&&multipart.Contains("selected.wav")&&!multipart.Contains("original.wav"),"audio multipart sends selected bytes with neutral name and segment timestamps");
        var sum=r with{Operation="recording.summary",Audio=null,Segments=audio.Segments};var summary=await provider.SendAsync(sum,CancellationToken.None);
        using var parsed=JsonDocument.Parse(body!);var b=parsed.RootElement;
        Check(!b.GetProperty("store").GetBoolean()&&!b.GetProperty("background").GetBoolean()&&b.GetProperty("tools").GetArrayLength()==0&&b.GetProperty("model").GetString()=="gpt-4.1-mini"&&summary.Summary!.Length==1,"summary uses strict grounded schema without tools or background storage");
        int before=calls;bool rejected=false;try{await provider.SendAsync(r with{Scope="unapproved"},CancellationToken.None);}catch(AiNotSentException){rejected=true;}Check(rejected&&calls==before,"provider independently blocks unapproved scope");
        using var malformedHttp=new HttpClient(new Handler(m=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"usage\":{\"type\":\"duration\",\"seconds\":4},\"segments\":[{\"start\":0,\"end\":99,\"text\":\"wrong\"}]}")})));
        var invalid=await new OpenAiRecordingProvider(malformedHttp,()=>"synthetic").SendAsync(r,CancellationToken.None);
        Check(invalid.Segments is null&&invalid.Usage.AudioSeconds==4,"provider malformed timestamp does not discard billable usage");
    }
    private static async Task HttpAsync(string root,RecordingAiRequest r)
    {
        string token=new('A',64);var provider=new Provider();
        await using var host=RelayHost.Build(Path.Combine(root,"host"),token,new TextProvider(),0,recordingProvider:provider);
        await host.StartAsync();
        var address=host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();var uri=new Uri(address);
        using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=uri};
        using(var denied=await http.PostAsJsonAsync("v1/recordings/requests",r))Check(denied.StatusCode==HttpStatusCode.Unauthorized&&provider.Calls==0,"loopback recording endpoint requires bearer token");
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token);
        http.DefaultRequestHeaders.Add("Origin","http://untrusted.local");
        using(var denied=await http.PostAsJsonAsync("v1/recordings/requests",r))Check(denied.StatusCode==HttpStatusCode.Forbidden,"browser-origin recording upload forbidden");
        http.DefaultRequestHeaders.Remove("Origin");
        using var client=new LocalRecordingRelayClient(new Uri("http://127.0.0.1:"+uri.Port+"/"),token);
        var result=await client.SendAsync(r,CancellationToken.None);Check(result.Status==AiStatus.Answer&&provider.Calls==1,"authenticated loopback audio larger than old text limit works");
        Check((await client.SendAsync(r,CancellationToken.None)).Status==AiStatus.ResultUnavailable&&provider.Calls==1,"HTTP duplicate cannot retransmit");
        using(var usage=await http.GetAsync("v1/recordings/usage"))Check(usage.IsSuccessStatusCode&&!(await usage.Content.ReadAsStringAsync()).Contains(Sentence),"usage endpoint exposes only grant metadata");
        using(var unknown=await http.PostAsync("v1/recordings/requests",new StringContent(JsonSerializer.Serialize(r).TrimEnd('}')+",\"unknown\":true}",Encoding.UTF8,"application/json")))Check(unknown.StatusCode==HttpStatusCode.BadRequest,"unknown recording payload fields rejected");
        using(var largeText=await http.PostAsync("v1/requests",new StringContent(new string('x',33000),Encoding.UTF8,"application/json")))Check(largeText.StatusCode==HttpStatusCode.RequestEntityTooLarge,"existing text request body limit remains 32 KiB");
        await host.StopAsync();
    }
    private static async Task StoreAsync(string root,RecordingStore store,RecordingInfo info)
    {
        var original=File.ReadAllBytes(store.AudioPath(info.Id));int calls=0;
        var ledger=new RecordingUsageLedger(Path.Combine(root,"processing.db"));var provider=new Provider();var service=new RecordingAiService(ledger,provider);
        var processor=new RecordingProcessor(store,async(r,c)=>{calls++;Check(File.ReadAllText(store.ProcessingPath(r.RecordingId)).Contains(r.RequestId),"request intent is durable before external send");return await service.SendAsync(r,c);});
        bool blocked=false;try{await processor.ProcessAsync(info.Id,true);}catch(InvalidOperationException){blocked=true;}Check(blocked&&calls==0,"summary requires persisted real transcription");
        var transcribed=await processor.ProcessAsync(info.Id,false);Check(transcribed.State=="transcribed"&&transcribed.Result!.Summary.Length==0,"transcription persisted independently of summary");
        var summarized=await processor.ProcessAsync(info.Id,true);Check(summarized.State=="summarized"&&calls==2,"summary uses saved transcript only");
        var newProcessor=new RecordingProcessor(new RecordingStore(root),(_,_)=>throw new Exception("restart must not send"));var reopened=await newProcessor.ReopenAsync(info.Id);
        Check(JsonSerializer.Serialize(reopened.Result)==JsonSerializer.Serialize(summarized.Result),"reopen preserves original hash, segments and evidence");
        await newProcessor.ProcessAsync(info.Id,false);await newProcessor.ProcessAsync(info.Id,true);Check(calls==2,"repeated operations return stored results without new IDs");
        var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--t13-results-read");start.ArgumentList.Add(root);start.ArgumentList.Add(info.Id);
        using(var child=System.Diagnostics.Process.Start(start)!){await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));Check(child.ExitCode==0,"separate process reopens persisted result without network");}
        var schedule=await RecordingScheduleAdapter.FromSummaryAsync(store,reopened.Result!,0);Check(schedule.Text==Sentence,"real result contract feeds T24 selected summary only");await schedule.RevalidateSource!();
        Check(File.ReadAllBytes(store.AudioPath(info.Id)).SequenceEqual(original),"processing and reopening preserve exact original WAV bytes");
        var expiring=new RecordingProcessor(store,(_,_)=>throw new Exception(),()=>Now.AddDays(31));var expired=await expiring.ReopenAsync(info.Id);
        Check(expired.Result is null&&expired.TranscriptionId is not null&&!File.ReadAllText(store.ProcessingPath(info.Id)).Contains(Sentence)&&File.ReadAllBytes(store.AudioPath(info.Id)).SequenceEqual(original),"30-day retention removes result body while preserving IDs and original");
        var pendingInfo=store.CreateFixture();int pendingCalls=0;var pending=new RecordingProcessor(store,(r,c)=>{pendingCalls++;return Task.FromResult(new RecordingAiResult(r.RequestId,AiStatus.PendingSettlement));});
        await pending.ProcessAsync(pendingInfo.Id,false);await new RecordingProcessor(store,(r,c)=>{pendingCalls++;throw new Exception();}).ProcessAsync(pendingInfo.Id,false);
        Check(pendingCalls==1&&(await pending.ReopenAsync(pendingInfo.Id)).State=="review_required","unknown response survives restart and cannot auto-retry");
        var failureInfo=store.CreateFixture();int retries=0;var noSend=new RecordingProcessor(store,(r,c)=>{retries++;return Task.FromResult(new RecordingAiResult(r.RequestId,AiStatus.NotSent,SettledMicroUsd:0));});
        await noSend.ProcessAsync(failureInfo.Id,false);await noSend.ProcessAsync(failureInfo.Id,false);Check(retries==2&&(await noSend.ReopenAsync(failureInfo.Id)).TranscriptionId is null,"proven unsent can be explicitly attempted again");
        var lockedInfo=store.CreateFixture();using(var hold=store.ProcessingLease(lockedInfo.Id))
        {bool rejected=false;try{await processor.ProcessAsync(lockedInfo.Id,false);}catch(IOException){rejected=true;}Check(rejected&&calls==2,"cross-process lease blocks concurrent recording requests");}
        var corruptInfo=store.CreateFixture();File.WriteAllText(store.ProcessingPath(corruptInfo.Id),"{\"Version\":99,\"SourceHash\":\""+corruptInfo.Sha256+"\"}");
        bool corrupt=false;try{await processor.ProcessAsync(corruptInfo.Id,false);}catch(InvalidDataException){corrupt=true;}Check(corrupt&&calls==2,"future result format blocks sends without overwriting");
        var changing=store.CreateFixture();var changed=new RecordingProcessor(store,(r,c)=>
        {using var file=new FileStream(store.AudioPath(changing.Id),FileMode.Open,FileAccess.Write);file.Position=60;file.WriteByte(1);return Task.FromResult(new RecordingAiResult(r.RequestId,AiStatus.Answer,new(r.RecordingId,r.SourceHash,Reply(r).Segments!,[])));});
        bool source=false;try{await changed.ProcessAsync(changing.Id,false);}catch(InvalidDataException){source=true;}Check(source&&File.ReadAllText(store.ProcessingPath(changing.Id)).Contains("pending"),"source change after transmission prevents committing a false success");
        var deleted=store.CreateFixture();store.Save(deleted with{DeletedAt=Now});bool trash=false;
        try{await processor.ProcessAsync(deleted.Id,false);}catch(InvalidOperationException){trash=true;}
        Check(trash&&calls==2,"trashed recording cannot transmit");
        var approved=store.CreateFixture();store.Save(approved with{Device="changed after confirmation"});bool consent=false;
        try{await processor.ProcessAsync(approved.Id,false,expectedSource:approved);}catch(InvalidOperationException){consent=true;}
        Check(consent&&calls==2,"source metadata changed after consent cannot substitute a new recording version");
        var unwritable=store.CreateFixture();Directory.CreateDirectory(store.ProcessingPath(unwritable.Id));bool savedBeforeSend=false;
        try{await processor.ProcessAsync(unwritable.Id,false);}catch(Exception e)when(e is IOException or UnauthorizedAccessException){savedBeforeSend=true;}
        Check(savedBeforeSend&&calls==2,"failure to persist intent prevents provider call");
        var stereo=store.Create("synthetic stereo 48k",true);using(var writer=new WaveFileWriter(store.AudioPath(stereo.Id),new WaveFormat(48000,16,2)))writer.Write(new byte[192000],0,192000);stereo=store.Finish(stereo.Id,"Saved");
        var normalized=store.ProcessingAudio(stereo);using var wave=new WaveFileReader(new MemoryStream(normalized));Check(wave.WaveFormat.Channels==1&&wave.WaveFormat.SampleRate==16000&&wave.WaveFormat.BitsPerSample==16&&new FileInfo(store.AudioPath(stereo.Id)).Length>normalized.Length,"stereo 48k normalizes in memory without replacing original");
    }
    public static async Task ReadProcessAsync(string root,string id)
    {
        var state=await new RecordingProcessor(new RecordingStore(root),(_,_)=>throw new Exception()).ReopenAsync(id);
        if(state.State!="summarized"||state.Result?.Summary.Length!=1)throw new Exception("missing persisted result");
    }
    private static async Task UiAsync(string root,RecordingStore store)
    {
        var info=store.CreateFixture();int calls=0;var service=new RecordingAiService(new RecordingUsageLedger(Path.Combine(root,"ui.db")),new Provider());
        var processor=new RecordingProcessor(store,async(r,c)=>{calls++;return await service.SendAsync(r,c);});
        var window=new RecordingWindow(store,enumerateDevices:()=>[],processor:processor);window.ScheduleRequested=_=>Task.CompletedTask;
        try
        {
            window.Show();await window.InitializeAsync();var scroller=RecordingTests.Scroller(window);var panel=(StackPanel)scroller.Content;
            var list=panel.Children.OfType<ListBox>().Single();list.SelectedIndex=0;
            Check(calls==0,"opening and selecting recordings never sends data");
            await window.PrepareAiAsync(false);Check(calls==0,"transmission preview is network-free");
            var ai=panel.Children.OfType<StackPanel>().First(p=>p.Children.OfType<Button>().Any(b=>Equals(b.Content,"내용·비용 확인 후 전송")));
            Check(ai.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("$0.10")&&x.Text.Contains("whisper-1")&&x.Text.Contains("기본 공급자 보관")),"preview shows exact data scope model cap and retention");
            await window.ConfirmAiAsync();Check(calls==1&&ai.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("전사 결과를 저장")),"explicit confirmation persists and displays successful transcript");
            await window.PrepareAiAsync(true);Check(calls==1,"summary has separate preview and confirmation");await window.ConfirmAiAsync();Check(calls==2,"summary confirmation sends once");
            await window.ReopenAiAsync();Check(calls==2,"UI reopen uses saved result without network");
            scroller.ScrollToEnd();window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);bitmap.Render(window);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(Path.Combine(AppContext.BaseDirectory,"t13-processing-preview.png")))png.Save(output);
            Check(window.IsVisible&&window.ActualWidth>=480&&scroller.ScrollableHeight>0,"actual WPF processing result renders and scrolls");
            Check(panel.Children.OfType<StackPanel>().SelectMany(x=>x.Children.OfType<Button>()).Any(x=>Equals(x.Content,"이 요약으로 일정 초안")),"prepared result exposes T24 confirmation flow");
        }
        finally{window.Shutdown();}
        var stopInfo=store.CreateFixture();var entered=new TaskCompletionSource<RecordingAiRequest>();var release=new TaskCompletionSource<RecordingAiResult>();int stoppedCalls=0;
        var stopProcessor=new RecordingProcessor(store,(r,c)=>{stoppedCalls++;entered.SetResult(r);return release.Task;});
        var stopWindow=new RecordingWindow(store,enumerateDevices:()=>[],processor:stopProcessor);
        stopWindow.Show();await stopWindow.InitializeAsync();((StackPanel)RecordingTests.Scroller(stopWindow).Content).Children.OfType<ListBox>().Single().SelectedIndex=0;
        await stopWindow.PrepareAiAsync(false);var operation=stopWindow.ConfirmAiAsync();var issued=await entered.Task;
        var watch=System.Diagnostics.Stopwatch.StartNew();stopWindow.Shutdown();watch.Stop();
        Check(watch.Elapsed<TimeSpan.FromSeconds(2),"shutdown cancels AI without blocking dispatcher on network");
        release.SetResult(new(issued.RequestId,AiStatus.Answer,new(issued.RecordingId,issued.SourceHash,Reply(issued).Segments!,[]),Usage:new(0,0,4),SettledMicroUsd:400));
        await operation;var stopped=await stopProcessor.ReopenAsync(stopInfo.Id);
        Check(stopped.State=="cancelled"&&stopped.Result is null&&stopped.TranscriptionId is not null&&stoppedCalls==1,"late result after shutdown is not displayed or marked complete");
    }
}
