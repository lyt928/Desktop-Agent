using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Notifications;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

internal static class T18NotificationTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 10, 19, 6, 50, 0, TimeSpan.Zero);
    private static readonly Guid ProcessId = Guid.Parse("5b62b64b-f84c-4edf-bf25-8235ee7c0e18");
    private const string Prefix = "DesktopAgent-T18-";

    public static async Task RunAsync(CharacterWindow character)
    {
        string root = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "ownership.txt"), "T18 synthetic fixtures");
        try
        {
            Recurrence();
            await DeliveryAsync(Path.Combine(root, "delivery.db"));
            await SnoozeAsync(Path.Combine(root, "snooze.db"));
            await MigrationAsync(Path.Combine(root, "migration.db"));
            await RestartAsync(Path.Combine(root, "restart.db"));
            await UiAsync(character, Path.Combine(root, "ui.db"));
            await WakeupAsync(character);
        }
        finally
        {
            foreach (var bubble in Bubbles().ToArray()) bubble.Close();
            SqliteConnection.ClearAllPools(); RequireOwned(Path.Combine(root, "any.db"));
            Directory.Delete(root, recursive: true);
        }
    }

    private static WorkItem Event(DateTimeOffset? now = null) => new()
    { Type = WorkItemType.Event, Title = "T18 합성 회의", StartAt = (now ?? Epoch).AddMinutes(10),
        EndAt = (now ?? Epoch).AddMinutes(70), RemindAt = now ?? Epoch, TimeZoneId = "Asia/Seoul" };
    private static NotificationCandidate Candidate(WorkItem item, DateTimeOffset? now = null) =>
        new NotificationDecisionService(TimeZoneInfo.Utc).Evaluate(new[] { item }, now ?? Epoch).Single();

    private static void Recurrence()
    {
        var daily = Event() with { RecurrenceRule = "FREQ=DAILY;COUNT=3" };
        var decisions = new NotificationDecisionService(TimeZoneInfo.Utc);
        Check(decisions.Evaluate(new[] { daily }, Epoch.AddDays(1)).Single().Key.ScheduledForUtc == Epoch.AddDays(1), "daily occurrence gets its own reminder key");
        Check(decisions.Evaluate(new[] { daily }, Epoch.AddDays(3)).Count == 0, "COUNT stops future reminders");
        Check(decisions.Evaluate(new[] { daily with { RecurrenceRule = "FREQ=DAILY;INTERVAL=2" } }, Epoch.AddDays(1)).Count == 0 &&
            decisions.Evaluate(new[] { daily with { RecurrenceRule = "FREQ=DAILY;INTERVAL=2" } }, Epoch.AddDays(2)).Count == 1, "daily interval preserves skipped days");
        var weekly = daily with { RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,WE;COUNT=4" };
        Check(decisions.Evaluate(new[] { weekly }, Epoch.AddDays(2)).Count == 1 && decisions.Evaluate(new[] { weekly }, Epoch.AddDays(7)).Count == 1 &&
            decisions.Evaluate(new[] { weekly }, Epoch.AddDays(1)).Count == 0, "weekly BYDAY selects Monday and Wednesday");
        Check(decisions.Evaluate(new[] { weekly with { RecurrenceRule = "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE" } }, Epoch.AddDays(7)).Count == 0,
            "weekly interval uses Monday week boundaries");
        var inclusive = daily with { RecurrenceRule = "FREQ=DAILY;UNTIL=20261020T070000Z" };
        Check(decisions.Evaluate(new[] { inclusive }, Epoch.AddDays(1)).Count == 1 && decisions.Evaluate(new[] { inclusive }, Epoch.AddDays(2)).Count == 0,
            "UNTIL is inclusive and interpreted as UTC");
        foreach (string bad in new[] { "FREQ=MONTHLY", "FREQ=DAILY;INTERVAL=0", "FREQ=WEEKLY;BYDAY=1MO", "FREQ=DAILY;COUNT=2;UNTIL=20261020T070000Z", "FREQ=DAILY;FREQ=WEEKLY", "FREQ=DAILY;BYSECOND=0", "FREQ=WEEKLY;BYDAY=XX" })
        {
            Check(!NotificationRecurrence.TryExpand(daily with { RecurrenceRule = bad }, Epoch, Epoch.AddDays(30), out _, out var error) && !string.IsNullOrEmpty(error) &&
                decisions.Evaluate(new[] { daily with { RecurrenceRule = bad } }, Epoch).Count == 0, "unsupported recurrence is explicit, with no one-shot fallback: " + bad);
        }
        var invalidZone = daily with { TimeZoneId = "T18/invalid" };
        Check(!NotificationRecurrence.TryExpand(invalidZone, Epoch, Epoch.AddDays(1), out _, out _), "invalid zone does not fall back to local time");
        Check(!NotificationRecurrence.TryExpand(daily with { TimeZoneId = null }, Epoch, Epoch.AddDays(1), out _, out _), "recurrence requires original zone instead of guessing after timezone change");
        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var spring = daily with { StartAt = new DateTimeOffset(2026, 3, 7, 7, 30, 0, TimeSpan.Zero), EndAt = null, RemindAt = null, TimeZoneId = ny.Id };
        Check(NotificationRecurrence.TryExpand(spring, spring.StartAt!.Value, spring.StartAt.Value.AddDays(5), out var dates, out _) && dates.Count == 3 &&
            dates.Select(x => TimeZoneInfo.ConvertTime(x.StartAt!.Value, ny).Day).SequenceEqual(new[] { 7, 9, 10 }), "spring gap is skipped without consuming COUNT");
        var fold = spring with { StartAt = new DateTimeOffset(2026, 10, 31, 5, 30, 0, TimeSpan.Zero) };
        Check(NotificationRecurrence.TryExpand(fold, fold.StartAt!.Value, fold.StartAt.Value.AddDays(4), out dates, out _) && dates.Count == 3 &&
            dates[1].StartAt == new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero), "fall fold chooses first instant exactly once");
        Check(NotificationRecurrence.TryExpand(daily with { RecurrenceRule = "FREQ=DAILY" }, Epoch.AddYears(3), Epoch.AddYears(3).AddMinutes(10), out dates, out _) && dates.Count == 1,
            "long offline interval expands only relevant occurrence");
        Check(decisions.Evaluate(new[] { daily }, Epoch.AddDays(1), true).Single(x => x.Key.Kind == NotificationKind.MorningBriefing).Details.Contains(daily.Title),
            "daily briefing includes today recurring occurrence");
        Check(decisions.Evaluate(new[] { daily }, Epoch).Single().Key == new NotificationDecisionService(TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul")).Evaluate(new[] { daily }, Epoch).Single().Key,
            "display zone change does not change UTC occurrence identity");
    }

    private static async Task DeliveryAsync(string path)
    {
        var provider = new LocalProvider(path); var item = Event(); await provider.CreateAsync(item);
        DateTimeOffset now = Epoch; bool suppressed = true;
        var ui = new Presenter { Accept = false };
        await using var service = new LocalNotificationService(provider, provider, ui, () => suppressed, TimeZoneInfo.Utc, () => now);
        await service.CheckNowAsync();
        Check(Scalar(path, "SELECT COUNT(*) FROM notification_delivery") == 0, "suppression does not consume or queue delivery");
        suppressed = false; await service.CheckNowAsync();
        Check(Scalar(path, "SELECT COUNT(*) FROM notification_log WHERE kind='startreminder'") == 0 && ui.Count == 1, "declined display stays pending without receipt");
        ui.Throw = true; bool failed = false;
        try { await service.CheckNowAsync(); } catch (IOException) { failed = true; }
        Check(failed && Scalar(path, "SELECT COUNT(*) FROM notification_delivery WHERE state='pending' AND lease_token IS NOT NULL") == 0, "presenter exception releases lease for retry");
        ui.Throw = false; ui.Accept = true;
        await service.CheckNowAsync(); int count = ui.Count; await service.CheckNowAsync();
        Check(ui.Count == count && Scalar(path, "SELECT COUNT(*) FROM notification_log WHERE kind='startreminder'") == 1, "receipt is written after successful display and deduplicates subsequent scan");
        var secondUi = new Presenter();
        await using var reopened = new LocalNotificationService(new LocalProvider(path), new LocalProvider(path), secondUi, () => false, TimeZoneInfo.Utc, () => now);
        await reopened.CheckNowAsync(); Check(secondUi.Count == 0, "successful delivery is not replayed by a fresh service");

        var other = Event() with { Title = "동시 검사" }; await provider.CreateAsync(other);
        var blocking = new Presenter { Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Continue = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var first = new LocalNotificationService(provider, provider, blocking, () => false, TimeZoneInfo.Utc, () => now);
        Task running = first.CheckNowAsync(); await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await reopened.CheckNowAsync(); Check(secondUi.Count == 0, "independent service cannot display an actively leased notification");
        blocking.Continue.SetResult(); await running;
        await Task.WhenAll(service.CheckNowAsync(), service.CheckNowAsync()); Check(ui.Count == count, "same-service concurrent checks remain serialized and deduplicated");

        var stale = Event() with { Title = "변경된 대기" }; await provider.CreateAsync(stale); await provider.EnqueueAsync(new[] { Candidate(stale) });
        await provider.UpdateAsync(stale with { StartAt = stale.StartAt!.Value.AddDays(1), EndAt = stale.EndAt!.Value.AddDays(1), RemindAt = Epoch.AddDays(1) });
        await service.CheckNowAsync(); Check(ui.Count == count, "changed schedule invalidates old pending notification");
        var deleted = Event(); await provider.CreateAsync(deleted); await provider.EnqueueAsync(new[] { Candidate(deleted) }); await provider.DeleteAsync(deleted.Id);
        await service.CheckNowAsync(); Check(ui.Count == count, "deleted item invalidates pending notification");
        var expired = Event() with { StartAt = Epoch.AddMinutes(-30), EndAt = Epoch.AddMinutes(-1), RemindAt = Epoch.AddMinutes(-40) };
        await provider.CreateAsync(expired); await service.CheckNowAsync(); Check(ui.Count == count, "ended missed event is omitted");

        // Change suppression after the initial scan but before presentation using the store boundary.
        var edge = Event(); await provider.CreateAsync(edge);
        var fault = new FaultStore(provider) { Claimed = () => suppressed = true };
        await using var edgeService = new LocalNotificationService(provider, fault, ui, () => suppressed, TimeZoneInfo.Utc, () => now);
        await edgeService.CheckNowAsync(); Check(ui.Count == count, "suppression switched after claim prevents presentation");
        suppressed = false; fault.Claimed = null; await edgeService.CheckNowAsync(); Check(ui.Count == count + 1, "clearing suppression retries unconsumed batch");
        now = Epoch.AddDays(1); await service.CheckNowAsync();
        Check(ui.Items.Any(x => x.Key.Kind == NotificationKind.MorningBriefing), "running across local midnight evaluates next daily briefing");

        var noReceipt = Event(now) with { Title = "표시 후 기록 실패" }; await provider.CreateAsync(noReceipt);
        var receiptFault = new FaultStore(provider) { FailReceipt = true }; var receiptUi = new Presenter();
        await using var receiptService = new LocalNotificationService(provider, receiptFault, receiptUi, () => false, TimeZoneInfo.Utc, () => now);
        failed = false; try { await receiptService.CheckNowAsync(); } catch (IOException) { failed = true; }
        Check(failed && receiptUi.Count == 1 && Scalar(path, "SELECT COUNT(*) FROM notification_delivery WHERE state='pending' AND lease_token IS NOT NULL") == 0,
            "displayed-but-unacknowledged failure keeps retryable pending state");
        receiptFault.FailReceipt = false; await receiptService.CheckNowAsync();
        Check(receiptUi.Count == 2, "acknowledgement failure favors retry over silent loss");
    }

    private static async Task SnoozeAsync(string path)
    {
        var provider = new LocalProvider(path); DateTimeOffset now = Epoch; var item = Event(); await provider.CreateAsync(item);
        var ui = new Presenter(); var store = new FaultStore(provider);
        await using var service = new LocalNotificationService(provider, store, ui, () => false, TimeZoneInfo.Utc, () => now);
        await service.CheckNowAsync(); var candidate = ui.Items.Single(x => x.Key.ItemId == item.Id);
        store.FailSnooze = true; Check(await service.SnoozeAsync(candidate) is not null, "snooze storage failure returns a retryable error");
        store.FailSnooze = false;
        Execute(path, "CREATE TRIGGER t18_fail_snooze BEFORE INSERT ON notification_delivery BEGIN SELECT RAISE(ABORT,'T18 injected insert failure'); END;");
        Check(await service.SnoozeAsync(candidate) is not null && Scalar(path, "SELECT SUM(snoozed) FROM notification_delivery") == 0,
            "failed snooze insert rolls back original row so retry remains possible");
        Execute(path, "DROP TRIGGER t18_fail_snooze;");
        Check(await service.SnoozeAsync(candidate) is null, "ten-minute snooze saves durably");
        Check(await service.SnoozeAsync(candidate) is not null, "double snooze cannot schedule two alarms");
        Check((await provider.GetAsync(item.Id))!.StartAt == item.StartAt && Scalar(path, "SELECT COUNT(*) FROM notification_delivery WHERE state='pending'") == 1,
            "snooze creates new reminder timestamp without moving original event");
        int count = ui.Count; now = now.AddMinutes(9); await service.CheckNowAsync(); Check(ui.Count == count, "snooze does not fire before due time");
        now = now.AddMinutes(1); var restored = new Presenter();
        await using var restart = new LocalNotificationService(new LocalProvider(path), new LocalProvider(path), restored, () => false, TimeZoneInfo.Utc, () => now);
        await restart.CheckNowAsync(); var next = restored.Items.Single(x => x.Key.ItemId == item.Id);
        Check(next.Key.ScheduledForUtc == Epoch.AddMinutes(10) && next.OriginalScheduledForUtc == Epoch, "snooze survives service restart with original occurrence preserved");
        await restart.CheckNowAsync(); Check(restored.Count == 1, "snoozed occurrence displays only once");
        now = Epoch.AddMinutes(65); Check(await restart.SnoozeAsync(next) is not null, "snooze past event end is rejected");

        now = Epoch; var todo = new WorkItem { Type = WorkItemType.Todo, Title = "T18 기한 지난 Todo", DueAt = now.AddDays(-1), RemindAt = now.AddDays(-1).AddMinutes(-10) };
        await provider.CreateAsync(todo); await service.CheckNowAsync(); var todoCandidate = ui.Items.Single(x => x.Key.ItemId == todo.Id);
        Check(await service.SnoozeAsync(todoCandidate) is null, "overdue enabled Todo can be snoozed");
        await provider.UpdateAsync(todo with { Status = WorkItemStatus.Done }); now = Epoch.AddMinutes(10);
        count = ui.Count; await service.CheckNowAsync(); Check(ui.Count == count, "completed Todo cancels pending snooze");
        await provider.UpdateAsync(todo with { Status = WorkItemStatus.Pending }); Check(await service.SnoozeAsync(todoCandidate) is not null, "disabled Todo rejects stale snooze action");
    }

    private static async Task MigrationAsync(string path)
    {
        var provider = new LocalProvider(path); var item = Event(); await provider.CreateAsync(item);
        await provider.RecordNotificationsAsync(new[] { Candidate(item).Key });
        Execute(path, "DROP TABLE notification_delivery; PRAGMA user_version=2; CREATE INDEX ix_notification_delivery_due ON work_items(title);");
        bool failed = false; try { await new LocalProvider(path).InitializeAsync(); } catch (SqliteException) { failed = true; }
        Check(failed && Scalar(path, "PRAGMA user_version") == 2 && Scalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name='notification_delivery'") == 0 &&
            Scalar(path, "SELECT COUNT(*) FROM notification_log") == 1, "v2 migration failure atomically preserves records and version");
        Execute(path, "DROP INDEX ix_notification_delivery_due;"); provider = new LocalProvider(path); await provider.InitializeAsync();
        await provider.EnqueueAsync(new[] { Candidate(item) });
        Check(Scalar(path, "PRAGMA user_version") == 3 && (await provider.GetAsync(item.Id))!.Title == item.Title && (await provider.ClaimAsync(Epoch)).Items.Count == 0,
            "v2 to v3 preserves work items and legacy receipts without replay");
    }

    public static async Task SeedPendingAsync(string path)
    {
        RequireOwned(path); var provider = new LocalProvider(path); var item = Event() with { Id = ProcessId };
        await provider.CreateAsync(item); await provider.EnqueueAsync(new[] { Candidate(item) });
        var claim = await provider.ClaimAsync(Epoch); Check(claim.Items.Count == 1, "child exits with durable pending delivery and live lease");
    }
    private static async Task RestartAsync(string path)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("--t18-pending"); info.ArgumentList.Add(path);
        using var child = Process.Start(info)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(), error = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Check(child.ExitCode == 0, "pending delivery seed process exits: " + await error); Console.Write(await output);
        var ui = new Presenter(); var provider = new LocalProvider(path);
        await using var service = new LocalNotificationService(provider, provider, ui, () => false, TimeZoneInfo.Utc, () => Epoch.AddSeconds(31));
        await service.CheckNowAsync(); Check(ui.Items.Any(x => x.Key.ItemId == ProcessId), "new process recovers pending delivery after 30-second lease expires");
    }

    private static async Task UiAsync(CharacterWindow character, string path)
    {
        character.SetMode(DesktopAgent.Character.CompanionMode.Normal); character.Show();
        Check(!character.IsNotificationSuppressed, "WPF notification fixture begins unsuppressed");
        var provider = new LocalProvider(path); DateTimeOffset now = DateTimeOffset.UtcNow;
        var first = Event(now) with { Title = "T18 긴 한국어 합성 일정 — 저장 뒤 다시 알려주기 📌" };
        var second = Event(now) with { Title = "T18 함께 표시할 일정" };
        var ending = Event(now) with { Title = "T18 곧 끝나는 일정", StartAt = now.AddMinutes(1), EndAt = now.AddMinutes(5) };
        foreach (var item in new[] { first, second, ending }) await provider.CreateAsync(item);
        var ui = new CharacterNotificationPresenter(character);
        await using var service = new LocalNotificationService(provider, provider, ui, () => character.IsNotificationSuppressed || !character.IsVisible, TimeZoneInfo.Local, () => now);
        bool fail = true;
        ui.Snooze = x => fail ? Task.FromResult<string?>("다시 알림 저장 실패 · 다시 시도해 주세요.") : service.SnoozeAsync(x);
        await service.CheckNowAsync(); var bubble = Bubbles().Single(); bubble.UpdateLayout();
        Check(Text(bubble).Contains(first.Title) && Text(bubble).Contains(second.Title) && Buttons(bubble).Count(x => Equals(x.Content, "10분 뒤 다시 알림")) == 3,
            "actual WPF groups alarms and adds per-item snooze, excluding briefing");
        var snooze = Buttons(bubble).Single(x => x.Tag is NotificationKey key && key.ItemId == first.Id);
        Check(AutomationProperties.GetName(snooze).Contains(first.Title), "snooze accessibility name identifies its item");
        Check(!Buttons(bubble).Single(x => x.Tag is NotificationKey key && key.ItemId == ending.Id).IsEnabled, "UI disables snooze past event end with explanation");
        snooze.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Delay(70);
        Check(Text(bubble).Contains("다시 알림 저장 실패") && Text(bubble).Contains(first.Title) && snooze.IsEnabled, "failed snooze preserves row and restores retry action");
        SavePreview(bubble, "t18-notification-error.png"); fail = false;
        snooze.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => !Buttons(bubble).Any(x => x.Tag is NotificationKey key && key.ItemId == first.Id));
        Check(Text(bubble).Contains(second.Title), "successful snooze removes only chosen row after durable save");
        SavePreview(bubble, "t18-notification.png");
        Buttons(bubble).Single(x => Equals(x.Content, "닫기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!Bubbles().Any(), "actual WPF close dismisses current batch");
        await service.CheckNowAsync(); Check(!Bubbles().Any(), "dismissed delivered batch does not reappear");
        now = now.AddMinutes(10); await service.CheckNowAsync(); bubble = Bubbles().Single();
        Check(Text(bubble).Contains(first.Title) && !Text(bubble).Contains(second.Title), "due snooze reopens only the selected item");
        bubble.Close(); character.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
        try { Check(!await ui.PresentAsync(new NotificationBatch(now, new[] { Candidate(first, first.RemindAt) })), "actual presenter reports suppression as not delivered"); }
        finally { character.ToggleMode(DesktopAgent.Character.CompanionMode.Focus); }
        character.Hide();
        try { Check(!await ui.PresentAsync(new NotificationBatch(now, new[] { Candidate(first, first.RemindAt) })), "actual presenter reports hidden character as not delivered"); }
        finally { character.Show(); }
    }

    private sealed class Presenter : INotificationPresenter
    {
        public int Count; public bool Accept = true, Throw;
        public NotificationCandidate[] Items = Array.Empty<NotificationCandidate>();
        public TaskCompletionSource? Started, Continue;
        public async Task<bool> PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default)
        {
            Count++; Items = batch.Items.ToArray(); Started?.TrySetResult();
            if (Continue is not null) await Continue.Task.WaitAsync(cancellationToken);
            if (Throw) throw new IOException("T18 injected presentation failure");
            return Accept;
        }
    }
    private sealed class FaultStore(LocalProvider provider) : INotificationDeliveryStore
    {
        public bool FailSnooze, FailReceipt; public Action? Claimed;
        public Task EnqueueAsync(IEnumerable<NotificationCandidate> items, CancellationToken ct = default) => provider.EnqueueAsync(items, ct);
        public async Task<NotificationClaim> ClaimAsync(DateTimeOffset now, CancellationToken ct = default) { var claim = await provider.ClaimAsync(now, ct); Claimed?.Invoke(); return claim; }
        public Task FinishAsync(NotificationClaim claim, IEnumerable<NotificationKey> keys, bool delivered, CancellationToken ct = default) =>
            FailReceipt && delivered && keys.Any(x => x.Kind == NotificationKind.StartReminder)
                ? Task.FromException(new IOException("T18 injected receipt failure")) : provider.FinishAsync(claim, keys, delivered, ct);
        public Task ReleaseAsync(NotificationClaim claim, CancellationToken ct = default) => provider.ReleaseAsync(claim, ct);
        public Task<bool> SnoozeAsync(NotificationCandidate original, NotificationCandidate next, CancellationToken ct = default) => FailSnooze ? Task.FromException<bool>(new IOException("T18 injected save failure")) : provider.SnoozeAsync(original, next, ct);
        public Task<IReadOnlyList<NotificationKey>> RecordNotificationsAsync(IEnumerable<NotificationKey> keys, CancellationToken ct = default) => provider.RecordNotificationsAsync(keys, ct);
    }
    private static async Task WakeupAsync(CharacterWindow character)
    {
        var app = (App)Application.Current;
        Check(app.WorkItems.DatabasePath.Contains("DesktopAgent-Merge-Smoke-", StringComparison.Ordinal), "resume fixture uses isolated App provider");
        var item = Event(DateTimeOffset.UtcNow) with { Title = "T18 합성 절전 복귀 신호" };
        var clockItem = Event(DateTimeOffset.UtcNow) with { Title = "T18 합성 시계 변경 신호" };
        await app.WorkItems.CreateAsync(item);
        try
        {
            typeof(App).GetMethod("OnPowerModeChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app,
                new object?[] { null, new PowerModeChangedEventArgs(PowerModes.Resume) });
            await WaitAsync(() => Bubbles().Any(x => Text(x).Contains(item.Title)));
            Check(Bubbles().Count() == 1, "App resume event immediately presents one grouped reminder");
            foreach (var bubble in Bubbles().ToArray()) bubble.Close();
            await app.WorkItems.CreateAsync(clockItem);
            typeof(App).GetMethod("OnNotificationTimeChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, new object?[] { null, EventArgs.Empty });
            await WaitAsync(() => Bubbles().Any(x => Text(x).Contains(clockItem.Title)));
            Check(!Text(Bubbles().Single()).Contains(item.Title), "clock-change event immediately refreshes without replaying delivered key");
            foreach (var bubble in Bubbles().ToArray()) bubble.Close();
        }
        finally { await app.WorkItems.DeleteAsync(item.Id); await app.WorkItems.DeleteAsync(clockItem.Id); }
    }
    private static IEnumerable<Window> Bubbles() => Application.Current.Windows.Cast<Window>().Where(x => x.Title == "Desktop Agent · 일정 알림");
    private static IEnumerable<Button> Buttons(DependencyObject root)
    { if (root is Button button) yield return button; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Buttons(VisualTreeHelper.GetChild(root, i))) yield return child; }
    private static string Text(DependencyObject root)
    { string result = root is TextBlock block ? block.Text : ""; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) result += Text(VisualTreeHelper.GetChild(root, i)); return result; }
    private static async Task WaitAsync(Func<bool> ready)
    { for (int i = 0; i < 100 && !ready(); i++) await Task.Delay(30); Check(ready(), "WPF async operation completes"); }
    private static void SavePreview(Window window, string name)
    {
        window.UpdateLayout(); var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32); image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".tools", name)); encoder.Save(stream);
    }
    private static long Scalar(string path, string sql)
    { using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar()); }
    private static void Execute(string path, string sql)
    { using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
    private static void RequireOwned(string path)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (Path.GetDirectoryName(root) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(root).StartsWith(Prefix, StringComparison.Ordinal) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateDirectories(root).Any() ||
            File.ReadAllText(Path.Combine(root, "ownership.txt")) != "T18 synthetic fixtures") throw new IOException("Refusing access outside owned T18 fixture.");
    }
    private static void Check(bool passed, string description)
    { if (!passed) throw new InvalidOperationException("FAIL T18: " + description); Console.WriteLine("PASS T18: " + description); }
}
