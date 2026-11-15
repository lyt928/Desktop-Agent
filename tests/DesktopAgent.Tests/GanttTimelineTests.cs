using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using Xunit;

namespace DesktopAgent.Tests;

// Timeline period rules (menu-redesign 7-1d): the range version keeps the month results and the same rules.
public class GanttTimelineTests
{
    private static readonly WorkItem[] Items =
    [
        new() { Type = WorkItemType.Event, Title = "종일 3일", AllDay = true, StartDate = new DateOnly(2026, 11, 3), EndDateExclusive = new DateOnly(2026, 11, 6) },
        new() { Type = WorkItemType.Todo, Title = "기한만", DueDate = new DateOnly(2026, 11, 18) },
        new() { Type = WorkItemType.Event, Title = "취소됨", AllDay = true, StartDate = new DateOnly(2026, 11, 10), EndDateExclusive = new DateOnly(2026, 11, 11), Status = WorkItemStatus.Cancelled },
        new() { Type = WorkItemType.Event, Title = "달을 넘김", AllDay = true, StartDate = new DateOnly(2026, 10, 28), EndDateExclusive = new DateOnly(2026, 11, 3) },
        new() { Type = WorkItemType.Event, Title = "다음 달", AllDay = true, StartDate = new DateOnly(2026, 12, 2), EndDateExclusive = new DateOnly(2026, 12, 3) },
    ];

    private static string[] Describe(IEnumerable<GanttPeriod> periods) =>
        periods.Select(p => $"{p.Item.Title} {p.Start:MM-dd}~{p.End:MM-dd}{(p.DeadlineOnly ? " 기한" : "")}").ToArray();

    [Fact]
    public void Month_equals_the_range_of_that_month()
    {
        var month = GanttTimeline.ForMonth(Items, 2026, 11);
        var range = GanttTimeline.ForRange(Items, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));

        Assert.Equal(Describe(month), Describe(range));
        // All-day end is exclusive, cancelled items are left out, periods crossing the month edge are kept unclipped.
        Assert.Equal(new[] { "달을 넘김 10-28~11-02", "종일 3일 11-03~11-05", "기한만 11-18~11-18 기한" }, Describe(month));
    }

    [Fact]
    public void Two_weeks_keep_only_what_touches_them()
    {
        var periods = GanttTimeline.ForRange(Items, new DateOnly(2026, 11, 15), new DateOnly(2026, 11, 28));
        Assert.Equal(new[] { "기한만 11-18~11-18 기한" }, Describe(periods));

        var edge = GanttTimeline.ForRange(Items, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 14));
        Assert.Contains("달을 넘김 10-28~11-02", Describe(edge));
    }
}
