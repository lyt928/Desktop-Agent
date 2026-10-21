using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Features.Recording;

internal static class RecordingManagementTests
{
    public static int Crash(string folder, string checkpoint)
    {
        Directory.CreateDirectory(folder);
        var store = new RecordingStore(Path.Combine(folder, "recordings")) {
            ManagementCheckpoint = stage => { if (stage == checkpoint) Environment.Exit(0); }
        };
        var info = store.CreateFixture();
        store.ApplyChange(store.PreviewChange(info.Id, "Export", Path.Combine(folder, "export.wav")));
        return 2;
    }
    public static async Task RunAsync()
    {
        string folder = Path.Combine(Path.GetTempPath(), "DesktopAgent-RecordingManagement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string root = Path.Combine(folder, "recordings");
        var store = new RecordingStore(root);
        var info = store.CreateFixture();
        byte[] original = File.ReadAllBytes(store.AudioPath(info.Id));
        var result = store.SummarizeFixture(store.TranscribeFixture(info.Id));
        string destination = Path.Combine(folder, "copy.wav");
        var plan = store.PreviewChange(info.Id, "Export", destination);
        Check(plan.Bytes == original.Length && !File.Exists(destination) && store.Operations().Length == 0, "preview creates no copy or operation");
        Check(store.ApplyChange(plan).State == "Completed" && original.SequenceEqual(File.ReadAllBytes(destination)), "export copies identical bytes and commits history");
        Check(original.SequenceEqual(File.ReadAllBytes(store.AudioPath(info.Id))), "export preserves original bytes");
        Reject(() => store.ApplyChange(plan), "same operation cannot execute twice");
        Reject(() => store.PreviewChange(info.Id, "Export", destination), "existing destination cannot be overwritten");
        Reject(() => store.PreviewChange(info.Id, "Export", store.AudioPath(info.Id)), "managed original cannot be an export destination");
        Reject(() => store.PreviewChange(info.Id, "Export", @"\\server\share\copy.wav"), "network destination rejected before access");
        Reject(() => store.PreviewChange(info.Id, "Export", Path.Combine(folder, "NUL.wav")), "reserved device destination rejected");
        string collision = Path.Combine(folder, "race.wav");
        var racing = store.PreviewChange(info.Id, "Export", collision);
        File.WriteAllText(collision, "existing user file");
        Reject(() => store.ApplyChange(racing), "destination created after preview is preserved");
        Check(File.ReadAllText(collision) == "existing user file", "conflict retains destination contents");
        using (var locked = new FileStream(store.AudioPath(info.Id), FileMode.Open, FileAccess.Read, FileShare.None))
            Reject(() => store.PreviewChange(info.Id, "Trash"), "locked source blocks mutation");
        var stale = store.PreviewChange(info.Id, "Export", Path.Combine(folder, "stale.wav"));
        var trash = store.PreviewChange(info.Id, "Trash");
        store.ApplyChange(trash);
        Check(store.Read(info.Id).DeletedAt == trash.Created && File.Exists(store.AudioPath(info.Id)), "trash retains the original and records deletion date");
        Reject(() => store.ApplyChange(stale), "preview invalidated by later trash operation");
        Reject(() => store.TranscribeFixture(info.Id), "trashed source cannot be transcribed");
        Reject(() => store.EvidenceTime(result, result.Segments[1].Id), "trashed source cannot be used by stale evidence");
        Reject(() => store.PlaybackPath(info.Id, 0), "trashed source cannot be played");
        var restarted = new RecordingStore(root);
        restarted.Recover();
        Check(restarted.Read(info.Id).DeletedAt != null, "trash state survives restart");
        restarted.ApplyChange(restarted.PreviewChange(info.Id, "Restore"));
        Check(restarted.Read(info.Id).DeletedAt == null && original.SequenceEqual(File.ReadAllBytes(store.AudioPath(info.Id))), "restore preserves original bytes and identity");
        Check(store.EvidenceTime(result, result.Segments[1].Id) == 2 && store.PlaybackPath(info.Id, 2) == store.AudioPath(info.Id), "restored evidence retains original second 2");
        Reject(() => store.PlaybackPath(info.Id, double.NaN), "invalid playback time rejected");
        Reject(() => store.PlaybackPath(info.Id, 4), "playback beyond end rejected");
        var active = store.Create("synthetic active", false);
        Reject(() => store.PreviewChange(active.Id, "Trash"), "recording in progress cannot be managed");

        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Reject(() => store.ApplyChange(store.PreviewChange(info.Id, "Export", Path.Combine(folder, "cancelled.wav")), cancelled.Token), "cancel before copy causes no changes");
        Check(!File.Exists(Path.Combine(folder, "cancelled.wav")), "cancel leaves no output");
        using var during = new CancellationTokenSource();
        var cancellingStore = new RecordingStore(root) { ManagementCheckpoint = stage => { if (stage == "Copied") during.Cancel(); } };
        var cancelPlan = cancellingStore.PreviewChange(info.Id, "Export", Path.Combine(folder, "mid-cancel.wav"));
        Reject(() => cancellingStore.ApplyChange(cancelPlan, during.Token), "cancellation before publish is honored");
        Check(!File.Exists(cancelPlan.Destination) && !File.Exists(cancelPlan.Destination + "." + cancelPlan.Id + ".partial")
            && store.Operations().Single(x => x.Change.Id == cancelPlan.Id).State == "NotApplied", "cancel removes owned temporary output and records result");
        var failing = new RecordingStore(root) { ManagementCheckpoint = stage => { if (stage == "Copied") throw new IOException("injected full disk"); } };
        var failPlan = failing.PreviewChange(info.Id, "Export", Path.Combine(folder, "failed.wav"));
        Reject(() => failing.ApplyChange(failPlan), "injected write failure reported");
        Check(!File.Exists(failPlan.Destination) && store.Operations().Single(x => x.Change.Id == failPlan.Id).State == "NotApplied", "failed copy never publishes success");
        var interruptedCommit = new RecordingStore(root) { ManagementCheckpoint = stage => { if (stage == "Committed") throw new IOException("injected journal failure"); } };
        var commitPlan = interruptedCommit.PreviewChange(info.Id, "Trash");
        Reject(() => interruptedCommit.ApplyChange(commitPlan), "journal failure after mutation remains uncertain");
        store.RecoverOperations();
        Check(store.Read(info.Id).DeletedAt != null && store.Operations().Single(x => x.Change.Id == commitPlan.Id).State == "Completed", "restart reconciles applied trash without repeating it");
        store.ApplyChange(store.PreviewChange(info.Id, "Restore"));
        var uncertainExport = interruptedCommit.PreviewChange(info.Id, "Export", Path.Combine(folder, "uncertain.wav"));
        Reject(() => interruptedCommit.ApplyChange(uncertainExport), "export journal interruption is reported without rolling back published copy");
        File.WriteAllText(uncertainExport.Destination!, "modified after export");
        store.RecoverOperations();
        Check(store.Operations().Single(x => x.Change.Id == uncertainExport.Id).State == "ReviewRequired"
            && File.ReadAllText(uncertainExport.Destination!) == "modified after export", "recovery preserves modified output and requires review");
        var metadataFailure = store.PreviewChange(info.Id, "Trash");
        string metadataTemp = Path.Combine(root, info.Id, "recording.json.tmp");
        Directory.CreateDirectory(metadataTemp);
        Reject(() => store.ApplyChange(metadataFailure), "metadata write failure blocks trash completion");
        Directory.Delete(metadataTemp);
        Check(store.Read(info.Id).DeletedAt == null && store.Operations().Single(x => x.Change.Id == metadataFailure.Id).State == "NotApplied",
            "failed trash leaves active source unchanged");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var concurrentStore = new RecordingStore(root) { ManagementCheckpoint = stage => {
            if (stage == "Prepared") { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); }
        } };
        var concurrentPlan = concurrentStore.PreviewChange(info.Id, "Export", Path.Combine(folder, "concurrent.wav"));
        var running = Task.Run(() => concurrentStore.ApplyChange(concurrentPlan));
        try
        {
            Check(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(10))), "first management operation acquires process lock");
            Reject(() => store.PreviewChange(info.Id, "Trash"), "second store cannot manage source during export");
        }
        finally { release.Set(); }
        Check((await running).State == "Completed", "serialized export completes after contention");
        var changedPlan = store.PreviewChange(info.Id, "Export", Path.Combine(folder, "changed.wav"));
        File.AppendAllText(store.AudioPath(info.Id), "changed");
        Reject(() => store.ApplyChange(changedPlan), "original modified after preview blocks export");
        Check(!File.Exists(changedPlan.Destination), "changed original never exported");

        foreach (string stage in new[] { "Prepared", "Copied", "Committed" })
        {
            string crashFolder = Path.Combine(folder, "crash-" + stage);
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--recording-management-crash"); start.ArgumentList.Add(crashFolder); start.ArgumentList.Add(stage);
            using var child = System.Diagnostics.Process.Start(start)!;
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Check(child.ExitCode == 0, "process interrupted during " + stage);
            var recovered = new RecordingStore(Path.Combine(crashFolder, "recordings"));
            recovered.RecoverOperations();
            string expected = stage == "Prepared" ? "NotApplied" : stage == "Copied" ? "ReviewRequired" : "Completed";
            Check(recovered.Operations().Single().State == expected, "process recovery reconciles " + stage + " without overwrite");
            Check(File.Exists(recovered.AudioPath(recovered.List().Single().Id)), "process interruption retains original during " + stage);
        }
        await UiAsync(Path.Combine(folder, "ui"));
        Console.WriteLine("T13 management fixtures: " + folder);
    }
    private static async Task UiAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var store = new RecordingStore(Path.Combine(folder, "recordings"));
        var info = store.CreateFixture();
        bool approve = false;
        int previews = 0;
        var media = new MediaPlayer { IsMuted = true };
        var window = new RecordingWindow(store, enumerateDevices: () => [],
            chooseExport: _ => Path.Combine(folder, "ui-copy.wav"), confirmChange: _ => { previews++; return approve; }, playback: media);
        await window.InitializeAsync(); window.Show();
        var list = RecordingTests.Field<ListBox>(window,"recordings");
        var trashView = RecordingTests.Field<CheckBox>(window,"trashView");
        Button Find(string label) => new[]{"start","export","trash","restore","transcribe","summarize","play"}.Select(name=>RecordingTests.Field<Button>(window,name)).Single(b=>Equals(b.Content,label));
        void Click(string label) => Find(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        list.SelectedIndex = 0;
        Click("원본 WAV 내보내기"); await Until(() => previews == 1 && Find("녹음 시작").IsEnabled);
        Check(!File.Exists(Path.Combine(folder, "ui-copy.wav")), "UI preview cancellation has no effect");
        approve = true;
        Click("원본 WAV 내보내기"); await Until(() => File.Exists(Path.Combine(folder, "ui-copy.wav")) && Find("녹음 시작").IsEnabled);
        Check(store.Operations().Single().State == "Completed", "UI export commits local copy and history");
        list.SelectedIndex = 0;
        Click("휴지통으로 보내기"); await Until(() => list.Items.Count == 0 && Find("녹음 시작").IsEnabled);
        Check(store.Read(info.Id).DeletedAt != null, "UI trash removes source from active list");
        trashView.IsChecked = true; await Until(() => list.Items.Count == 1 && Find("선택 녹음 복원").IsEnabled);
        list.SelectedIndex = 0; Click("선택 녹음 복원"); await Until(() => list.Items.Count == 0 && Find("녹음 시작").IsEnabled);
        trashView.IsChecked = false; await Until(() => list.Items.Count == 1 && Find("녹음 시작").IsEnabled);
        Check(store.Read(info.Id).DeletedAt == null, "UI restore returns source to original list");
        list.SelectedIndex = 0; Click("합성 자료 전사 (모형)");
        var resultPanel = RecordingTests.Field<StackPanel>(window,"results");
        await Until(() => RecordingTests.Nodes<TextBox>(resultPanel).Count() == 2 && Find("녹음 시작").IsEnabled);
        Click("합성 전사의 요약 (모형)"); await Until(() => RecordingTests.Nodes<TextBox>(resultPanel).Count() == 1 && Find("녹음 시작").IsEnabled);
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        media.MediaOpened += (_, _) => opened.TrySetResult(true);
        media.MediaFailed += (_, _) => opened.TrySetResult(false);
        RecordingTests.Nodes<Button>(resultPanel).Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool nativeOpened;
        try { nativeOpened = await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException) { nativeOpened = false; }
        if (nativeOpened)
        {
            await Task.Delay(80);
            Check(media.IsMuted && media.NaturalDuration.HasTimeSpan && Math.Abs(media.NaturalDuration.TimeSpan.TotalSeconds - 4) < .1,
                $"native muted MediaPlayer opens restored WAV (muted={media.IsMuted}, duration={media.NaturalDuration})");
            Check(media.Position.TotalSeconds >= 1.8 && media.Position.TotalSeconds < 3.5, "native evidence playback seeks to second 2");
        }
        else Console.WriteLine("UNVERIFIED: T13 native MediaPlayer unavailable or timed out; audible quality not tested.");
        Click("재생 중지");
        window.UpdateLayout();
        RecordingTests.Scroller(window).ScrollToVerticalOffset(180); window.UpdateLayout();
        var bitmap = new RenderTargetBitmap(500, 650, 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(AppContext.BaseDirectory, "recording-management-preview.png"))) encoder.Save(output);
        Check(previews == 4, "UI confirms export and trash/restore individually");
        window.Shutdown();
    }
    private static async Task Until(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!predicate()) { if (DateTime.UtcNow >= deadline) throw new TimeoutException("T13 management UI"); await Task.Delay(20); }
    }
    private static void Reject(Action action, string name)
    {
        bool rejected = false;
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or OperationCanceledException) { rejected = true; }
        Check(rejected, name);
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("T13 management: " + message);
        Console.WriteLine("PASS: T13 management " + message);
    }
}
