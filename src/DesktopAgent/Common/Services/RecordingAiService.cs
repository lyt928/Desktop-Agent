using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.Common.Services;

public sealed class RecordingAiService(RecordingUsageLedger ledger,IRecordingAiProvider provider,Func<DateTimeOffset>? clock=null)
{
    private readonly ConcurrentDictionary<string,Task<RecordingAiResult>> running=new();
    public async Task<RecordingAiResult> SendAsync(RecordingAiRequest request,CancellationToken cancellationToken=default)
    {
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        string? error;
        try{error=await Task.Run(()=>RecordingAiPolicy.Validate(request,now));}catch{error="invalid_input";}
        if(error is not null)return new(request.RequestId,AiStatus.Rejected,ErrorCode:error);
        if(cancellationToken.IsCancellationRequested)return new(request.RequestId,AiStatus.NotSent,ErrorCode:"cancelled_before_send",SettledMicroUsd:0);
        long reserve=RecordingAiPolicy.Reserve(request);
        try{var duplicate=await Task.Run(()=>ledger.Reserve(request,reserve));if(duplicate is not null)return duplicate;}
        catch{return new(request.RequestId,AiStatus.Rejected,ErrorCode:"ledger_unavailable");}
        var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var remaining=request.Deadline-(clock?.Invoke()??DateTimeOffset.UtcNow);
        if(remaining<=TimeSpan.Zero)stop.Cancel();else stop.CancelAfter(remaining);
        var active=Task.Run(()=>ObserveAsync(request,reserve,stop));running[request.RequestId]=active;
        _=ForgetAsync(request.RequestId,active);
        try{return await active.WaitAsync(remaining>TimeSpan.Zero?remaining:TimeSpan.FromMilliseconds(1),cancellationToken);}
        catch(OperationCanceledException){return new(request.RequestId,AiStatus.Cancelled,ErrorCode:"settlement_pending",ReservedMicroUsd:reserve);}
        catch(TimeoutException){return new(request.RequestId,AiStatus.PendingSettlement,ErrorCode:"deadline_exceeded",ReservedMicroUsd:reserve);}
    }
    public Task WaitForObservedRequestsAsync()=>Task.WhenAll(running.Values);
    private async Task ForgetAsync(string id,Task<RecordingAiResult> task){await task;running.TryRemove(id,out _);}
    private async Task<RecordingAiResult> ObserveAsync(RecordingAiRequest request,long reserve,CancellationTokenSource stop)
    {
        try
        {
            RecordingProviderReply reply;
            try
            {
                if(stop.IsCancellationRequested)throw new AiNotSentException();
                reply=await provider.SendAsync(request,stop.Token);
            }
            catch(AiNotSentException)
            {
                try{await Task.Run(()=>ledger.Settle(request.RequestId,0,null,null,true));return new(request.RequestId,AiStatus.NotSent,ErrorCode:"provider_not_sent",SettledMicroUsd:0);}
                catch{return new(request.RequestId,AiStatus.PendingSettlement,ErrorCode:"ledger_unavailable",ReservedMicroUsd:reserve);}
            }
            catch{return new(request.RequestId,AiStatus.PendingSettlement,ErrorCode:"provider_outcome_unknown",ReservedMicroUsd:reserve);}
            var u=reply.Usage;
            bool audio=request.Operation=="recording.transcribe";
            if(u is null||u.SearchCalls!=0||u.InputTokens<0||u.OutputTokens<0||
                (audio?(u.InputTokens!=0||u.OutputTokens!=0||u.AudioSeconds<0||u.AudioSeconds>(decimal)Math.Ceiling(request.SourceSeconds)+1):
                    (u.AudioSeconds!=0||u.InputTokens>RecordingAiPolicy.SummaryInputUpperBound(request)||u.OutputTokens>1000)))
                return new(request.RequestId,AiStatus.PendingSettlement,ErrorCode:"invalid_usage",ReservedMicroUsd:reserve);
            long cost=audio?checked((long)Math.Ceiling(u.AudioSeconds*100)):checked((long)Math.Ceiling(u.InputTokens*.4m+u.OutputTokens*1.6m));
            try{if(!await Task.Run(()=>ledger.Settle(request.RequestId,cost,u,reply.ProviderRequestId)))throw new InvalidOperationException();}
            catch{return new(request.RequestId,AiStatus.PendingSettlement,ErrorCode:"settlement_write_failed",ReservedMicroUsd:reserve);}
            if(stop.IsCancellationRequested)return new(request.RequestId,AiStatus.Cancelled,Usage:u,ReservedMicroUsd:reserve,SettledMicroUsd:cost,ProviderRequestId:reply.ProviderRequestId);
            bool valid=audio?reply.Summary is null&&RecordingAiPolicy.ValidSegments(reply.Segments,request.RecordingId,request.SourceSeconds):
                reply.Segments is null&&RecordingAiPolicy.ValidSummary(reply.Summary,request.Segments!);
            var result=valid?new RecordingResult(request.RecordingId,request.SourceHash,audio?reply.Segments!:request.Segments!,audio?Array.Empty<SummaryItem>():reply.Summary!):null;
            return new(request.RequestId,valid?AiStatus.Answer:AiStatus.Rejected,result,valid?null:"invalid_output",u,reserve,cost,reply.ProviderRequestId);
        }
        finally{stop.Dispose();}
    }
}
