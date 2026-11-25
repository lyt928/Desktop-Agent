using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using Whisper.net;

namespace DesktopAgent.Services;

public enum SpeechState { Idle, ModelMissing, Starting, Listening, Stopping, Failed }
public sealed record SpeechStatus(long RunId, SpeechState State, string Message);
public sealed record SpeechText(long RunId, string OriginalText, string TranslatedText);
internal interface ISpeechSession : IDisposable
{
    Task RunAsync(string path, string targetLanguage, Action listening, Action<string, string> text, CancellationToken stop);
}

// One worker owns the capture and engine. Cancellation never disposes a running engine.
public sealed class SpeechService : IAsyncDisposable
{
    public static string DefaultModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "Models", "ggml-base.bin");
    private readonly object gate = new();
    private readonly Func<string, bool> ready;
    private readonly Func<ISpeechSession> create;
    private CancellationTokenSource? cancellation;
    private Task worker = Task.CompletedTask;
    private string modelPath;
    private bool running, disposed;
    private long runId;
    private string targetLanguage = "None";

    public event EventHandler<SpeechStatus>? StatusChanged;
    public event EventHandler<SpeechText>? TextRecognized;
    public event EventHandler<string>? OnSpeechRecognized;
    public SpeechStatus Status { get; private set; } = new(0, SpeechState.Idle, "시작 전입니다. 아직 마이크를 사용하지 않습니다.");
    public bool IsBusy { get { lock (gate) return running; } }
    public long RunId { get { lock (gate) return runId; } }
    public Task Completion { get { lock (gate) return worker; } }
    public string ModelPath
    {
        get { lock (gate) return modelPath; }
        set { lock (gate) { if (running || disposed) throw new InvalidOperationException("중지한 뒤 모델 파일을 선택해 주세요."); modelPath = Path.GetFullPath(value); } }
    }
    /// <summary>The model file chosen in this run (설정 › 음성 자막 or the subtitle window); not saved, as before.</summary>
    internal static string? PreferredModelPath { get; set; }
    public SpeechService() : this(ModelReady, () => new WhisperSpeechSession(), PreferredModelPath ?? DefaultModelPath) { }
    internal SpeechService(Func<string, bool> ready, Func<ISpeechSession> create, string? path = null)
    { this.ready = ready; this.create = create; modelPath = path ?? DefaultModelPath; }
    private static bool ModelReady(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: > 0 }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    public async Task<bool> CheckReadyAsync()
    {
        string path; long version;
        lock (gate) { path = modelPath; version = runId; }
        bool found;
        try { found = await Task.Run(() => ready(path)); }
        catch (Exception) { found = false; }
        lock (gate)
        {
            if (!disposed && !running && version == runId && path == modelPath)
                SetStatus(found ? SpeechState.Idle : SpeechState.ModelMissing, found
                    ? "모델 파일을 찾았습니다. 시작을 눌러야 마이크를 사용합니다. 호환성은 시작할 때 확인합니다."
                    : "음성 인식 모델이 아직 없습니다. 파일을 받은 뒤 선택해 주세요. 마이크는 사용하지 않습니다.");
        }
        return found;
    }

    public void StartListening(string lang = "None")
    {
        lock (gate) { targetLanguage = lang; }
        _ = StartAsync();
    }

    public Task StartAsync()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running || !worker.IsCompleted) return worker;
            running = true; runId++;
            var source = cancellation = new CancellationTokenSource();
            string path = modelPath; long version = runId;
            string lang = targetLanguage;
            SetStatus(SpeechState.Starting, "모델을 확인하고 음성 인식을 준비하고 있습니다.");
            return worker = Task.Run(() => RunAsync(path, lang, version, source));
        }
    }
    private async Task RunAsync(string path, string lang, long version, CancellationTokenSource source)
    {
        ISpeechSession? session = null;
        try
        {
            source.Token.ThrowIfCancellationRequested();
            if (!ready(path))
            { lock (gate) SetStatus(SpeechState.ModelMissing, "음성 인식 모델이 아직 없습니다. 파일을 받은 뒤 선택해 주세요. 마이크는 사용하지 않습니다."); return; }
            source.Token.ThrowIfCancellationRequested();
            session = create();

            await session.RunAsync(path, lang, () =>
            {
                lock (gate) if (!source.IsCancellationRequested && version == runId)
                    SetStatus(SpeechState.Listening, "듣는 중 · 이중 자막을 표시합니다.");
            }, (original, translated) =>
            {
                lock (gate)
                {
                    if (!running || source.IsCancellationRequested || version != runId || Status.State != SpeechState.Listening) return;
                    if (string.IsNullOrWhiteSpace(original) && string.IsNullOrWhiteSpace(translated)) return;

                    Raise(TextRecognized, new SpeechText(version, original, translated));
                    Raise(OnSpeechRecognized, original);
                }
            }, source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception)
        { lock (gate) if (!source.IsCancellationRequested) SetStatus(SpeechState.Failed, "음성 인식을 시작하거나 계속하지 못했습니다. 모델 호환성·마이크 연결을 확인한 뒤 다시 시도하세요."); }
        finally
        {
            bool cleanupFailed = false;
            try { session?.Dispose(); }
            catch (Exception) { cleanupFailed = true; lock (gate) SetStatus(SpeechState.Failed, "음성 장치 정리 상태를 확인하지 못했습니다. 앱을 종료한 뒤 다시 시도하세요."); }
            lock (gate)
            {
                running = false;
                if (!cleanupFailed && (source.IsCancellationRequested || Status.State is SpeechState.Starting or SpeechState.Listening))
                    SetStatus(SpeechState.Idle, "중지했습니다. 마이크를 사용하지 않습니다.");
                else Raise(StatusChanged, Status);
                cancellation = null; source.Dispose();
            }
        }
    }
    public void StopListening()
    {
        lock (gate)
        {
            if (!running || cancellation is null) return;
            SetStatus(SpeechState.Stopping, "중지하고 장치를 정리하고 있습니다.");
            cancellation.Cancel();
        }
    }
    public async Task StopAsync() { StopListening(); Task pending; lock (gate) pending = worker; await pending.ConfigureAwait(false); }
    public async ValueTask DisposeAsync()
    { lock (gate) disposed = true; await StopAsync().ConfigureAwait(false); }
    private void SetStatus(SpeechState state, string message)
    { Status = new(runId, state, message); Raise(StatusChanged, Status); }
    private void Raise<T>(EventHandler<T>? handlers, T value)
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
            try { handler(this, value); } catch (Exception) { /* Observers cannot strand the capture lifetime. */ }
    }
}

