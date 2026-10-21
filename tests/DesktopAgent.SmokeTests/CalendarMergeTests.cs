using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Notifications;
using Microsoft.Data.Sqlite;
using Forms = System.Windows.Forms;

internal static class CalendarMergeTests
{
    public static async Task RunAsync(CharacterWindow character)
    {
        var app = (App)Application.Current;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var item = new WorkItem { Type = WorkItemType.Event, Title = "격리 병합 일정", AllDay = true,
            StartDate = today, EndDateExclusive = today.AddDays(1), Status = WorkItemStatus.Confirmed };
        var todo = new WorkItem { Type = WorkItemType.Todo, Title = "격리 할 일", DueDate = today,
            Status = WorkItemStatus.Pending };
        await app.WorkItems.CreateAsync(item);
        await app.WorkItems.CreateAsync(todo);
        Check(app.WorkItems.DatabasePath.Contains("DesktopAgent-Merge-Smoke-"), "app calendar and startup notifications use injected isolated database");
        var work = Forms.Screen.PrimaryScreen!.WorkingArea;
        var center = new System.Drawing.Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
        var radial = await MenuTests.OpenFeatureAsync("Calendar");
        var calendar = Application.Current.Windows.OfType<CalendarWindow>().Single();
        await WaitAsync(() => !Busy(calendar));
        Check(calendar.IsVisible && !radial.IsVisible && Text(calendar).Contains(item.Title), "current menu opens calendar and reads isolated event");
        Check(Text(calendar).Contains(todo.Title) && Text(calendar).Contains("시간 미정"), "calendar shows linked date-only Todo on its due day");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (var mode in new[] { "weekButton", "monthButton", "dayButton" })
        {
            ((Button)typeof(CalendarWindow).GetField(mode, flags)!.GetValue(calendar)!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitAsync(() => !Busy(calendar));
            Check(Text(calendar).Contains(item.Title), "calendar view loads event: " + mode);
            Check(Text(calendar).Contains(todo.Title), "calendar view loads Todo: " + mode);
            if (mode is "weekButton" or "monthButton")
            {
                var first = (DateOnly)typeof(CalendarWindow).GetMethod("GetRangeStart", flags)!.Invoke(calendar, null)!;
                Check(first.DayOfWeek == DayOfWeek.Sunday, "calendar week begins on Sunday: " + mode);
            }
        }
        SavePreview(calendar, "jiheon-calendar.png");
        calendar.Close();
        var linear = await MenuTests.OpenFeatureAsync("Calendar");
        calendar = Application.Current.Windows.OfType<CalendarWindow>().Single();
        await WaitAsync(() => !Busy(calendar));
        Check(calendar.IsVisible && !linear.IsVisible, "current menu reopens merged calendar");
        var tray = typeof(App).GetField("tray", flags)!.GetValue(app)!;
        var menu = (Forms.ContextMenuStrip)tray.GetType().GetField("menu", flags)!.GetValue(tray)!;
        ((Forms.ToolStripMenuItem)menu.Items["Category_Schedule"]!).DropDownItems["Feature_Calendar"]!.PerformClick();
        Check(Application.Current.Windows.OfType<CalendarWindow>().Count() == 1, "tray reuses existing calendar");
        calendar.Close();
        await app.WorkItems.DeleteAsync(item.Id);
        await app.WorkItems.DeleteAsync(todo.Id);
        await CheckNotificationsAsync(character);
    }

    private static async Task CheckNotificationsAsync(CharacterWindow character)
    {
        var root = Path.Combine(Path.GetTempPath(), "DesktopAgent-Alarm-Merge-" + Guid.NewGuid());
        var database = Path.Combine(root, "events.db");
        var provider = new LocalProvider(database);
        var now = DateTimeOffset.UtcNow;
        var item = new WorkItem { Type = WorkItemType.Event, Title = "격리 알림 일정", Status = WorkItemStatus.Confirmed,
            StartAt = now.AddMinutes(5), EndAt = now.AddMinutes(30), RemindAt = now.AddMinutes(-1) };
        await provider.CreateAsync(item);
        // Construct a v1 fixture from the same work_items schema without touching a user database.
        using (var connection = new SqliteConnection("Data Source=" + database))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE notification_delivery; DROP TABLE notification_log; PRAGMA user_version=1;";
            command.ExecuteNonQuery();
        }
        provider = new LocalProvider(database);
        await provider.InitializeAsync();
        Check((await provider.GetAsync(item.Id))?.Title == item.Title, "v1 to v2 migration preserves existing work item");
        var presenter = new RecordingPresenter();
        var suppressed = true;
        await using (var service = new LocalNotificationService(provider, provider, presenter, () => Volatile.Read(ref suppressed)))
        {
            service.Start(); await Task.Delay(150);
            Check(presenter.Count == 0, "notification service defers while suppression is enabled");
            Volatile.Write(ref suppressed, false);
            service.RequestImmediateCheck();
            await WaitAsync(() => presenter.Count > 0);
            Check(presenter.Items.Any(x => x.Key.ItemId == item.Id), "immediate check presents due local event after suppression clears");
            var count = presenter.Count;
            service.RequestImmediateCheck(); await Task.Delay(150);
            Check(presenter.Count == count, "repeated check does not duplicate recorded notification");
        }
        var restarted = new LocalProvider(database);
        var key = new NotificationKey(item.Id, NotificationKind.StartReminder, item.RemindAt!.Value);
        Check((await restarted.RecordNotificationsAsync(new[] { key })).Count == 0, "notification key remains deduplicated after provider reopen");
        var batch = new NotificationBatch(now, new[] { new NotificationCandidate(key, item.Title, "테스트가 생성한 격리 알림") });
        var ui = new CharacterNotificationPresenter(character);
        await ui.PresentAsync(batch); await ui.PresentAsync(batch);
        var bubble = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "Desktop Agent · 일정 알림");
        Check(bubble.IsVisible && Text(bubble).Contains(item.Title), "WPF notification bubble displays isolated event");
        SavePreview(bubble, "jiheon-notification.png");
        FindButtons(bubble).Single(b => Equals(b.Content, "닫기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!bubble.IsVisible, "notification close button dismisses bubble");
        character.ToggleMode(DesktopAgent.Character.CompanionMode.Focus);
        try
        {
            await ui.PresentAsync(batch);
            Check(!Application.Current.Windows.Cast<Window>().Any(w => w.Title == "Desktop Agent · 일정 알림"), "focus mode blocks new notification bubble");
        }
        finally { character.ToggleMode(DesktopAgent.Character.CompanionMode.Focus); }
        SqliteConnection.ClearAllPools();
        Directory.Delete(root, true);
    }

    private sealed class RecordingPresenter : INotificationPresenter
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public NotificationCandidate[] Items = Array.Empty<NotificationCandidate>();
        public Task<bool> PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default)
        {
            Items = batch.Items.ToArray();
            Interlocked.Increment(ref count);
            return Task.FromResult(true);
        }
    }
    private static bool Busy(CalendarWindow window) => (bool)typeof(CalendarWindow).GetField("busy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    private static async Task WaitAsync(Func<bool> completed)
    {
        for (var n = 0; n < 100 && !completed(); n++) await Task.Delay(50);
        if (!completed()) throw new InvalidOperationException("Merged calendar/notification operation timed out");
    }
    private static string Text(DependencyObject root)
    {
        var text = root is TextBlock block ? block.Text : "";
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) text += Text(VisualTreeHelper.GetChild(root, i));
        return text;
    }
    private static System.Collections.Generic.IEnumerable<Button> FindButtons(DependencyObject root)
    {
        if (root is Button button) yield return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in FindButtons(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Click(Window window, string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void SavePreview(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".tools", name));
        encoder.Save(stream);
    }
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
