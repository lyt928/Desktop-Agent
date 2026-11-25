using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Services;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DesktopAgent.Features.Recording;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecordingProcessingState(int Version,string SourceHash,string? TranscriptionId=null,string? SummaryId=null,
    string State="ready",DateTimeOffset? ResultExpiresAt=null,RecordingResult? Result=null,RecordingAiResult? LastOutcome=null);

public sealed partial class RecordingStore
{
    internal string ProcessingPath(string id)=>Path.Combine(Folder(id),"processing.json");
    /// <summary>How long transcript/summary text is kept after the first result (originals stay local).</summary>
    internal const int ResultRetentionDays=30;
    /// <summary>
    /// List mark only (7-3b): '전사·요약', '전사' or "". Reads processing.json without validating it; the full
    /// checks still run when the recording is opened, so a wrong mark never authorizes anything.
    /// </summary>
    internal string ResultLabel(string id)
    {
        try
        {
            var path=ProcessingPath(id);
            if(!File.Exists(path)||new FileInfo(path).Length>2_000_000)return "";
            var state=JsonSerializer.Deserialize<RecordingProcessingState>(File.ReadAllBytes(path));
            if(state?.Result is null||state.ResultExpiresAt is not DateTimeOffset until||until<=DateTimeOffset.UtcNow)return "";
            return state.Result.Summary.Length>0?"전사·요약":"전사";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return "";}
    }
    internal FileStream ProcessingLease(string id)=>new(Path.Combine(Folder(id),".processing.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    internal void CheckProcessingSource(RecordingInfo expected)
    {
        var actual=Read(expected.Id);
        if(actual!=expected||actual.State is not ("Saved" or "Interrupted")||actual.DurationSeconds<=0||actual.DurationSeconds>RecordingAiPolicy.MaximumSeconds)
            throw new InvalidOperationException("저장된 5분 이내 녹음만 처리 · 원본 상태 확인");
        VerifySource(actual);
    }
    internal byte[] ProcessingAudio(RecordingInfo info)
    {
        CheckProcessingSource(info);
        using var wav=new WaveFileReader(AudioPath(info.Id));
        if(wav.TotalTime.TotalSeconds>300||Math.Abs(wav.TotalTime.TotalSeconds-info.DurationSeconds)>.05||wav.WaveFormat.Channels is <1 or >2)
            throw new InvalidOperationException("5분 이내 모노·스테레오 WAV만 처리");
        ISampleProvider samples=wav.ToSampleProvider();
        if(samples.WaveFormat.Channels==2)samples=new StereoToMonoSampleProvider(samples){LeftVolume=.5f,RightVolume=.5f};
        if(samples.WaveFormat.SampleRate!=16000)samples=new WdlResamplingSampleProvider(samples,16000);
        var pcm=samples.ToWaveProvider16();using var memory=new MemoryStream();
        using(var writer=new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(memory),new WaveFormat(16000,16,1)))
        {
            byte[] bytes=new byte[16384];long remaining=(long)Math.Floor(info.DurationSeconds*16000)*2;
            while(remaining>0)
            {int n=pcm.Read(bytes,0,(int)Math.Min(bytes.Length,remaining));if(n==0)break;writer.Write(bytes,0,n);remaining-=n;}
        }
        CheckProcessingSource(info);return memory.ToArray();
    }
    internal RecordingProcessingState LoadProcessing(RecordingInfo info,DateTimeOffset now)
    {
        CheckProcessingSource(info);var path=ProcessingPath(info.Id);
        if(!File.Exists(path))return new(1,info.Sha256!);
        if(new FileInfo(path).Length>2_000_000)throw new InvalidDataException("처리 기록 크기 오류");
        var state=JsonSerializer.Deserialize<RecordingProcessingState>(File.ReadAllBytes(path))??throw new InvalidDataException();
        if(state.Version!=1||state.SourceHash!=info.Sha256)throw new InvalidDataException("처리 기록 버전/원본 불일치");
        if(state.Result is not null)
        {
            if(state.ResultExpiresAt is null)throw new InvalidDataException();
            if(state.ResultExpiresAt<=now)
            {state=state with{Result=null,State="expired",LastOutcome=state.LastOutcome is null?null:state.LastOutcome with{Result=null}};SaveProcessing(info.Id,state);}
            else
            {
                Validate(state.Result);
                if(state.Result.RecordingId!=info.Id||!RecordingAiPolicy.ValidSegments(state.Result.Segments,info.Id,info.DurationSeconds)||
                    (state.Result.Summary.Length>0&&!RecordingAiPolicy.ValidSummary(state.Result.Summary,state.Result.Segments)))throw new InvalidDataException();
            }
        }
        return state;
    }
    internal void SaveProcessing(string id,RecordingProcessingState state)
    {
        var path=ProcessingPath(id);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(file,state);file.Flush(flushToDisk:true);}
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    // Result text expires independently of originals; cleanup never opens a microphone or network.
    public void PruneProcessing(DateTimeOffset now)
    {
        foreach(var info in List())
        {
            try
            {
                using var lease=ProcessingLease(info.Id);var path=ProcessingPath(info.Id);
                if(!File.Exists(path)||new FileInfo(path).Length>2_000_000)continue;
                var state=JsonSerializer.Deserialize<RecordingProcessingState>(File.ReadAllBytes(path));
                if(state?.Version==1&&state.Result is not null&&state.ResultExpiresAt<=now)
                    SaveProcessing(info.Id,state with{Result=null,State="expired",LastOutcome=state.LastOutcome is null?null:state.LastOutcome with{Result=null}});
            }
            catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){/* Fail closed on open; preserve originals. */}
        }
    }
}

