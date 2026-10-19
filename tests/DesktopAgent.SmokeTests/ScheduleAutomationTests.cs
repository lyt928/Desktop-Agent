using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.ScheduleAutomation;

internal static class ScheduleAutomationTests
{
    private static readonly DateTimeOffset Reference = new(2026, 10, 14, 13, 0, 0, TimeSpan.FromHours(9));
    private static readonly LocalRuleExtractor Extractor = new();

    private static void Check(bool value, string label)
    {
        if (!value) throw new Exception("Schedule: " + label);
        Console.WriteLine("PASS Schedule: " + label);
    }

    private static Task<EventExtractionResult> Extract(string text, DateTimeOffset? now = null,
        string timezone = "Asia/Seoul") => Extractor.ExtractAsync(new EventExtractionRequest(
            text, now ?? Reference, timezone, Guid.NewGuid().ToString("N")));

    private static EventExtractionResult Draft(string title = "합성 회의", DateOnly? date = null,
        TimeOnly? start = null, TimeOnly? end = null, string? source = null, bool allDay = false)
    {
        var day = date ?? new DateOnly(2026, 10, 14);
        if (allDay) start = end = null;
        if (!CalendarEventDraft.TryCreate(title, day, start, end, "Asia/Seoul",
                source ?? Guid.NewGuid().ToString("N"), out var draft, out var error))
            throw new InvalidOperationException("Invalid synthetic draft: " + error);
        return new EventExtractionResult(EventExtractionStatus.DraftReady, draft,
            Array.Empty<EventDraftField>(), "합성 초안입니다.");
    }

