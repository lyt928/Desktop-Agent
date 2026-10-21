using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.Recording;
using DesktopAgent.Features.ScheduleAutomation;
using Microsoft.Data.Sqlite;

internal static class SchedulePreparedResultTests
{
    private const string Ownership = "T24 prepared results only";
    private const string Summary = "샘플 보고서는 10월 22일 오후 3시에 검토될 예정이다.";
    public static async Task RunAsync(bool real = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T24Prepared-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "ownership.txt"), Ownership);
        RecordingWindow? recording = null; ChatWindow? chat = null; ScheduleReviewWindow? review = null;
        try
        {
            var store = new RecordingStore(Path.Combine(root, "audio"));
            string id = real ? CopyRealFixture(store) : CreateMockFixture(store);
            var info = store.Read(id); DateTimeOffset now = DateTimeOffset.UtcNow;
            string originalHash = Hash(store.AudioPath(id)), resultHash = Hash(store.ProcessingPath(id));
            int sends = 0;
            var processor = new RecordingProcessor(store, (_, _) => { sends++; throw new Exception("T24 must not send."); }, () => now);
            var state = await processor.ReopenAsync(id);
            Check(state.State == "summarized" && state.Result is not null, real ? "real provider result reopens unchanged" : "persisted provider model reopens");
            var result = state.Result!;
            int summaryIndex = Array.FindIndex(result.Summary, x => x.Text == Summary);
            int segmentIndex = Array.FindIndex(result.Segments, x => x.Text.Contains("Review the sample report", StringComparison.Ordinal));
            Check(summaryIndex >= 0 && segmentIndex >= 0, "use original prepared sentences without replacing provider text");
            string db = Path.Combine(root, "events.db"), chatRoot = Path.Combine(root, "chat");
            var provider = new LocalProvider(db); ScheduleRegistration? registration = null; ScheduleInput? captured = null;
            chat = new ChatWindow(() => ChatSession.CreateAsync(chatRoot), workItems: provider);
            chat.AiSend = (_, _) => { sends++; throw new Exception("T24 imports remain local."); };
            chat.CanForgetDrafts = () => registration?.Busy != true;
            chat.ForgetDrafts = () => { review?.Close(); review = null; registration = null; };
            chat.RegisterRequested = async extracted =>
            { registration ??= new(extracted, provider); bool saved = await SaveAsync(registration); return (saved, registration.Notice); };
            chat.ReviewRequested = extracted =>
            { registration ??= new(extracted, provider); review = new(registration) { Owner = chat }; review.Show(); };
            int manual = 0; chat.ManualCalendarRequested = () => manual++;
            recording = new RecordingWindow(store, enumerateDevices: () => Array.Empty<RecordingDevice>(), processor: processor);
            recording.ScheduleRequested = async input => { captured = input; await chat.ImportScheduleAsync(input); };
            chat.Show(); await chat.Ready; recording.Show(); await recording.InitializeAsync();
            Find<ListBox>(recording).Single().SelectedIndex = 0;
            await recording.ReopenAiAsync();
            await WaitAsync(() => RecordingTests.Nodes<Button>(RecordingTests.Field<StackPanel>(recording,"results")).Count(x => Equals(x.Content, "이 요약으로 일정 초안")) == result.Summary.Length);
            Check(sends == 0 && Hash(store.ProcessingPath(id)) == resultHash, "WPF reopen reads saved results with no sender or file rewrite");

            RecordingTests.ResultAction(recording, "이 전사 문장으로 일정 초안", segmentIndex);
            await WaitAsync(() => captured?.Source == WorkItemSource.Voice && chat.Input.IsEnabled);
            Check(captured!.Text == result.Segments[segmentIndex].Text && captured.ReferenceTime == info.Created.AddSeconds(result.Segments[segmentIndex].StartSeconds), "real segment preserves selected text and recording-relative reference time");
            Check(chat.CurrentDraft is null && (await provider.ListAsync()).Count == 0, "unsupported English date sentence stays unsaved rather than inventing a date");
            Click(chat, "캘린더에서 직접 입력"); Check(manual == 1, "unsupported segment offers the existing manual calendar path");

            RecordingTests.ResultAction(recording, "이 요약으로 일정 초안", summaryIndex);
            await WaitAsync(() => chat.CurrentDraft is not null && chat.Input.IsEnabled);
            Check(chat.CurrentExtraction!.Source == WorkItemSource.Meeting && captured!.ReferenceTime == info.Created && chat.CurrentDraft!.Date == new DateOnly(info.Created.Year, 10, 22) && chat.CurrentDraft.StartTime == new TimeOnly(15, 0), "original Korean summary yields Seoul October 22 at 15:00 from recording reference");
            Check((await provider.ListAsync()).Count == 0, "prepared result selection never saves automatically");
            Click(chat, "취소"); Check(chat.CurrentDraft is null && (await provider.ListAsync()).Count == 0, "cancelling actual prepared summary discards its pending draft");
            RecordingTests.ResultAction(recording, "이 요약으로 일정 초안", summaryIndex);
            await WaitAsync(() => chat.CurrentDraft is not null && chat.Input.IsEnabled);
            var extracted = chat.CurrentExtraction!;
            chat.Width = 420; await Task.Delay(50);
            if (real) Preview(chat, "t24-real-summary.png");
            Click(chat, "수정");
            Check(review is not null && review.StartInput.Text == "15:00" && review.DateInput.Text == $"{info.Created.Year}-10-22", "actual summary opens the existing editable confirmation window");
            review!.TitleInput.Text = "합성 보고서 검토 확정";
            if (real) Preview(review, "t24-real-review.png");
            Click(review, "확인하고 등록"); await WaitAsync(() => registration!.Saved);
            Guid savedId = registration!.Id; review.Close(); review = null;
            var item = (await provider.GetAsync(savedId))!;
            Check(item is { Source: WorkItemSource.Meeting, Status: WorkItemStatus.Confirmed, Body: null, Location: null, RecurrenceRule: null } && item.Title == "합성 보고서 검토 확정" && item.StartAt?.ToOffset(TimeSpan.FromHours(9)).Hour == 15, "explicit edited approval stores only confirmed fields and source");
            Check(item.RemindAt == item.StartAt!.Value.AddMinutes(-10), "prepared summary uses the established T18 reminder boundary");
            Check(await new ScheduleRegistration(extracted, provider).SaveAsync(item.Title, $"{info.Created.Year}-10-22", "15:00", "", false) && (await provider.ListAsync()).Count == 1, "same prepared result retry confirms existing row without duplicate");
            Check(new ChatHistory(Path.Combine(chatRoot, "chat-history.db")).Read(now).Count == 0, "real transcript, summary, pending actions are absent from chat history");
            Check(Hash(store.AudioPath(id)) == originalHash && Hash(store.ProcessingPath(id)) == resultHash, "full input-to-save flow preserves original audio and saved provider result bytes");
            await RestartAsync(root);
            await NotificationAsync(provider, item);

            // Persisted T13 state can change without changing the window's in-memory result.
            var pending = new ScheduleRegistration(extracted, new LocalProvider(Path.Combine(root, "blocked.db")));
            var changed = result with { Summary = result.Summary.Select((x, i) => i == summaryIndex ? x with { Text = x.Text + " 변경" } : x).ToArray() };
            store.SaveProcessing(id, state with { Result = changed });
            Check(!await SaveAsync(pending), "replaced persisted result invalidates an already-open confirmation");
            store.SaveProcessing(id, state);
            File.Delete(store.ProcessingPath(id));
            Check(!await SaveAsync(pending), "deleted persisted result cannot be saved from a stale window");
            store.SaveProcessing(id, state);
            now = state.ResultExpiresAt!.Value;
            Check(!await SaveAsync(pending), "30-day result expiry invalidates pending confirmation at the boundary");
            Check((await new LocalProvider(Path.Combine(root, "blocked.db")).ListAsync()).Count == 0, "stale or expired prepared results leave no database row");
            Check((await provider.GetAsync(savedId)) == item, "later source expiry never removes an already-confirmed calendar event");
            Check(sends == 0, "all prepared-result extraction, saving, restart and reminder actions use zero AI calls");
        }
        finally
        {
            review?.Close(); recording?.Shutdown(); chat?.Close(); SqliteConnection.ClearAllPools();
            ValidateOwned(root); Directory.Delete(root, true);
        }
    }

    private static string CreateMockFixture(RecordingStore store)
    {
        var info = store.CreateFixture(); var fixture = store.TranscribeFixture(info.Id);
        var result = fixture with { Segments = [new(info.Id + ":0", 0, info.DurationSeconds, "Review the sample report on Oct. 22 at 3 p.m.")], Summary = [new(Summary, [info.Id + ":0"])] };
        store.SaveProcessing(info.Id, new(1, info.Sha256!, State: "summarized", ResultExpiresAt: DateTimeOffset.UtcNow.AddDays(30), Result: result));
        return info.Id;
    }
    private static string CopyRealFixture(RecordingStore destination)
    {
        // Explicit-only diagnostic. Never enumerate user recordings, credentials, or usage ledgers.
        string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "AiRelay", "T13SyntheticDev");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 || File.ReadAllText(Path.Combine(source, "development-trial.once")) != "T13 synthetic speech only; maximum two calls / USD .01") throw new IOException("Missing owned T13 fixture.");
        string folder = Directory.GetDirectories(source).Single(x => Guid.TryParseExact(Path.GetFileName(x), "N", out _));
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        string id = Path.GetFileName(folder); var sourceStore = new RecordingStore(source); var info = sourceStore.Read(id);
        if (!info.Synthetic || info.Device != "T13 offline synthetic speech" || info.DurationSeconds > 30) throw new IOException("Not the approved synthetic recording.");
        string target = Path.GetDirectoryName(destination.AudioPath(id))!; Directory.CreateDirectory(target);
        foreach (string name in new[] { "recording.json", "original.wav", "processing.json" })
        {
            string file = Path.Combine(folder, name);
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            File.Copy(file, Path.Combine(target, name));
        }
        Check(new[] { "recording.json", "original.wav", "processing.json" }.All(name => Hash(Path.Combine(folder, name)) == Hash(Path.Combine(target, name))), "copy only owned real synthetic fixture with identical bytes");
        return id;
    }
    public static async Task VerifyRestartAsync(string root)
    {
        ValidateOwned(root); var rows = await new LocalProvider(Path.Combine(root, "events.db")).ListAsync();
        Check(rows.Count == 1 && rows[0] is { Title: "합성 보고서 검토 확정", Source: WorkItemSource.Meeting, Body: null }, "separate process restores confirmed summary event without source text");
    }
    private static async Task RestartAsync(string root)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--t24-prepared-read"); start.ArgumentList.Add(root);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); } catch (TimeoutException) { process.Kill(); throw; }
        Console.Write(await output); Check(process.ExitCode == 0, "prepared event restart exits successfully: " + await error);
    }
    private static async Task NotificationAsync(LocalProvider provider, WorkItem item)
    {
        var presenter = new Presenter(); var now = item.RemindAt!.Value; bool quiet = true;
        await using (var notifications = new LocalNotificationService(provider, provider, presenter, () => quiet, TimeZoneInfo.Utc, () => now))
        {
            await notifications.CheckNowAsync(); Check(presenter.Count == 0, "real-result event reminder waits during quiet mode");
            quiet = false; await notifications.CheckNowAsync(); Check(presenter.Count == 1 && presenter.Items.Any(x => x.Key.ItemId == item.Id), "quiet release delivers the saved prepared event through T18");
        }
        await using var restarted = new LocalNotificationService(provider, provider, presenter, () => false, TimeZoneInfo.Utc, () => now);
        await restarted.CheckNowAsync(); Check(presenter.Count == 1, "T18 restart does not duplicate the prepared event reminder");
    }
    private sealed class Presenter : INotificationPresenter
    {
        public int Count; public List<NotificationCandidate> Items = new();
        public Task<bool> PresentAsync(NotificationBatch batch, CancellationToken ct = default) { Count++; Items.AddRange(batch.Items); return Task.FromResult(true); }
    }
    private static Task<bool> SaveAsync(ScheduleRegistration registration)
    { var d = registration.Draft; return registration.SaveAsync(d.Summary, d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.StartTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", d.EndTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", d.AllDay); }
    private static void ValidateOwned(string root)
    {
        root = Path.GetFullPath(root);
        if (Path.GetDirectoryName(root) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(root).StartsWith("DesktopAgent-T24Prepared-", StringComparison.Ordinal) || File.ReadAllText(Path.Combine(root, "ownership.txt")) != Ownership ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Any(x => (File.GetAttributes(x) & FileAttributes.ReparsePoint) != 0)) throw new IOException("Not an owned T24 fixture.");
    }
    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    { if (root is T match) yield return match; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var value in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return value; }
    private static void Click(Window window, string label, int index = 0) => Find<Button>(window).Where(x => Equals(x.Content, label) && x.IsEnabled).ElementAt(index).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task WaitAsync(Func<bool> ready) { for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(30); Check(ready(), "WPF prepared-result action finishes"); }
    private static void Preview(Window window, string name)
    {
        window.UpdateLayout(); var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name)); png.Save(file);
    }
    private static void Check(bool ok, string message) { if (!ok) throw new Exception("FAIL T24 prepared: " + message); Console.WriteLine("PASS T24 prepared: " + message); }
}
