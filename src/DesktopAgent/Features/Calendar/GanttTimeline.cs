using System;
using System.Collections.Generic;
using System.Linq;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Calendar;

internal sealed record GanttPeriod(WorkItem Item, DateOnly Start, DateOnly End, bool DeadlineOnly);

internal static class GanttTimeline
{
    internal static IReadOnlyList<GanttPeriod> ForMonth(IEnumerable<WorkItem> items, int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        return ForRange(items, first, first.AddMonths(1).AddDays(-1));
    }

    /// <summary>
    /// Periods that touch <paramref name="first"/>..<paramref name="last"/> (inclusive), same rules as a month
    /// (7-1d: the timeline also shows two weeks). Start and End are not clipped to the range.
    /// </summary>
    internal static IReadOnlyList<GanttPeriod> ForRange(IEnumerable<WorkItem> items, DateOnly first, DateOnly last)
    {
        var periods = new List<GanttPeriod>();
        foreach (var item in items.Where(item => item.Status != WorkItemStatus.Cancelled &&
                     item.Type is WorkItemType.Event or WorkItemType.Todo).DistinctBy(item => item.Id))
        {
            DateOnly? start;
            DateOnly? end;
            bool deadlineOnly = false;
            if (item.Type == WorkItemType.Todo)
            {
                start = CalendarTodoBridge.StartDate(item);
                end = item.DueDate ?? (item.DueAt is DateTimeOffset due ? LocalDate(due) : null);
                deadlineOnly = start is null;
                start ??= end;
                end ??= start;
            }
            else if (item.AllDay)
            {
                start = item.StartDate;
                end = item.EndDateExclusive?.AddDays(-1);
            }
            else
            {
                start = item.StartAt is DateTimeOffset instant ? LocalDate(instant) : null;
                end = item.EndAt is DateTimeOffset finish ? LocalDate(finish.AddTicks(-1)) : start;
            }
            if (start is null || end is null || end < start || end < first || start > last) continue;
            periods.Add(new GanttPeriod(item, start.Value, end.Value, deadlineOnly));
        }
        return periods.OrderBy(period => period.Start).ThenBy(period => period.End)
            .ThenBy(period => period.Item.Title, StringComparer.CurrentCulture).ToArray();
    }

    private static DateOnly LocalDate(DateTimeOffset value) => DateOnly.FromDateTime(value.ToLocalTime().DateTime);
}
