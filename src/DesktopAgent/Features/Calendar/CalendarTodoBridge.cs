using System;
using System.Globalization;
using System.Text.Json;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Campus;

namespace DesktopAgent.Features.Calendar;

internal sealed record CalendarTodoSource(DateOnly? StartDate, string? StartTime, string? Notes);

// A converted event remains one Todo record, so the calendar and checklist share its ID.
internal static class CalendarTodoBridge
{
    private const string Prefix = "calendar-todo:v1\n";

    internal static WorkItem ConvertEvent(WorkItem item)
    {
        if (item.Type != WorkItemType.Event) throw new ArgumentException("캘린더 일정만 할 일로 옮길 수 있어요.");
        DateOnly startDate;
        string? startTime;
        DateOnly dueDate;
        DateTimeOffset? dueAt = null;
        if (item.AllDay)
        {
            startDate = item.StartDate!.Value;
            dueDate = item.EndDateExclusive!.Value.AddDays(-1);
            startTime = null;
        }
        else
        {
            var localStart = TimeZoneInfo.ConvertTime(item.StartAt!.Value, TimeZoneInfo.Local);
            var localDue = TimeZoneInfo.ConvertTime(item.EndAt ?? item.StartAt.Value, TimeZoneInfo.Local);
            startDate = DateOnly.FromDateTime(localStart.DateTime);
            startTime = localStart.ToString("HH:mm", CultureInfo.InvariantCulture);
            dueDate = DateOnly.FromDateTime(localDue.DateTime);
            dueAt = (item.EndAt ?? item.StartAt)!.Value;
        }
        var source = new CalendarTodoSource(startDate, startTime, item.Body);
        return item with
        {
            Type = WorkItemType.Todo,
            Body = Prefix + JsonSerializer.Serialize(source),
            StartAt = item.RecurrenceRule is null ? null : item.StartAt ?? AtLocalMidnight(startDate),
            EndAt = null,
            AllDay = false,
            StartDate = null,
            EndDateExclusive = null,
            DueDate = dueAt is null ? dueDate : null,
            DueAt = dueAt,
            RemindAt = item.RemindAt,
            Status = item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled
                ? item.Status : item.RemindAt is null ? WorkItemStatus.Pending : WorkItemStatus.Confirmed,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    internal static DateOnly? StartDate(WorkItem item) => AnnouncementImport.ReadSource(item)?.StartDate ?? Read(item)?.StartDate;
    internal static string? StartTime(WorkItem item) => AnnouncementImport.ReadSource(item)?.StartTime ?? Read(item)?.StartTime;
    internal static string? Notes(WorkItem item) => AnnouncementImport.ReadSource(item)?.Requirements ?? Read(item)?.Notes ?? item.Body;

    internal static string? UpdateNotesAndStart(WorkItem item, DateOnly? startDate, string? startTime, string? notes)
    {
        if (AnnouncementImport.ReadSource(item) is { } campus)
            return AnnouncementImport.WriteSource(campus with { StartDate = startDate, StartTime = startTime, Requirements = notes ?? "" });
        if (Read(item) is not null || startDate is not null)
            return Prefix + JsonSerializer.Serialize(new CalendarTodoSource(startDate, startTime, notes));
        return notes;
    }

    private static CalendarTodoSource? Read(WorkItem item)
    {
        if (item.Type != WorkItemType.Todo || item.Body?.StartsWith(Prefix, StringComparison.Ordinal) != true) return null;
        try { return JsonSerializer.Deserialize<CalendarTodoSource>(item.Body[Prefix.Length..]); }
        catch (JsonException) { return null; }
    }

    private static DateTimeOffset AtLocalMidnight(DateOnly date)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.Local));
    }
}
