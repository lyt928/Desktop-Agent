using System;
using System.Collections.Generic;
using System.Linq;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Dashboard;

/// <summary>
/// Reason: overdue | due-today | due-tomorrow | event-soon | rain | todo | event-next.
/// At is an ISO instant (timed) and Date a yyyy-MM-dd local date (date-only due or all-day event).
/// </summary>
public sealed record FocusItem(string Reason, string Title, string? TodoId, string? At, string? Date, int? Pop);

/// <summary>Rule-based "most important now" order (user decision 2026-11-11), no AI involved.</summary>
public static class DashboardPriority
{
    public static readonly TimeSpan SoonWindow = TimeSpan.FromHours(3);

    /// <summary>
    /// Tiers: (1) overdue, D-day and D-1 todos, (2) events starting within 3 hours, (3) rain or snow later today,
    /// (4) other todos, undated last, (5) the next event. Within todo tiers: due first, then earlier registration.
    /// </summary>
    public static IReadOnlyList<FocusItem> Rank(IEnumerable<WorkItem> openTodos, IEnumerable<DashboardEvent> events,
        RainStart? rain, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var ordered = openTodos.OrderBy(t => DueKey(t, zone)).ThenBy(t => t.CreatedAt).ToList();
        var result = new List<FocusItem>();

        foreach (var todo in ordered)
        {
            if (DueDay(todo, zone) is not DateOnly due || due > today.AddDays(1)) continue;
            bool overdue = todo.DueAt is DateTimeOffset at ? at < now : due < today;
            result.Add(ToFocus(todo, overdue ? "overdue" : due == today ? "due-today" : "due-tomorrow"));
        }

        var eventList = events.ToList();
        var soon = eventList.Where(e => e.Start is not null && DateTimeOffset.Parse(e.Start) is var s && s >= now && s - now <= SoonWindow).ToList();
        result.AddRange(soon.Select(e => new FocusItem("event-soon", e.Title, null, e.Start, null, null)));

        if (rain is not null)
            result.Add(new FocusItem("rain", rain.Kind, null, rain.Time.ToString("o"), null, rain.Pop));

        foreach (var todo in ordered)
            if (DueDay(todo, zone) is not DateOnly due || due > today.AddDays(1)) result.Add(ToFocus(todo, "todo"));

        if (eventList.FirstOrDefault(e => !soon.Contains(e)) is { } next)
            result.Add(new FocusItem("event-next", next.Title, null, next.Start, next.Date, null));
        return result;
    }

    private static FocusItem ToFocus(WorkItem todo, string reason) =>
        new(reason, todo.Title, todo.Id.ToString("D"), todo.DueAt?.ToString("o"), todo.DueDate?.ToString("yyyy-MM-dd"), null);

    private static DateOnly? DueDay(WorkItem todo, TimeZoneInfo zone) =>
        todo.DueAt is DateTimeOffset at ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime) : todo.DueDate;

    /// <summary>A date-only due counts as the end of that day, so a timed due on the same day comes first.</summary>
    internal static DateTimeOffset DueKey(WorkItem todo, TimeZoneInfo zone)
    {
        if (todo.DueAt is DateTimeOffset at) return at;
        if (todo.DueDate is not DateOnly date) return DateTimeOffset.MaxValue;
        var local = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).AddTicks(-1);
    }
}