// One durable request ID per source/operation. Unknown outcomes are never automatically retried.
public sealed class RecordingProcessor(RecordingStore store,Func<RecordingAiRequest,CancellationToken,Task<RecordingAiResult>> send,
    Func<DateTimeOffset>? clock=null)
{
    private DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    public Task<RecordingProcessingState> ReopenAsync(string id)=>Task.Run(()=>
    {using var lease=store.ProcessingLease(id);return store.LoadProcessing(store.Read(id),Now);});
    public async Task<RecordingProcessingState> ProcessAsync(string id,bool summary,CancellationToken stop=default,RecordingInfo? expectedSource=null)
    {
        using var lease=await Task.Run(()=>store.ProcessingLease(id),stop);
        var info=await Task.Run(()=>store.Read(id),stop);
        if(expectedSource is not null&&info!=expectedSource)throw new InvalidOperationException("전송 확인 뒤 녹음이 바뀜 · 다시 선택");
        var state=await Task.Run(()=>store.LoadProcessing(info,Now),stop);
        string? prior=summary?state.SummaryId:state.TranscriptionId;
        if(prior is not null)return state;
        if(summary&&(state.Result is null||state.State!="transcribed"))throw new InvalidOperationException("전사 먼저 만들기");
        if(Now>=RecordingAiPolicy.ExpiresAt)throw new InvalidOperationException("사용 기간 끝남");
        byte[]? audio=summary?null:await Task.Run(()=>store.ProcessingAudio(info),stop);
        var now=Now;string requestId=AiRequestIds.Create(now);
        var request=new RecordingAiRequest(requestId,summary?"recording.summary":"recording.transcribe",id,info.Sha256!,info.DurationSeconds,
            now.AddSeconds(110),audio,summary?state.Result!.Segments:null);
        if(RecordingAiPolicy.Validate(request,now) is not null)throw new InvalidOperationException("보낼 수 없는 길이·형식·분량");
        var previous=state;
        state=state with{TranscriptionId=summary?state.TranscriptionId:requestId,SummaryId=summary?requestId:state.SummaryId,State="pending",LastOutcome=null};
        // Persist intent before send; a crash after this point cannot mint a replacement request.
        await Task.Run(()=>{store.CheckProcessingSource(info);store.SaveProcessing(id,state);},stop);
        RecordingAiResult outcome;
        try{outcome=await send(request,stop);}
        catch{outcome=new(requestId,stop.IsCancellationRequested?AiStatus.Cancelled:AiStatus.PendingSettlement,ErrorCode:"outcome_unknown");}
        if(outcome.RequestId!=requestId)outcome=new(requestId,AiStatus.PendingSettlement,ErrorCode:"response_mismatch");
        if(outcome.Status==AiStatus.NotSent&&outcome.SettledMicroUsd==0)
            state=previous with{LastOutcome=outcome with{Result=null}}; // Only positive proof permits another explicit click.
        else if(outcome.Status==AiStatus.Answer&&outcome.Result is not null&&!stop.IsCancellationRequested)
        {
            var result=outcome.Result;
            await Task.Run(()=>
            {
                store.CheckProcessingSource(info);store.Validate(result);
                if(result.RecordingId!=id||result.SourceHash!=info.Sha256||!RecordingAiPolicy.ValidSegments(result.Segments,id,info.DurationSeconds)||
                    (summary?JsonSerializer.Serialize(result.Segments)!=JsonSerializer.Serialize(previous.Result!.Segments)||!RecordingAiPolicy.ValidSummary(result.Summary,result.Segments):result.Summary.Length!=0))
                    throw new InvalidDataException("결과와 원본 불일치");
            });
            state=state with{State=summary?"summarized":"transcribed",Result=result,ResultExpiresAt=previous.ResultExpiresAt??now.AddDays(RecordingStore.ResultRetentionDays),LastOutcome=outcome with{Result=null}};
        }
        else state=state with{State=stop.IsCancellationRequested?"cancelled":"review_required",LastOutcome=outcome with{Result=null}};
        await Task.Run(()=>{store.CheckProcessingSource(info);store.SaveProcessing(id,state);});
        return state;
    }
}
