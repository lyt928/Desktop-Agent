using System;
using System.Collections.Generic;
using System.Linq;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;

namespace DesktopAgent.Features.Planner;

/// <param name="SourceOnly">Matched only in the registered notice's original (과목 · 제출 형식 · 요구사항 · 원문).</param>
internal sealed record PlannerSearchHit(WorkItem Item, bool SourceOnly);

/// <summary>
/// Planner search (7-4c; the former UnifiedSearchIndex without clipboard entries). Same rules as before: events and
/// to-dos, cancelled ones left out, matched in title · memo · place or the notice original, newest change first.
/// </summary>
internal static class PlannerSearchIndex
{
    internal static IReadOnlyList<PlannerSearchHit> Find(string? term, IEnumerable<WorkItem> workItems)
    {
        term = term?.Trim();
        if (string.IsNullOrEmpty(term)) return Array.Empty<PlannerSearchHit>();

        var hits = new List<PlannerSearchHit>();
        foreach (var item in workItems.Where(item => item.Type is WorkItemType.Event or WorkItemType.Todo &&
                     item.Status != WorkItemStatus.Cancelled).DistinctBy(item => item.Id))
        {
            string detail = item.Type == WorkItemType.Todo ? CalendarTodoBridge.Notes(item) ?? "" : item.Body ?? "";
            bool own = Contains(item.Title, term) || Contains(detail, term) || Contains(item.Location, term);
            var source = own ? null : AnnouncementImport.ReadSource(item);
            bool inSource = source is not null && (Contains(source.Subject, term) || Contains(source.Format, term) ||
                Contains(source.Requirements, term) || Contains(source.OriginalText, term));
            if (!own && !inSource) continue;
            hits.Add(new PlannerSearchHit(item, SourceOnly: !own));
        }
        return hits.OrderByDescending(hit => hit.Item.UpdatedAt).ToArray();
    }

    /// <summary>The day the calendar shows the item on (to-dos: due day, else due time, else start).</summary>
    internal static DateOnly? CalendarDate(WorkItem item) => item.Type == WorkItemType.Todo
        ? item.DueDate ?? (item.DueAt is DateTimeOffset due ? DateOnly.FromDateTime(due.ToLocalTime().DateTime) :
            CalendarTodoBridge.StartDate(item))
        : item.StartDate ?? (item.StartAt is DateTimeOffset start
            ? DateOnly.FromDateTime(start.ToLocalTime().DateTime) : null);

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
}