    public static async Task RunAsync()
    {
        await VerifyExtractionRulesAsync();

        var root = Path.Combine(Path.GetTempPath(), "DesktopAgent-T24-" + Guid.NewGuid());
        var provider = new LocalProvider(Path.Combine(root, "events.db"));
        await provider.InitializeAsync();
        var registration = new ScheduleRegistration(Draft(), provider);
        Check((await provider.ListAsync()).Count == 0, "draft does not write an event before confirmation");
        Check(!await registration.SaveAsync("합성", "날짜 아님", "15:00", "16:00", false), "invalid date input blocked");
        Check(!await registration.SaveAsync("합성", "2026-10-14", "16:00", "15:00", false), "reversed times blocked");
        Check(!await registration.SaveAsync("", "2026-10-14", "15:00", "16:00", false), "blank title blocked");
        Check(!await registration.SaveAsync("합성", "2026-02-30", "15:00", "16:00", false), "invalid review date blocked");
        registration.Cancel();
        Check(!await registration.SaveAsync("합성", "2026-10-14", "15:00", "16:00", false) &&
              (await provider.ListAsync()).Count == 0, "cancel never writes");

        var fault = new FaultProvider(provider);
        var failedDraft = Draft(source: Guid.NewGuid().ToString("N"));
        registration = new ScheduleRegistration(failedDraft, fault);
        fault.FailBefore = true;
        Check(!await registration.SaveAsync("편집한 합성 회의", "2026-10-14", "15:00", "16:00", false) &&
              !registration.Saved && (await provider.ListAsync()).Count == 0, "failed write never reports success");
        fault.FailBefore = false;
        fault.FailAfter = true;
        Check(!await registration.SaveAsync("무시할 변경", "", "", "", false), "ambiguous committed write remains unconfirmed");
        Check((await provider.ListAsync()).Count == 1, "ambiguous failure actually committed once");
        fault.FailAfter = false;
        Check(await registration.SaveAsync("무시할 변경", "", "", "", false) && registration.Saved &&
              (await provider.ListAsync()).Count == 1, "retry verifies frozen record without duplication");
        Check(await registration.SaveAsync("다른 내용", "", "", "", false) &&
              (await provider.ListAsync()).Count == 1, "repeated successful registration is idempotent");

        var stored = (await provider.GetAsync(registration.Id))!;
        Check(stored.Title == "편집한 합성 회의" && stored.Body is null && stored.Source == WorkItemSource.Chat &&
              stored.Status == WorkItemStatus.Confirmed, "only confirmed fields are stored; source text is not copied");
        Check(stored.StartAt == new DateTimeOffset(2026, 10, 14, 6, 0, 0, TimeSpan.Zero) &&
              stored.RemindAt == stored.StartAt!.Value.AddMinutes(-10), "Seoul instant and ten-minute reminder");
        var decisions = new NotificationDecisionService(TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul"));
        Check(decisions.Evaluate(new[] { stored }, stored.RemindAt!.Value).Any(x => x.ShouldDisplay) &&
              !decisions.Evaluate(new[] { stored }, stored.RemindAt.Value.AddSeconds(-1)).Any(),
            "existing notification contract consumes saved event");
        Check((await new LocalProvider(Path.Combine(root, "events.db")).GetAsync(stored.Id))?.Title == stored.Title,
            "new connection preserves saved event");

        var point = new ScheduleRegistration(Draft("점 일정", start: new TimeOnly(18, 0)), provider);
        Check(await point.SaveAsync("점 일정", "2026-10-14", "18:00", "", false), "end time may be omitted for a point event");
        var pointStored = (await provider.GetAsync(point.Id))!;
        Check(pointStored.EndAt is null && pointStored.RemindAt == pointStored.StartAt!.Value.AddMinutes(-10),
            "point event is stored with a start reminder");

        var allDay = new ScheduleRegistration(Draft("종일 일정", allDay: true), provider);
        Check(await allDay.SaveAsync("종일 일정", "2026-10-15", "", "", true), "all-day draft can be confirmed");
        var allDayStored = (await provider.GetAsync(allDay.Id))!;
        Check(allDayStored.AllDay && allDayStored.StartDate == new DateOnly(2026, 10, 15) &&
              allDayStored.EndDateExclusive == new DateOnly(2026, 10, 16) && allDayStored.StartAt is null &&
              allDayStored.RemindAt is null, "all-day event uses date-only storage");

        var collision = new ScheduleRegistration(failedDraft, provider);
        Check(!await collision.SaveAsync("다른 합성", "2026-10-14", "15:00", "16:00", false) &&
              (await provider.GetAsync(stored.Id))?.Title == stored.Title, "ID conflict cannot overwrite existing event");
        var gate = new FaultProvider(provider) { Hold = true };
        var concurrent = new ScheduleRegistration(Draft(), gate);
        var first = concurrent.SaveAsync("합성 동시", "2026-10-13", "15:00", "16:00", false);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!await concurrent.SaveAsync("합성 동시", "2026-10-13", "15:00", "16:00", false), "concurrent double click blocked");
        concurrent.Cancel();
        Check(!concurrent.Cancelled, "in-flight commit cannot be misreported as cancelled");
        gate.Release.SetResult();
        Check(await first, "in-flight commit completes");

        var menu = FeatureCatalog.Groups.SelectMany(g => g.Entries).Single(x => x.Id == "ScheduleAutomation");
        Check(menu.CanOpen, "schedule menu connected");
        menu.Open!();
        var chat = Application.Current.Windows.OfType<ChatWindow>().Single();
        await chat.Ready;
        chat.Input.Text = "2026-10-14 3시 30분 팀 회의";
        await chat.SendMessageAsync();
        chat.UpdateLayout();
        Check(chat.CurrentDraft?.Summary == "팀 회의" && chat.CurrentDraft.Date == new DateOnly(2026, 10, 14) &&
              chat.CurrentDraft.StartTime == new TimeOnly(15, 30) && chat.Input.Text.Length == 0,
            "WPF send creates a local draft and clears the submitted input");
        Buttons(chat).Single(b => Equals(b.Content, "수정")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var review = Application.Current.Windows.OfType<ScheduleReviewWindow>().Single();
        Check(review.StartInput.BorderBrush == DesktopAgent.Appearance.AppTheme.Brush("danger"),
            "confirmation card highlights an inferred meridiem");
        review.TitleInput.Text = "UI 합성 일정";
        review.DateInput.Text = "2026-10-14";
        review.StartInput.Text = "10:00";
        review.EndInput.Text = "10:30";
        review.AllDayInput.IsChecked = false;
        review.UpdateLayout();
        var preview = Environment.GetEnvironmentVariable("DESKTOP_AGENT_SCHEDULE_PREVIEW");
        if (preview is not null)
        {
            var bmp = new RenderTargetBitmap((int)review.ActualWidth, (int)review.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(review);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(preview); png.Save(stream);
        }
        Check(await ((App)Application.Current).WorkItems.GetAsync(review.Registration.Id) is null,
            "WPF edit remains pending until explicit registration");
        await review.SaveAsync();
        Check(review.Registration.Saved && (await ((App)Application.Current).WorkItems.GetAsync(review.Registration.Id))?.Title == "UI 합성 일정",
            "WPF approval saves edited event");
        var eventId = review.Registration.Id;
        review.Close();
        await chat.ClearAsync();
        Check(await ((App)Application.Current).WorkItems.GetAsync(eventId) is not null,
            "deleting chat history preserves confirmed calendar event");

        chat.Input.Text = "팀 회의";
        await chat.SendMessageAsync();
        chat.UpdateLayout();
        Check(chat.CurrentDraft is null && chat.CurrentExtraction?.Status == EventExtractionStatus.NotFound,
            "unrecognized phrase has no draft");
        var manual = Buttons(chat).Single(b => Equals(b.Content, "캘린더에서 직접 입력"));
        Check(manual.Visibility == Visibility.Visible && manual.IsEnabled, "unrecognized phrase offers manual calendar entry");
        manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var calendar = Application.Current.Windows.OfType<CalendarWindow>().Single();
        Check(calendar.IsVisible, "manual entry opens the calendar screen");
        calendar.Close();
        chat.Close();
        await ((App)Application.Current).WorkItems.DeleteAsync(eventId);
        await provider.DeleteAsync(point.Id);
        await provider.DeleteAsync(allDay.Id);
        await provider.DeleteAsync(concurrent.Id);
    }

    private static async Task VerifyExtractionRulesAsync()
    {
        var result = await Extract("내일에 오후 3시 팀 회의 등록해줘");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 15) && result.Draft.StartTime == new TimeOnly(15, 0) &&
              result.Draft.Summary == "팀 회의", "relative date, PM time, particles, and request cleanup");

        result = await Extract("2026-10-20 15:00 팀 회의");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 20) && result.Draft.StartTime == new TimeOnly(15, 0) &&
              !result.UncertainFields.Contains(EventDraftField.Meridiem), "ISO date and 24-hour clock");
        result = await Extract("2026-10-14 3시 30분 팀 회의");
        Check(result.Draft?.Summary == "팀 회의" && result.Draft.StartTime == new TimeOnly(15, 30),
            "combined date and Korean time in the chat example");

        result = await Extract("3일 뒤 09:00 병원");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 17) && result.Draft.StartTime == new TimeOnly(9, 0) &&
              !result.UncertainFields.Contains(EventDraftField.Meridiem), "relative day wins over day-of-month and padded clock is certain");

        result = await Extract("다음 주 화요일 오후 3시 팀 회의");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 20), "next week uses Monday-based week");
        result = await Extract("화요일 오후 3시 팀 회의");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 20) && result.UncertainFields.Contains(EventDraftField.Date),
            "weekday alone chooses the nearest future weekday and marks it uncertain");
        result = await Extract("수요일 오후 3시 팀 회의");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 21), "weekday matching today means the next week");
        result = await Extract("이번 주 화요일 오후 3시 팀 회의");
        Check(result.Status == EventExtractionStatus.DateAlreadyPassed && result.Draft is null,
            "past weekday in this week is not silently moved");

        result = await Extract("10월 10일 오후 3시 예산 회의");
        Check(result.Draft?.Date == new DateOnly(2027, 10, 10) && result.UncertainFields.Contains(EventDraftField.Date),
            "past month-day moves to next year with warning");
        result = await Extract("2026-02-30 오후 3시 회의");
        Check(result.Status == EventExtractionStatus.InvalidDate && result.Draft is null,
            "impossible explicit date stops without falling back to day-of-month");
        result = await Extract("2월 30일 오후 3시 회의");
        Check(result.Status == EventExtractionStatus.InvalidDate && result.Draft is null,
            "impossible month-day stops without falling back to day number");

        result = await Extract("오전 11시부터 1시까지 병원");
        Check(result.Draft?.StartTime == new TimeOnly(11, 0) && result.Draft.EndTime == new TimeOnly(13, 0),
            "range end inherits and advances meridiem");
        result = await Extract("2026-10-20 오후 3시부터 4시까지 치과");
        Check(result.Draft?.StartTime == new TimeOnly(15, 0) && result.Draft.EndTime == new TimeOnly(16, 0) &&
              result.Draft.Summary == "치과", "time range removes its connectors from title");
        result = await Extract("2026-10-20 오후 3시부터 2시까지 치과");
        Check(result.Draft?.EndTime is null && result.UncertainFields.Contains(EventDraftField.EndTime),
            "invalid earlier range end is left blank and marked uncertain");

        result = await Extract("2026-10-20 3시 치과");
        Check(result.Draft?.StartTime == new TimeOnly(15, 0) && result.UncertainFields.Contains(EventDraftField.Meridiem),
            "bare one-to-six hour is inferred as PM and marked uncertain");
        result = await Extract("3시 팀 회의", new DateTimeOffset(2026, 10, 14, 16, 0, 0, TimeSpan.FromHours(9)));
        Check(result.Draft?.Date == new DateOnly(2026, 10, 15) && result.UncertainFields.Contains(EventDraftField.Date),
            "time-only input moves to tomorrow when the inferred time has passed");
        result = await Extract("3시간 회의");
        Check(result.Status == EventExtractionStatus.NotFound && result.Draft is null,
            "duration expression is not treated as a time");
        result = await Extract("2026-10-20 3시간 회의");
        Check(result.Draft?.AllDay == true, "duration is ignored so a date-only request stays all-day");
        result = await Extract("10월 20일 팀 회의");
        Check(result.Draft?.AllDay == true && result.UncertainFields.Contains(EventDraftField.Time),
            "date without time creates an all-day draft");
        result = await Extract("매주 금요일 오전 9시 팀 회의");
        Check(result.Draft?.Date == new DateOnly(2026, 10, 16) &&
              result.UncertainFields.Contains(EventDraftField.Recurrence) && result.Guidance.Contains("첫 회차만"),
            "repetition is removed and only first occurrence is proposed");
        result = await Extract("내일 오후 3시 등록해줘");
        Check(result.Draft?.Summary == "새 일정" && result.UncertainFields.Contains(EventDraftField.Title),
            "empty title receives an uncertain placeholder");
        result = await Extract("팀 회의");
        Check(result.Status == EventExtractionStatus.NotFound && result.Guidance.Contains(LocalRuleExtractor.ExampleText),
            "unrecognized text gives an example and no candidate");
        result = await Extract("내일 오후 3시 팀 회의", timezone: "Invalid/Zone");
        Check(result.Status == EventExtractionStatus.InvalidTimeZone && result.Draft is null,
            "unknown time zone fails closed");
    }

    private static IEnumerable<Button> Buttons(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is Button button) yield return button;
            foreach (var nested in Buttons(child)) yield return nested;
        }
    }

    private sealed class FaultProvider(IWorkItemProvider inner) : IWorkItemProvider
    {
        public bool FailBefore, FailAfter, Hold;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeAsync(CancellationToken cancellationToken = default) => inner.InitializeAsync(cancellationToken);
        public Task<IReadOnlyList<WorkItem>> ListAsync(WorkItemQuery? query = null, CancellationToken cancellationToken = default) => inner.ListAsync(query, cancellationToken);
        public Task<WorkItem?> GetAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetAsync(id, cancellationToken);
        public Task<bool> UpdateAsync(WorkItem item, CancellationToken cancellationToken = default) => inner.UpdateAsync(item, cancellationToken);
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, cancellationToken);
        public async Task CreateAsync(WorkItem item, CancellationToken cancellationToken = default)
        {
            if (FailBefore) throw new IOException("synthetic before commit");
            if (Hold) { Entered.TrySetResult(); await Release.Task; }
            await inner.CreateAsync(item, cancellationToken);
            if (FailAfter) throw new IOException("synthetic after commit");
        }
    }
}
