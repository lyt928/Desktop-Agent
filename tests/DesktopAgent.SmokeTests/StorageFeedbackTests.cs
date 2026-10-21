using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopAgent;
using DesktopAgent.Features.FileOrganization;

internal static class StorageFeedbackTests
{
    public static async Task RunAsync()
    {
        await CheckOperationLifetimeAsync();
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T08-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "originals")).FullName;
            string sub = Directory.CreateDirectory(Path.Combine(source, "하위")).FullName;
            File.WriteAllText(Path.Combine(source, "자료.PDF"), "isolated T08 source");
            File.WriteAllText(Path.Combine(sub, "과제.docx"), "isolated T08 child");
            var before = Snapshot(source);
            string seed = Path.Combine(root, "seed.json");
            var initial = new StorageSession(new StorageRepository(seed)); await initial.LoadAsync(); await initial.CreateCategoryAsync("공부");
            string? baseline = null;
            foreach (string mode in new[] { "on", "off", "observer-error", "hidden", "quiet" })
            {
                string db = Path.Combine(root, mode + ".json"); File.Copy(seed, db);
                using var scanGate = new ManualResetEventSlim();
                using var saveGate = new ManualResetEventSlim();
                using var saveEntered = new ManualResetEventSlim();
                bool saveFails = false;
                var session = new StorageSession(new StorageRepository(db, () =>
                {
                    saveEntered.Set();
                    if (!saveGate.Wait(TimeSpan.FromSeconds(10))) throw new IOException("fixture save gate timed out");
                    if (saveFails) throw new IOException("injected save failure");
                }));
                await session.LoadAsync();
                var feedback = new StorageFeedback(); var history = new List<StorageNotice>();
                if (mode == "observer-error")
                {
                    feedback.Changed += _ => throw new InvalidOperationException("injected presentation observer error");
                    session.SaveCompleted += (_, _) => throw new InvalidOperationException("injected save observer error");
                }
                feedback.Changed += history.Add;
                var pet = new CharacterWindow(() => 0.25); pet.Show(); await pet.AssetLoad;
                pet.ConnectStorageFeedback(feedback);
                var window = new StorageWindow(session, new StorageScanner(new GatedReader(source, scanGate)), feedback); window.Show();
                try
                {
                    if (mode == "off") pet.SetStorageEffectsEnabled(false);
                    if (mode == "hidden") pet.Hide();
                    if (mode == "quiet") pet.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
                    var categories = (ComboBox)window.FindName("CategoryFilter"); categories.SelectedIndex = 2;
                    var scan = window.PreviewAsync(new[] { source, Path.Combine(root, "missing") });
                    await Pump();
                    Check(window.IsBusy && feedback.Latest?.Phase == StoragePhase.Scanning && session.Items.Count == 0, mode + ": receipt/scan do not imply registration");
                    Check(history.Take(2).Select(n => n.Phase).SequenceEqual(new[] { StoragePhase.Received, StoragePhase.Scanning }), "receipt and scan have distinct state contract");
                    if (mode is "off" or "hidden" or "quiet") Check(!pet.IsStorageBubbleVisible, mode + ": optional reaction suppressed");
                    else Check(pet.IsStorageBubbleVisible && pet.StorageCueText == "확인", "existing pet bubble reflects real pending scan");
                    scanGate.Set(); await scan;
                    Check(feedback.Latest is { Phase: StoragePhase.Partial, Excluded: 1, Available: 4 } && window.StatusText.Contains("확인 필요 1"), "partial preview reports actual counts and keeps item reasons");
                    var saving = window.AcceptPendingAsync(); await Until(() => saveEntered.IsSet); await Pump();
                    Check(!saving.IsCompleted && feedback.Latest?.Phase == StoragePhase.Saving && !history.Any(n => n.Phase == StoragePhase.Registered), "blocked durable write cannot publish registration success");
                    Check(!((Button)window.FindName("CancelScan")).IsEnabled, "scan cancel is disabled while atomic save is underway");
                    window.Close(); // User close hides; does not cancel the write.
                    Check(!window.IsVisible && window.IsBusy, "warehouse hide leaves pending data operation running");
                    saveGate.Set(); await saving; await Pump();
                    Check(feedback.Latest is { Phase: StoragePhase.Registered, Excluded: 1 } && window.StatusText.Contains("창고에 등록됨") && window.StatusText.Contains("제외 이유:"), mode + ": success reported after durable registration with partial exclusion and reasons");
                    var loaded = new StorageSession(new StorageRepository(db)); await loaded.LoadAsync();
                    Check(loaded.Query(initial.Categories.Single().Id, "전체 파일").Count == 2, mode + ": durable recursive category result restored");
                    string saved = File.ReadAllText(db);
                    var comparable = JsonSerializer.Deserialize<StorageData>(saved)!;
                    Check(comparable.AddedUtc.Count == loaded.Items.Count && comparable.AddedUtc.Values.All(t => t.Kind == DateTimeKind.Utc), mode + ": each registered item has a durable UTC date");
                    // Separate imports happen at different times; compare all data except the clock values.
                    foreach (string path in comparable.AddedUtc.Keys.ToArray()) comparable.AddedUtc[path] = DateTime.UnixEpoch;
                    string normalized = JsonSerializer.Serialize(comparable); baseline ??= normalized;
                    Check(normalized == baseline, mode + ": identical durable registration data across presentation modes");
                    if (mode == "observer-error") Check(feedback.ObserverErrors > 0 && session.ObserverErrors == 1, "presentation and legacy save observer exceptions cannot turn commit into failure");
                    if (mode == "on")
                    {
                        Check(pet.StorageCueText == "등록!", "partial saved result does not pretend all inputs registered");
                        Capture(pet, "pet"); window.Show(); window.UpdateLayout(); Capture(window, "window");
                        await Task.Delay(2200);
                        Check(!pet.IsStorageBubbleVisible, "registration cue expires without holding up data work");
                    }
                    if (mode is "off" or "hidden" or "quiet")
                    {
                        pet.SetStorageEffectsEnabled(true); if (!pet.IsVisible) pet.Show(); if (pet.Mode == DesktopAgent.Character.CompanionMode.Focus) pet.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
                        await Pump(); Check(!pet.IsStorageBubbleVisible, "suppressed results are not replayed on restore");
                    }
                    // Repeat the same write with an actual failing commit under each presentation condition.
                    if (mode == "off") pet.SetStorageEffectsEnabled(false);
                    if (mode == "hidden") pet.Hide();
                    if (mode == "quiet") pet.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
                    history.Clear(); saveFails = true;
                    await window.PreviewAsync(new[] { source }); await window.AcceptPendingAsync(); await Pump();
                    Check(feedback.Latest?.Phase == StoragePhase.Failed && !history.Any(n => n.Phase == StoragePhase.Registered) && window.Pending is not null && saved == File.ReadAllText(db), mode + ": failed save preserves data and never emits completion");
                }
                finally { scanGate.Set(); saveGate.Set(); window.AllowClose = true; window.Close(); pet.Close(); }
            }
            await CancellationAndError(source);
            await BurstAndControls();
            Check(before.SequenceEqual(Snapshot(source)), "T08 original paths, names, contents, timestamps and surrounding entries unchanged: zero source writes");
        }
        finally
        {
            string full = Path.GetFullPath(root);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("DesktopAgent-T08-")) throw new InvalidOperationException("unsafe fixture cleanup");
            Directory.Delete(full, true);
        }
    }
    private static async Task CancellationAndError(string source)
    {
        using var gate = new ManualResetEventSlim();
        var session = new StorageSession(); var feedback = new StorageFeedback();
        var window = new StorageWindow(session, new StorageScanner(new GatedReader(source, gate)), feedback); window.Show();
        try
        {
            var scan = window.PreviewAsync(new[] { source }); await Pump(); window.Hide();
            Check(window.IsBusy && feedback.Latest?.Phase == StoragePhase.Scanning, "hiding warehouse does not cancel scan");
            ((Button)window.FindName("CancelScan")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); gate.Set(); await scan;
            Check(feedback.Latest?.Phase == StoragePhase.Cancelled && session.Items.Count == 0 && !((Button)window.FindName("AcceptScan")).IsEnabled, "explicit scan cancellation reports no registration and disables save");
            ((Button)window.FindName("DiscardScan")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(feedback.Latest?.Phase == StoragePhase.Discarded && session.Items.Count == 0, "discarded preview is not registered or described as saved");
        }
        finally { gate.Set(); window.AllowClose = true; window.Close(); }
        var error = new StorageWindow(new StorageSession(), new StorageScanner(new BrokenReader()), feedback); error.Show();
        try { await error.PreviewAsync(new[] { source }); Check(feedback.Latest?.Phase == StoragePhase.Failed && error.StatusText.Contains("조회 실패"), "unexpected scan failure has an error state, not a completion cue"); }
        finally { error.AllowClose = true; error.Close(); }
        using var exitGate = new ManualResetEventSlim();
        var closing = new StorageWindow(new StorageSession(), new StorageScanner(new GatedReader(source, exitGate)), feedback); closing.Show();
        var pending = closing.PreviewAsync(new[] { source }); await Pump(); closing.AllowClose = true; closing.Close(); exitGate.Set(); await pending;
        Check(feedback.Latest?.Phase == StoragePhase.Cancelled, "actual window shutdown cancels scan independently of hide");
        var limited = new StorageWindow(new StorageSession(), new StorageScanner(new ManyReader(source)), feedback); limited.Show();
        try { await limited.PreviewAsync(new[] { source }); Check(feedback.Latest?.Phase == StoragePhase.Partial && limited.Pending?.Limited == true && !((Button)limited.FindName("AcceptScan")).IsEnabled && !limited.StatusText.Contains('%'), "large bounded scan shows unqueried scope without percentage or success"); }
        finally { limited.AllowClose = true; limited.Close(); }
    }
    private static async Task BurstAndControls()
    {
        var feedback = new StorageFeedback(); var pet = new CharacterWindow(() => 0.25); pet.Show(); await pet.AssetLoad; pet.ConnectStorageFeedback(feedback);
        try
        {
            int count = pet.StoragePresentationCount;
            for (int i = 0; i < 10000; i++) feedback.Publish(new(StoragePhase.Scanning, "확인 중"));
            feedback.Publish(new(StoragePhase.Failed, "마지막 실제 오류")); await Pump();
            Check(pet.StoragePresentationCount == count + 1 && pet.StorageCueText == "확인!" && (string)pet.ToolTip == "마지막 실제 오류", "10000 consecutive events coalesce to latest actual result without animation backlog");
            pet.ToggleMode(DesktopAgent.Character.CompanionMode.Focus); Check(!pet.IsStorageBubbleVisible, "enabling focus mode immediately clears active storage reaction"); pet.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
            feedback.Publish(new(StoragePhase.Saving, "저장 중")); pet.Hide(); pet.Show(); await Pump(); Check(!pet.IsStorageBubbleVisible, "queued presentation is discarded on hide and not replayed");
            feedback.Publish(new(StoragePhase.ConnectionRequired, "원본 연결 확인 필요")); await Pump(); Check(pet.StorageCueText == "확인!", "T09 connection-state presentation contract needs no refresh engine");
            var settings = new SettingsWindow(pet, () => { }); settings.Open();
            try { var toggle = (CheckBox)settings.FindName("StorageEffects"); toggle.IsChecked = false; Check(!pet.StorageEffectsEnabled && !pet.IsStorageBubbleVisible, "real WPF settings switch disables only storage reactions"); toggle.IsChecked = true; }
            finally { settings.Close(); }
            feedback.Publish(new(StoragePhase.Refreshing, "로컬 조회 중")); await Pump(); Check(pet.StorageCueText == "확인", "T09 refresh state uses non-completion checking cue");
            pet.SetTimerBadge("00:00:10");
            Check(pet.ShowNotification("Timer complete") && !pet.IsStorageBubbleVisible,
                "timer notification replaces the active storage cue");
            feedback.Publish(new(StoragePhase.Registered, "Stored")); await Pump();
            pet.SetMenuOpen(false);
            Check(pet.IsNotificationVisible && pet.NotificationMessage == "Timer complete" && !pet.IsStorageBubbleVisible,
                "storage feedback and activity refresh preserve the timer notification");
            Check(pet.IsTimerBadgeVisible, "timer badge remains visible during storage feedback");
            pet.SetMenuOpen(true); pet.SetMenuOpen(false);
            feedback.Publish(new(StoragePhase.Registered, "Stored")); await Pump();
            Check(pet.IsStorageBubbleVisible, "storage feedback resumes after timer notification dismissal");
            await Task.Delay(2200);
            Check(!pet.IsStorageBubbleVisible && pet.IsTimerBadgeVisible,
                "storage cue retains its two-second lifetime after a timer notification");
        }
        finally { pet.Close(); }
        feedback.Publish(new(StoragePhase.Registered, "창고에 등록됨")); await Pump(); Check(feedback.ObserverErrors == 0, "closed character detaches presentation observer");
    }
    private sealed class GatedReader(string root, ManualResetEventSlim gate) : IStorageReader
    {
        public FileAttributes Attributes(string path)
        { if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase) && !gate.Wait(TimeSpan.FromSeconds(10))) throw new IOException("fixture scan gate timed out"); return File.GetAttributes(path); }
        public IEnumerable<string> Children(string path) => Directory.EnumerateFileSystemEntries(path);
    }
    private sealed class BrokenReader : IStorageReader
    { public FileAttributes Attributes(string path) => throw new InvalidOperationException("fixture reader failure"); public IEnumerable<string> Children(string path) => Array.Empty<string>(); }
    private sealed class ManyReader(string root) : IStorageReader
    {
        public FileAttributes Attributes(string path) => path.EndsWith(".pdf") ? FileAttributes.Normal : FileAttributes.Directory;
        public IEnumerable<string> Children(string path) => Enumerable.Range(0, 10020).Select(i => Path.Combine(root, i + ".pdf"));
    }
    private static async Task CheckOperationLifetimeAsync()
    {
        var state = new StorageOperationState();
        var scan = state.Begin(cancellable: true);
        var completed = state.Completion;
        bool rejected = false;
        try { state.Begin(); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "RF03 overlapping storage operation is rejected");
        state.Cancel();
        Check(scan.Token.IsCancellationRequested && state.IsBusy && !completed.IsCompleted,
            "RF03 cancellation does not signal completion before work releases ownership");
        scan.Dispose();
        await completed;
        Check(!state.IsBusy && !state.CanCancel, "RF03 completed scan releases busy and cancellation state");
        state.IsSuspended = true;
        rejected = false;
        try { state.Begin(); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "RF03 suspended storage rejects queued work");
        state.IsSuspended = false;
        using (var save = state.Begin())
        {
            state.Cancel();
            Check(!save.Token.IsCancellationRequested && !state.CanCancel && state.IsBusy,
                "RF03 resumed durable save retains non-cancellable policy");
            scan.Dispose();
            Check(state.IsBusy, "RF03 repeated old disposal cannot complete a newer operation");
        }
        try
        {
            using var initialization = state.Begin(initialization: true);
            throw new IOException("synthetic initialization failure");
        }
        catch (IOException) { }
        Check(!state.IsBusy && state.Completion.IsCompleted, "RF03 exceptional operation releases shutdown wait");
    }
    private static async Task Pump() => await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    private static async Task Until(Func<bool> condition) { for (int i = 0; i < 500 && !condition(); i++) await Task.Delay(10); Check(condition(), "controlled IO boundary reached"); }
    private static void Capture(Window window, string suffix)
    {
        string? prefix = Environment.GetEnvironmentVariable("DESKTOP_AGENT_T08_PREVIEW"); if (string.IsNullOrEmpty(prefix)) return;
        window.UpdateLayout(); var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = File.Create(prefix + "-" + suffix + ".png"); encoder.Save(stream);
    }
    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Prepend(root)
        .Select(p => Path.GetRelativePath(root, p) + ":" + File.GetCreationTimeUtc(p).Ticks + ":" + File.GetLastWriteTimeUtc(p).Ticks + (Directory.Exists(p) ? "/" : ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))))
        .OrderBy(x => x, StringComparer.Ordinal).ToArray();
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }
}
