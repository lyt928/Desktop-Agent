using System;
using System.Linq;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;

internal static class GanttTimelineTests
{
    public static void Run()
    {
        var source = new AnnouncementSource("이지 중국어", "사진", "워크북 제출", "원본",
            new DateOnly(2026, 10, 20), null);
        var assignment = new WorkItem { Type = WorkItemType.Todo, Title = "워크북",
            Body = AnnouncementImport.WriteSource(source), DueDate = new DateOnly(2026, 10, 27) };
        var deadline = new WorkItem { Type = WorkItemType.Todo, Title = "발표 준비",
            DueDate = new DateOnly(2026, 10, 21) };
        var eventItem = new WorkItem { Type = WorkItemType.Event, Title = "장기 프로젝트",
            AllDay = true, StartDate = new DateOnly(2026, 9, 29), EndDateExclusive = new DateOnly(2026, 10, 3) };
        var cancelled = new WorkItem { Type = WorkItemType.Event, Title = "취소된 일정",
            AllDay = true, StartDate = new DateOnly(2026, 10, 22), EndDateExclusive = new DateOnly(2026, 10, 23),
            Status = WorkItemStatus.Cancelled };

        var periods = GanttTimeline.ForMonth(new[] { assignment, assignment, deadline, eventItem, cancelled }, 2026, 10);
        Check(periods.Count == 3, "calendar item IDs are not duplicated and cancelled items are hidden");
        Check(periods.Single(period => period.Item.Id == assignment.Id) is
            { Start: var start, End: var end, DeadlineOnly: false } &&
            start == new DateOnly(2026, 10, 20) && end == new DateOnly(2026, 10, 27),
            "announcement period uses the same start and due dates as calendar");
        Check(periods.Single(period => period.Item.Id == deadline.Id).DeadlineOnly,
            "deadline without a start is a milestone");
        Check(periods.Single(period => period.Item.Id == eventItem.Id).End == new DateOnly(2026, 10, 2),
            "all-day exclusive end is displayed through the preceding day");
        Check(GanttTimeline.ForMonth(new[] { assignment }, 2026, 11).Count == 0,
            "other months do not show unrelated work");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Gantt: " + message);
        Console.WriteLine("PASS Gantt: " + message);
    }
}
