using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.Dashboard;

/// <summary>Timed values are ISO instants; all-day and date-only values are yyyy-MM-dd local dates.</summary>
public sealed record DashboardEvent(string Title, string? Start, string? End, string? Date, string? Location, bool Pending);
public sealed record DashboardTodo(string Id, string Title, string? DueAt, string? DueDate);
public sealed record DashboardHoliday(string Date, string Name, int Days);

public sealed record DashboardSnapshot(IReadOnlyList<DashboardEvent> Events, IReadOnlyList<DashboardTodo> Todos,
    int TodoCount, DashboardHoliday? Holiday, bool HolidayDataMissing, string? Error, IReadOnlyList<FocusItem> Focus);

/// <summary>Reads stored local data only. Nothing here calls an external service.</summary>
public static class DashboardData
{
    private const int EventLookaheadDays = 14, MaxEvents = 3, MaxTodos = 6;

    /// <summary>Rain comes from a current forecast only; a stale one is not ranked as today's weather.</summary>
    public static async Task<DashboardSnapshot> BuildAsync(IWorkItemProvider provider, DateTimeOffset now, RainStart? rain = null, CancellationToken token = default)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime);
        var (holiday, missing) = NextHoliday(today);
        try
        {
            var events = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Event }, token);
            var todos = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Todo, IncludeUnscheduled = true }, token);
            var openTodos = OpenTodos(todos).ToList();
            var upcoming = UpcomingEvents(events, now, today).ToList();
            var focus = DashboardPriority.Rank(openTodos, upcoming, rain, now, TimeZoneInfo.Local);
            return new DashboardSnapshot(upcoming.Take(MaxEvents).ToList(),
                openTodos.Take(MaxTodos).Select(ToTodo).ToList(), openTodos.Count, holiday, missing, null, focus);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return new DashboardSnapshot(Array.Empty<DashboardEvent>(), Array.Empty<DashboardTodo>(), 0, holiday, missing,
                "일정과 할 일을 불러오지 못했습니다.", Array.Empty<FocusItem>());
        }
    }

    internal static IEnumerable<DashboardEvent> UpcomingEvents(IEnumerable<WorkItem> items, DateTimeOffset now, DateOnly today)
    {
        var until = now.AddDays(EventLookaheadDays);
        var lastDay = today.AddDays(EventLookaheadDays);
        var found = new List<(DateTimeOffset Sort, DashboardEvent Event)>();
        foreach (var item in items.Where(i => i.Status != WorkItemStatus.Cancelled))
        {
            if (item.AllDay && item.StartDate is DateOnly start && item.EndDateExclusive is DateOnly end)
            {
                // Recurring all-day events are not expanded anywhere else in the app yet; show only the stored range.
                if (end > today && start <= lastDay)
                    found.Add((LocalMidnight(start), new DashboardEvent(item.Title, null, null,
                        (start < today ? today : start).ToString("yyyy-MM-dd"), item.Location, item.Status == WorkItemStatus.Pending)));
                continue;
            }
            if (item.StartAt is null) continue;
            if (!NotificationRecurrence.TryExpand(item, now.AddDays(-1), until, out var occurrences, out _))
                occurrences = new[] { item };
            foreach (var o in occurrences)
            {
                var startAt = o.StartAt!.Value;
                var endAt = o.EndAt ?? startAt;
                if (endAt < now || startAt > until) continue;
                if (o.EndAt is null && startAt < now) continue;
                found.Add((startAt, new DashboardEvent(o.Title, startAt.ToString("o"), o.EndAt?.ToString("o"), null,
                    o.Location, o.Status == WorkItemStatus.Pending)));
            }
        }
        return found.OrderBy(f => f.Sort).Select(f => f.Event);
    }

    internal static IEnumerable<WorkItem> OpenTodos(IEnumerable<WorkItem> items) => items
        .Where(i => i.Status is not (WorkItemStatus.Done or WorkItemStatus.Cancelled))
        .OrderBy(i => DashboardPriority.DueKey(i, TimeZoneInfo.Local)).ThenBy(i => i.CreatedAt);

    private static DashboardTodo ToTodo(WorkItem item) =>
        new(item.Id.ToString("D"), item.Title, item.DueAt?.ToString("o"), item.DueDate?.ToString("yyyy-MM-dd"));

    /// <summary>Holiday data covers only the years KoreanHolidayCalendar knows; beyond that we say so instead of guessing.</summary>
    internal static (DashboardHoliday? Holiday, bool Missing) NextHoliday(DateOnly today)
    {
        for (var day = today; day < today.AddDays(400); day = day.AddDays(1))
        {
            if (!KoreanHolidayCalendar.HasYear(day.Year)) return (null, true);
            if (KoreanHolidayCalendar.GetName(day) is string name)
                return (new DashboardHoliday(day.ToString("yyyy-MM-dd"), name, day.DayNumber - today.DayNumber), false);
        }
        return (null, false);
    }

    private static DateTimeOffset LocalMidnight(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
}
