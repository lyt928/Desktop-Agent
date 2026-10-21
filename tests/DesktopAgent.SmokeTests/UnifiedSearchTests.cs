using System;
using System.Linq;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.Search;

internal static class UnifiedSearchTests
{
    public static void Run()
    {
        var notice = new AnnouncementSource("이지 중국어", "사진", "워크북 3장 제출",
            "10월 27일에 워크북 사진을 제출해 주세요.", new DateOnly(2026, 10, 20), null);
        var todo = new WorkItem { Type = WorkItemType.Todo, Title = "중간과제",
            Body = AnnouncementImport.WriteSource(notice), DueDate = new DateOnly(2026, 10, 27) };
        var cancelled = new WorkItem { Type = WorkItemType.Todo, Title = "폐기한 과제",
            Status = WorkItemStatus.Cancelled, DueDate = new DateOnly(2026, 10, 28) };
        var shelf = new ShelfEntry(Guid.NewGuid(), "링크", "https://example.com/workbook", DateTimeOffset.UtcNow);
        var items = new[] { todo, todo, cancelled };

        var original = UnifiedSearchIndex.Find("사진을 제출", items, new[] { shelf });
        Check(original.Count == 1 && original[0].WorkItem?.Id == todo.Id && original[0].HasAnnouncementSource,
            "original notice is searchable and calendar-linked Todo appears once");
        Check(UnifiedSearchIndex.Find("폐기한", items, new[] { shelf }).Count == 0,
            "cancelled Todos are omitted");
        Check(UnifiedSearchIndex.Find("example.com", items, new[] { shelf }).Single().ShelfEntry?.Id == shelf.Id,
            "saved clipboard text is searchable without reading the live clipboard");
        Check(UnifiedSearchIndex.CalendarDate(todo) == new DateOnly(2026, 10, 27),
            "dated Todo opens its deadline in calendar");
        Check(UnifiedSearchIndex.Find(" ", items, new[] { shelf }).Count == 0,
            "blank query does not expose all saved content");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Unified search: " + message);
        Console.WriteLine("PASS Unified search: " + message);
    }
}
