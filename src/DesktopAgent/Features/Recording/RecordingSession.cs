using System;
using System.Linq;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DesktopAgent.Features.Recording;

public sealed record RecordingDevice(string Id, string Name);
public interface IRecordingInput : IDisposable
{
    WaveFormat Format { get; }
    event Action<byte[], int>? Data;
    event Action<Exception?>? Stopped;
    void Start();
    void Stop();
}
public sealed class WasapiRecordingInput : IRecordingInput
{
    private readonly MMDevice device;
    private readonly WasapiCapture capture;
    public WaveFormat Format => capture.WaveFormat;
    public event Action<byte[], int>? Data;
    public event Action<Exception?>? Stopped;
    public static RecordingDevice[] Devices()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => {
            using (d) return new RecordingDevice(d.ID, d.FriendlyName);
        }).ToArray();
    }
    // Construct on a worker: RecordingStopped must never require the exiting UI dispatcher.
    public WasapiRecordingInput(string id)
    {
        using var enumerator = new MMDeviceEnumerator();
        device = enumerator.GetDevice(id);
        try { capture = new WasapiCapture(device); }
        catch { device.Dispose(); throw; }
        capture.DataAvailable += (_, e) => Data?.Invoke(e.Buffer, e.BytesRecorded);
        capture.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }
    public void Start() => capture.StartRecording();
    public void Stop() => capture.StopRecording();
    public void Dispose() { capture.Dispose(); device.Dispose(); }
}

public sealed class RecordingSession(RecordingStore store)
{
    private readonly object gate = new();
    private IRecordingInput? input;
    private WaveFileWriter? writer;
    private TaskCompletionSource? stopped;
    private Task inputDisposal = Task.CompletedTask;
    private string? id;
    private Exception? writeError;
    private bool discardRequested;
    public bool Active { get { lock (gate) return input != null; } }
    public string Status { get; private set; } = "대기";
    public string DeviceName { get; private set; } = "";
    public string? CurrentId => id;
    public double Seconds { get; private set; }
    public void Start(IRecordingInput source, string device)
    {
        lock (gate)
        {
            if (input != null) { source.Dispose(); throw new InvalidOperationException("이미 녹음 중입니다."); }
            try
            {
                var info = store.Create(device, false); id = info.Id;
                writer = new WaveFileWriter(store.AudioPath(id), source.Format);
                source.Data += OnData; source.Stopped += OnStopped;
                stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
                input = source; DeviceName = device; writeError = null; discardRequested = false; Seconds = 0; Status = "녹음 중";
                source.Start();
            }
            catch
            {
                source.Data -= OnData; source.Stopped -= OnStopped; input = null;
                source.Dispose(); writer?.Dispose(); writer = null; Status = "시작 실패 · 저장된 원본 확인 필요";
                if (id != null) { try { store.Finish(id, "Interrupted"); } catch { } }
                throw;
            }
        }
    }
    private void OnData(byte[] buffer, int count)
    {
        IRecordingInput? stop = null;
        lock (gate)
        {
            if (writer == null || writeError != null) return;
            try
            {
                writer.Write(buffer, 0, count); writer.Flush();
                Seconds = (double)writer.Length / writer.WaveFormat.AverageBytesPerSecond;
                if (Seconds >= 3600) stop = input;
            }
            catch (Exception e) { writeError = e; stop = input; }
        }
        // Never join the capture thread from its own data callback.
        if (stop != null) _ = Task.Run(stop.Stop);
    }
    private void OnStopped(Exception? error)
    {
        WaveFileWriter? completedWriter;
        string completedId;
        bool interrupted, discard;
        lock (gate)
        {
            if (input == null || writer == null) return;
            completedWriter = writer; writer = null; completedId = id!;
            interrupted = error != null || writeError != null;
            discard = discardRequested;
            Status = discard ? "녹음 중단 · 임시 파일 정리 중" : "녹음 종료 · 원본 저장 중";
        }
        // Hashing a long WAV must not hold the lock read by the UI status timer.
        try
        {
            completedWriter.Dispose();
            if (discard)
            {
                store.DiscardCapture(completedId);
                lock (gate) { id = null; Seconds = 0; }
                Status = "녹음을 저장하지 않고 중단했습니다.";
            }
            else
            {
                var info = store.Finish(completedId, interrupted ? "Interrupted" : "Saved");
                Status = info.State == "Saved" ? "로컬 저장 완료" : "녹음 중단 · 저장 구간 보존";
            }
        }
        catch { Status = discard ? "녹음은 중단됐지만 임시 파일 정리가 끝나지 않았습니다. 다음 실행에서 다시 정리합니다." : "저장 오류 · 원본 복구 확인 필요"; }
        finally
        {
            lock (gate)
            {
                var ended = input; input = null;
                if (ended != null) { ended.Data -= OnData; ended.Stopped -= OnStopped; inputDisposal = Task.Run(ended.Dispose); }
                stopped?.TrySetResult();
            }
        }
    }
    public async Task StopAsync()
    {
        IRecordingInput? current; Task? completion;
        lock (gate) { current = input; completion = stopped?.Task; }
        if (current != null) await Task.Run(current.Stop).ConfigureAwait(false);
        if (completion != null) await completion.ConfigureAwait(false);
        Task disposal;
        lock (gate) disposal = inputDisposal;
        await disposal.ConfigureAwait(false);
    }

    public async Task DiscardAsync()
    {
        await Task.Run(() => {
            lock (gate)
            {
                if (input is null || writer is null || id is null)
                    throw new InvalidOperationException("현재 녹음이 이미 종료되었거나 저장 중입니다.");
                store.MarkCaptureForDiscard(id);
                discardRequested = true;
            }
        }).ConfigureAwait(false);
        await StopAsync().ConfigureAwait(false);
    }
}