internal sealed class WhisperSpeechSession : ISpeechSession
{
    public async Task RunAsync(string path, string targetLanguage, Action listening, Action<string, string> text, CancellationToken stop)
    {
        using var factory = WhisperFactory.FromPath(path);

        var builder = factory.CreateBuilder().WithLanguage("ko");

        if (targetLanguage == "EN")
        {
            builder.WithTranslate();
        }
        else if (targetLanguage == "JA")
        {
            builder.WithTranslate();
        }

        using var processor = builder.Build();
        stop.ThrowIfCancellationRequested();

        using var capture = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 500 };
        using var buffer = new MemoryStream();
        object audioGate = new(), captureGate = new();
        Exception? captureError = null;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool accepting = true, overflow = false, started = false;

        EventHandler<WaveInEventArgs> data = (_, e) =>
        {
            lock (audioGate)
            {
                if (!accepting || stop.IsCancellationRequested) return;
                if (buffer.Length + e.BytesRecorded > 960000) { overflow = true; return; }
                buffer.Write(e.Buffer, 0, e.BytesRecorded);
            }
        };
        EventHandler<StoppedEventArgs> ended = (_, e) => { captureError = e.Exception; stopped.TrySetResult(); };
        capture.DataAvailable += data; capture.RecordingStopped += ended;
        void StopCapture()
        {
            lock (captureGate)
            {
                try { if (started) capture.StopRecording(); }
                catch (Exception e) { captureError = e; stopped.TrySetResult(); }
            }
        }
        using var registration = stop.Register(StopCapture);
        try
        {
            lock (captureGate) { stop.ThrowIfCancellationRequested(); capture.StartRecording(); started = true; }
            listening();
            while (!stop.IsCancellationRequested)
            {
                await Task.WhenAny(Task.Delay(3000, stop), stopped.Task).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                if (stopped.Task.IsCompleted) throw captureError ?? new IOException("Capture stopped.");
                byte[] pcm;
                lock (audioGate)
                {
                    if (overflow) throw new IOException("Capture buffer exceeded.");
                    pcm = buffer.ToArray(); buffer.SetLength(0);
                }
                if (pcm.Length <= 8192 || IsTooQuiet(pcm)) continue;
                using var wave = new MemoryStream();
                using (var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(wave), new WaveFormat(16000, 16, 1))) writer.Write(pcm, 0, pcm.Length);
                wave.Position = 0;

                await foreach (var part in processor.ProcessAsync(wave).WithCancellation(stop))
                {
                    stop.ThrowIfCancellationRequested(); string recognized = part.Text.Trim();
                    if (string.IsNullOrWhiteSpace(recognized) || IsHallucination(recognized)) continue;

                    string originalText = recognized;
                    string translatedText = string.Empty;

                    if (targetLanguage == "EN")
                    {
                        originalText = "[음성 원문/번역]";
                        translatedText = recognized;
                    }
                    else if (targetLanguage == "JA")
                    {
                        originalText = "[음성 원문/번역]";
                        translatedText = recognized;
                    }

                    text(originalText, translatedText);
                }
            }
        }
        finally
        {
            lock (audioGate) accepting = false;
            StopCapture();
            if (started) { try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch (TimeoutException) { } }
            capture.DataAvailable -= data; capture.RecordingStopped -= ended;
        }
    }
    public void Dispose() { }
    private static bool IsTooQuiet(byte[] pcm)
    {
        if (pcm.Length < 2) return true;
        long sum = 0; int count = pcm.Length / 2;
        for (int i = 0; i + 1 < pcm.Length; i += 2) { short sample = BitConverter.ToInt16(pcm, i); sum += (long)sample * sample; }
        return Math.Sqrt((double)sum / count) < 400;
    }
    private static bool IsHallucination(string text)
    {
        if (text.Contains('\ufffd') || Regex.IsMatch(text, @"[\p{IsCyrillic}\p{IsGreek}\p{IsHebrew}\p{IsCJKUnifiedIdeographs}]")) return true;
        if (Regex.IsMatch(text, "[가-힣]") && Regex.IsMatch(text, "[a-zA-Z]")) return true;
        if (Regex.IsMatch(text, @"^[\(\[\{].*[\)\]\}]$")) return true;
        if (!Regex.IsMatch(text, "[가-힣]") && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2 && !text.Contains('?')) return true;
        string lower = text.ToLowerInvariant();
        if (lower.Contains("hinter") || lower.Contains("started") || lower.Contains("matterife") || lower.Contains("bort") || lower.Contains("piranha") || lower.Contains("istiyorum")) return true;
        return text is "." or "..." or "-" or "♪" or "---" or "(" or ")";
    }
}
