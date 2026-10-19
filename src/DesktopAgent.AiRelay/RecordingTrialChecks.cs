using System.Runtime.InteropServices;
using System.Text.Json;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.AiRelay;

// Opt-in, fixed synthetic speech only. A durable marker prevents a second development run.
public static class RecordingTrialChecks
{
    public static async Task<int> RunAsync(string directory,string token)
    {
        var ledger=new RecordingUsageLedger(Path.Combine(directory,"live-usage.db"));
        if(ledger.Read().Length!=0)throw new InvalidOperationException();
        string root=Path.Combine(directory,"T13SyntheticDev");Directory.CreateDirectory(root);
        using(var marker=new FileStream(Path.Combine(root,"development-trial.once"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {marker.Write("T13 synthetic speech only; maximum two calls / USD .01"u8);marker.Flush(true);}
        var store=new RecordingStore(root);var info=store.Create("T13 offline synthetic speech",true);
        // Windows installed voice -> owned WAV, with no microphone or speaker acquisition.
        object voice=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")!)!;
        object output=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream")!)!;
        try
        {
            dynamic v=voice,s=output;s.Format.Type=22;s.Open(store.AudioPath(info.Id),3,false);v.AudioOutputStream=s;
            v.Speak("This is a synthetic test. Review the sample report on October twenty second at three P M. The owner has not been decided.",0);s.Close();
        }
        finally{Marshal.FinalReleaseComObject(output);Marshal.FinalReleaseComObject(voice);}
        info=store.Finish(info.Id,"Saved");if(info.DurationSeconds>30)throw new InvalidOperationException();
        using var client=new LocalRecordingRelayClient(new Uri("http://127.0.0.1:47831/"),token);
        int calls=0;
        var processor=new RecordingProcessor(store,async(request,stop)=>
        {
            var before=ledger.Read();
            if(calls>=2||before.Length!=calls||before.Sum(x=>x.CommittedMicroUsd)+RecordingAiPolicy.Reserve(request)>10_000)throw new InvalidOperationException();
            calls++;
            var reply=await client.SendAsync(request,stop);
            Console.WriteLine(JsonSerializer.Serialize(new{request.Operation,reply.Status,reply.ErrorCode,reply.Usage,reply.SettledMicroUsd,reply.ProviderRequestId}));
            return reply;
        });
        var transcript=await processor.ProcessAsync(info.Id,false);
        bool words=transcript.State=="transcribed"&&transcript.Result is not null&&string.Join(" ",transcript.Result.Segments.Select(x=>x.Text)).Contains("report",StringComparison.OrdinalIgnoreCase);
        if(!words){Console.WriteLine("FAIL synthetic transcription quality; stopped without retry.");return 1;}
        var summary=await processor.ProcessAsync(info.Id,true);
        var reopened=await new RecordingProcessor(new RecordingStore(root),(_,_)=>throw new InvalidOperationException()).ReopenAsync(info.Id);
        var rows=ledger.Read();bool pass=summary.State=="summarized"&&reopened.Result?.Summary.Length>0&&rows.Length==2&&rows.All(x=>x.State=="settled")&&rows.Sum(x=>x.CommittedMicroUsd)<=10_000;
        Console.WriteLine(JsonSerializer.Serialize(new{syntheticSeconds=info.DurationSeconds,calls,committedMicroUsd=rows.Sum(x=>x.CommittedMicroUsd),qualityPass=pass}));
        return pass?0:1;
    }
}
