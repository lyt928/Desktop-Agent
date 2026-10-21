using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Features.Recording;
using NAudio.Wave;

internal static class RecordingTests
{
    internal static T Field<T>(RecordingWindow window, string name) => (T)typeof(RecordingWindow).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
    internal static ScrollViewer Scroller(Window window) => Field<ScrollViewer>((RecordingWindow)window, "resultScroll");
    internal static System.Collections.Generic.IEnumerable<T> Nodes<T>(DependencyObject node) where T : DependencyObject
    {
        if(node is T match) yield return match;
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var nested in Nodes<T>(child)) yield return nested;
    }
    internal static void ResultAction(RecordingWindow window, string label, int index)
    {
        string tab = label.Contains("전사") ? "transcriptTab" : "summaryTab";
        Field<Button>(window,tab).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var body = Nodes<TextBox>(Field<StackPanel>(window,"results")).ElementAt(index);
        body.ContextMenu.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
    private sealed class Input : IRecordingInput
    {
        public WaveFormat Format => new(16000, 16, 1);
        public event Action<byte[], int>? Data;
        public event Action<Exception?>? Stopped;
        public bool Disposed;
        public bool FailStart;
        public Action? BeforeDispose;
        public void Start() { if (FailStart) throw new IOException("injected device failure"); }
        public void Feed() => Data?.Invoke(new byte[32000], 32000);
        public void Disconnect() => Stopped?.Invoke(new IOException("injected disconnect"));
        public void Stop() => Stopped?.Invoke(null);
        public void Dispose() { BeforeDispose?.Invoke(); Disposed = true; }
    }
    public static int CrashWriter(string root)
    {
        var store = new RecordingStore(root);
        var info = store.Create("process crash fixture", false);
        var writer = new WaveFileWriter(store.AudioPath(info.Id), new WaveFormat(16000, 16, 1));
        writer.Write(new byte[32000], 0, 32000); writer.Flush();
        Environment.Exit(0); // Deliberately bypass Dispose and metadata finalization.
        return 1;
    }
    private static async Task CheckDisposalBoundaryAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "DesktopAgent-DisposalTests-" + Guid.NewGuid().ToString("N"));
        var session = new RecordingSession(new RecordingStore(root));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new System.Threading.ManualResetEventSlim();
        var input = new Input { BeforeDispose = () => { entered.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); } };
        session.Start(input, "synthetic disposal gate"); input.Feed();
        Task stop = session.StopAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Check(!stop.IsCompleted, "RF02 stop waits for native input disposal, not only WAV finalization");
        }
        finally { release.Set(); await stop.WaitAsync(TimeSpan.FromSeconds(10)); }
        Check(input.Disposed, "RF02 native input disposed before stop completes");
    }

    public static async Task RunAsync()
    {
        await CheckDisposalBoundaryAsync();
        var root = Path.Combine(Path.GetTempPath(), "DesktopAgent-RecordingTests-" + Guid.NewGuid().ToString("N"));
        var store = new RecordingStore(root);
        var info = await Task.Run(store.CreateFixture);
        byte[] original = File.ReadAllBytes(store.AudioPath(info.Id));
        var transcript = store.TranscribeFixture(info.Id);
        var summary = store.SummarizeFixture(transcript);
        Check(summary.Summary.Length == 1 && summary.Segments.Length == 2, "separate synthetic transcription and summary");
        Check(store.EvidenceTime(summary, summary.Summary[0].SegmentIds[1]) == 2, "summary evidence resolves to original second 2");
        Check(original.SequenceEqual(File.ReadAllBytes(store.AudioPath(info.Id))), "transcription and summary preserve original bytes");
        Check(store.TranscribeFixture(info.Id).Segments[0].Id == transcript.Segments[0].Id, "repeated fixture request preserves segment identity without external calls");
        Reject(() => store.Validate(summary with { SourceHash = "wrong" }), "wrong original version rejected");
        Reject(() => store.Validate(summary with { Segments = [new(info.Id + ":0", 0, 5, "invalid")] }), "out of bounds time rejected");
        Reject(() => store.Validate(summary with { Segments = [new(info.Id + ":0", double.NaN, 2, "invalid")] }), "non finite time rejected");
        Reject(() => store.Validate(summary with { Summary = [new("invalid", ["missing"])] }), "missing evidence rejected");
        Reject(() => store.Validate(summary with { Segments = [transcript.Segments[0], transcript.Segments[0]] }), "duplicate or overlapping segment rejected");
        Reject(() => store.AudioPath("../outside"), "path traversal rejected");
        var restarted = new RecordingStore(root);
        Check(restarted.Read(info.Id).Sha256 == info.Sha256 && restarted.List().Length == 1, "recording metadata survives store restart");
        File.AppendAllText(store.AudioPath(info.Id), "changed");
        Reject(() => store.Validate(summary), "modified original blocks stale evidence");
        var session = new RecordingSession(store);
        var source = new Input(); session.Start(source, "synthetic device"); source.Feed();
        Check(session.Active && session.Seconds == 1, "explicit start captures supplied audio duration");
        var duplicate = new Input(); Reject(() => session.Start(duplicate, "second"), "simultaneous capture rejected");
        Check(duplicate.Disposed, "rejected input disposed");
        await session.StopAsync();
        var saved = store.Read(session.CurrentId!);
        Check(!session.Active && saved.State == "Saved" && saved.DurationSeconds == 1, "stop finalizes local WAV");
        var bytes = File.ReadAllBytes(store.AudioPath(saved.Id)); source.Feed();
        Check(bytes.SequenceEqual(File.ReadAllBytes(store.AudioPath(saved.Id))), "late data after stop cannot alter original");
        Reject(() => store.TranscribeFixture(saved.Id), "real recording cannot receive mock transcription");
        var interrupted = new Input(); session.Start(interrupted, "disconnect device"); interrupted.Feed(); interrupted.Disconnect();
        Check(store.Read(session.CurrentId!).State == "Interrupted" && !session.Active, "device interruption preserves partial audio without switching");
        Reject(() => session.Start(new Input { FailStart = true }, "denied"), "capture start failure reported");
        Check(!session.Active, "start failure releases active state");
        var failed = new Input(); session.Start(failed, "save failure"); failed.Feed();
        string failedId = session.CurrentId!;
        Directory.CreateDirectory(Path.Combine(root, failedId, "recording.json.tmp"));
        await session.StopAsync();
        Check(session.Status.Contains("저장 오류") && File.Exists(store.AudioPath(failedId)), "metadata save failure never reports success and preserves original");
        Directory.Delete(Path.Combine(root, failedId, "recording.json.tmp"));
        store.Recover(); Check(store.Read(failedId).State == "Interrupted", "restart recovers retained WAV after failed metadata save");
        var crash = store.Create("crash fixture", false);
        using (var writer = new WaveFileWriter(store.AudioPath(crash.Id), new WaveFormat(16000, 16, 1))) { writer.Write(new byte[32000], 0, 32000); writer.Flush(); }
        new RecordingStore(root).Recover();
        Check(store.Read(crash.Id).State == "Interrupted" && store.Read(crash.Id).DurationSeconds == 1, "unfinished session recovers playable flushed data");
        string crashRoot = Path.Combine(root, "process-crash");
        var processInfo = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        processInfo.ArgumentList.Add("--recording-crash"); processInfo.ArgumentList.Add(crashRoot);
        using (var child = System.Diagnostics.Process.Start(processInfo)!)
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Check(child.ExitCode == 0, "separate recording writer exits before finalization");
        }
        var recovered = new RecordingStore(crashRoot); recovered.Recover();
        Check(recovered.List().Single().State == "Interrupted" && recovered.List().Single().DurationSeconds == 1,
            "real process restart recovers flushed original without overwrite");
        // Real WPF window and controls; input remains injected, no microphone or speaker activation.
        var hiddenInput = new Input();
        var window = new RecordingWindow(store, _ => hiddenInput, () => [new("fake", "합성 장치")]);
        await window.InitializeAsync(); window.Show(); window.UpdateLayout();
        var bitmap = new RenderTargetBitmap(500, 650, 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "recording-preview.png"))) encoder.Save(output);
        Check(window.IsVisible && bitmap.PixelWidth == 500, "recording WPF window renders");
        Button FindButton(string text) => new[]{"start","stop","fixture","transcribe","summarize"}.Select(name=>Field<Button>(window,name)).Single(b=>Equals(b.Content,text));
        var list = Field<ListBox>(window,"recordings");
        Check(Field<StackPanel>(window,"diagnostics").Visibility==Visibility.Collapsed,"development fixture controls are outside the normal recording flow");
        int before = list.Items.Count;
        FindButton("합성 시험 자료 만들기").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => list.Items.Count == before + 1 && FindButton("녹음 시작").IsEnabled);
        list.SelectedIndex = 0;
        FindButton("합성 자료 전사 (모형)").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var resultPanel = Field<StackPanel>(window,"results");
        await Until(() => Nodes<TextBox>(resultPanel).Count() == 2 && FindButton("녹음 시작").IsEnabled);
        FindButton("합성 전사의 요약 (모형)").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => Nodes<TextBox>(resultPanel).Count() == 1 && FindButton("녹음 시작").IsEnabled);
        Check(Nodes<Button>(resultPanel).Count() == 2, "real UI fixture to transcript to summary exposes timestamp evidence controls");
        window.UpdateLayout(); bitmap.Render(window);
        encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "recording-preview.png"))) encoder.Save(output);
        RecordingTests.Scroller(window).ScrollToEnd(); window.UpdateLayout(); bitmap.Render(window);
        encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "recording-evidence-preview.png"))) encoder.Save(output);
        FindButton("녹음 시작").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => window.Session.Active && FindButton("중지·저장").IsEnabled);
        hiddenInput.Feed(); window.Close();
        Check(Application.Current.Windows.OfType<Window>().Any(w => w.Title == "녹음 상태" && w.IsVisible), "recording badge remains visible when panel hides");
        Check(!window.IsVisible && window.Session.Active, "closing panel hides without stopping capture");
        window.Shutdown();
        Check(!window.Session.Active && store.Read(window.Session.CurrentId!).State == "Saved", "shutdown waits for original finalization");
        Check(DesktopAgent.Common.Navigation.FeatureCatalog.Groups.SelectMany(x => x.Entries).Single(x => x.Id == "RecordingSummary").CanOpen, "recording entry connected to common menus");
        // Preserve isolated fixtures for inspection; no access to user recordings.
        Console.WriteLine("T13 fixtures: " + root);
        await RecordingManagementTests.RunAsync();
    }
    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition()) { if (DateTime.UtcNow > until) throw new TimeoutException("T13 UI action"); await Task.Delay(20); }
    }
    private static void Reject(Action action, string name)
    {
        bool rejected = false; try { action(); } catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or IOException) { rejected = true; }
        Check(rejected, name);
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("T13: " + message);
        Console.WriteLine("PASS: T13 " + message);
    }
}
