using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using DesktopAgent.Features.Recording;
using NAudio.Wave;

internal static class RecordingDiscardTests
{
    private sealed class Input : IRecordingInput
    {
        public WaveFormat Format => new(16000,16,1);
        public event Action<byte[],int>? Data;
        public event Action<Exception?>? Stopped;
        public bool Disposed;
        public void Start() { }
        public void Feed()=>Data?.Invoke(new byte[32000],32000);
        public void Stop()=>Stopped?.Invoke(null);
        public void Dispose()=>Disposed=true;
    }
    private static void Check(bool pass,string message)
    {if(!pass)throw new InvalidOperationException("Recording discard: "+message);Console.WriteLine("PASS recording discard: "+message);}
    private static void PendingAudio(RecordingStore store,string id)
    {using var writer=new WaveFileWriter(store.AudioPath(id),new WaveFormat(16000,16,1));writer.Write(new byte[32000],0,32000);}
    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-RecordingDiscard-"+Guid.NewGuid().ToString("N"));
        var store=new RecordingStore(root);var saved=store.CreateFixture();
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.AudioPath(saved.Id))));
        var session=new RecordingSession(store);var input=new Input();session.Start(input,"synthetic capture");input.Feed();string id=session.CurrentId!;
        await session.DiscardAsync();
        Check(!session.Active&&session.CurrentId is null&&input.Disposed,"discard waits for capture shutdown and device disposal");
        Check(!Directory.Exists(Path.Combine(root,id))&&!Directory.Exists(Path.Combine(root,".discarded-captures",id))&&!store.List().Any(r=>r.Id==id),"discard removes its WAV metadata and normal-library record");
        input.Feed();Check(!File.Exists(store.AudioPath(id)),"late input cannot recreate a discarded recording");
        bool rejected=false;try{await session.DiscardAsync();}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"an inactive session cannot discard a previously saved recording");
        var next=new Input();session.Start(next,"next capture");next.Feed();await session.StopAsync();
        Check(store.Read(session.CurrentId!).State=="Saved","a later normal stop saves instead of inheriting the discard flag");
        rejected=false;try{store.MarkCaptureForDiscard(saved.Id);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"durable discard intent refuses an already saved recording");
        rejected=false;try{store.DiscardCapture(saved.Id);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"cleanup independently refuses an already saved recording");

        var failed=new Input();session.Start(failed,"failed discard preparation");failed.Feed();string failedId=session.CurrentId!;
        string blocked=Path.Combine(root,failedId,"recording.json.tmp");Directory.CreateDirectory(blocked);
        rejected=false;try{await session.DiscardAsync();}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){rejected=true;}
        Check(rejected&&session.Active&&store.Read(failedId).State=="Recording","failed intent write leaves capture running instead of reporting discard");
        Directory.Delete(blocked);await session.StopAsync();

        var pending=store.Create("crashed cancellation",false);PendingAudio(store,pending.Id);store.MarkCaptureForDiscard(pending.Id);
        var restarted=new RecordingStore(root);restarted.Recover();
        Check(!Directory.Exists(Path.Combine(root,pending.Id))&&!restarted.List().Any(r=>r.Id==pending.Id),"restart completes a marked cancellation without saving it as interrupted audio");
        var locked=store.Create("locked cancellation",false);PendingAudio(store,locked.Id);store.MarkCaptureForDiscard(locked.Id);
        using(var hold=new FileStream(store.AudioPath(locked.Id),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            rejected=false;try{store.DiscardCapture(locked.Id);}catch(IOException){rejected=true;}
            Check(rejected,"locked temporary audio reports cleanup failure and keeps recoverable discard state");
        }
        restarted.Recover();
        Check(!Directory.Exists(Path.Combine(root,locked.Id))&&!Directory.Exists(Path.Combine(root,".discarded-captures",locked.Id)),"restart retries a cleanup failure after the file lock is released");
        var unknown=store.Create("extra fixture file",false);PendingAudio(store,unknown.Id);store.MarkCaptureForDiscard(unknown.Id);
        File.WriteAllText(Path.Combine(root,unknown.Id,"unexpected.txt"),"must remain");
        rejected=false;try{store.DiscardCapture(unknown.Id);}catch(IOException){rejected=true;}
        string extra=Path.Combine(root,".discarded-captures",unknown.Id,"unexpected.txt");
        Check(rejected&&File.ReadAllText(extra)=="must remain","unexpected files stop cleanup instead of being recursively deleted");
        File.Delete(extra);restarted.Recover();
        Check(hash==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.AudioPath(saved.Id))))&&store.Read(saved.Id).DeletedAt is null,"discard and recovery preserve every previously saved original");
        string full=Path.GetFullPath(root);
        if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("DesktopAgent-RecordingDiscard-"))throw new IOException("Unsafe fixture cleanup");
        Directory.Delete(full,true);
    }
}
