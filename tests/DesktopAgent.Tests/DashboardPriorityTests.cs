using DesktopAgent.Common.Events;
using DesktopAgent.Features.Dashboard;
using Xunit;

namespace DesktopAgent.Tests;

// Now: Wednesday 2026-11-11 10:00 KST.
public class DashboardPriorityTests
{
    private static readonly TimeZoneInfo Kst = TimeZoneInfo.CreateCustomTimeZone("KST", TimeSpan.FromHours(9), "KST", "KST");
    private static readonly DateTimeOffset Now = At(11, 10);

    [Fact]
    public void Urgent_todos_then_soon_events_then_rain_then_other_todos_then_next_event()
    {
        int order = 0;
        WorkItem Todo(string title, DateOnly? date = null, DateTimeOffset? at = null) => new()
        { Type = WorkItemType.Todo, Title = title, DueDate = date, DueAt = at, CreatedAt = Now.AddDays(-30).AddMinutes(order++) };
        var todos = new[]
        {
            Todo("내일 마감", date: new(2026, 11, 12)),
            Todo("모레 마감", date: new(2026, 11, 13)),
            Todo("기한 없음"),
            Todo("오늘 먼저 등록", date: new(2026, 11, 11)),
            Todo("오늘 나중 등록", date: new(2026, 11, 11)),
            Todo("오늘 18시", at: At(11, 18)),
            Todo("오늘 9시 지남", at: At(11, 9)),
            Todo("어제 마감", date: new(2026, 11, 10)),
        };
        DashboardEvent Event(string title, int hour) => new(title, At(11, hour).ToString("o"), null, null, null, false);
        var events = new[] { Event("13시 회의(정확히 3시간 뒤)", 13), Event("14시 수업", 14), Event("15시 약속", 15) };
        var rain = new RainStart(At(11, 16), "비", 60);

        var ranked = DashboardPriority.Rank(todos, events, rain, Now, Kst).Select(f => $"{f.Reason}:{f.Title}");

        Assert.Equal(new[]
        {
            "overdue:어제 마감", "overdue:오늘 9시 지남", "due-today:오늘 18시",
            // Same due date: earlier registration first. A timed due beats a date-only due on the same day.
            "due-today:오늘 먼저 등록", "due-today:오늘 나중 등록", "due-tomorrow:내일 마감",
            "event-soon:13시 회의(정확히 3시간 뒤)", "rain:비",
            "todo:모레 마감", "todo:기한 없음",
            "event-next:14시 수업",
        }, ranked);
    }

    [Fact]
    public void Without_urgent_items_the_next_event_is_last_and_nothing_is_invented()
    {
        var ranked = DashboardPriority.Rank([], [new DashboardEvent("저녁 약속", At(11, 19).ToString("o"), null, null, null, false)], null, Now, Kst);
        Assert.Equal(new[] { "event-next:저녁 약속" }, ranked.Select(f => $"{f.Reason}:{f.Title}"));
    }

    private static DateTimeOffset At(int day, int hour) => new(2026, 11, day, hour, 0, 0, TimeSpan.FromHours(9));
}
