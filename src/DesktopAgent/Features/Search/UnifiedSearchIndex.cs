using System;
using System.Collections.Generic;
using System.Linq;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;

namespace DesktopAgent.Features.Search;

internal sealed record SearchHit(string Kind, string Title, string Detail, WorkItem? WorkItem = null,
    ShelfEntry? ShelfEntry = null, bool HasAnnouncementSource = false);

internal static class UnifiedSearchIndex
{
    internal static IReadOnlyList<SearchHit> Find(string? term, IEnumerable<WorkItem> workItems,
        IEnumerable<ShelfEntry> shelfEntries)
    {
        term = term?.Trim();
        if (string.IsNullOrEmpty(term)) return Array.Empty<SearchHit>();

        var hits = new List<SearchHit>();
        foreach (var item in workItems.Where(item => item.Type is WorkItemType.Event or WorkItemType.Todo &&
                     item.Status != WorkItemStatus.Cancelled).DistinctBy(item => item.Id))
        {
            var source = AnnouncementImport.ReadSource(item);
            string detail = item.Type == WorkItemType.Todo ? CalendarTodoBridge.Notes(item) ?? "" : item.Body ?? "";
            if (!Contains(item.Title, term) && !Contains(detail, term) &&
                !Contains(item.Location, term) &&
                !(source is not null && (Contains(source.Subject, term) || Contains(source.Format, term) ||
                    Contains(source.Requirements, term) || Contains(source.OriginalText, term)))) continue;
            hits.Add(new SearchHit(item.Type == WorkItemType.Event ? "일정" : "할 일", item.Title,
                detail, WorkItem: item, HasAnnouncementSource: source is not null));
        }

        foreach (var entry in shelfEntries.Where(entry => Contains(entry.Text, term)))
            hits.Add(new SearchHit("클립보드 · " + entry.Kind, Preview(entry.Text), entry.Text, ShelfEntry: entry));

        return hits.OrderByDescending(hit => hit.WorkItem?.UpdatedAt ?? hit.ShelfEntry?.SavedAt ?? DateTimeOffset.MinValue)
            .ToArray();
    }

    internal static DateOnly? CalendarDate(WorkItem item) => item.Type == WorkItemType.Todo
        ? item.DueDate ?? (item.DueAt is DateTimeOffset due ? DateOnly.FromDateTime(due.ToLocalTime().DateTime) :
            CalendarTodoBridge.StartDate(item))
        : item.StartDate ?? (item.StartAt is DateTimeOffset start
            ? DateOnly.FromDateTime(start.ToLocalTime().DateTime) : null);

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;

    private static string Preview(string value)
    {
        string firstLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return firstLine.Length > 90 ? firstLine[..90] + "…" : firstLine;
    }
}
