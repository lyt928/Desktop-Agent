using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Common.Notifications;

/// <summary>
/// Decides which work items are due for notification. This type has no WPF, timer, or storage dependency.
/// </summary>
public sealed class NotificationDecisionService
{
    private static readonly Guid DailyBriefingItemId = Guid.Empty;
    private readonly TimeZoneInfo timeZone;

    public NotificationDecisionService(TimeZoneInfo? timeZone = null) =>
        this.timeZone = timeZone ?? TimeZoneInfo.Local;

    public IReadOnlyList<NotificationCandidate> Evaluate(
        IReadOnlyList<WorkItem> items,
        DateTimeOffset now,
        bool includeMorningBriefing = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        DateTimeOffset nowUtc = now.ToUniversalTime();
        var candidates = new List<NotificationCandidate>();

        foreach (WorkItem item in items)
        {
            if (item.Status != WorkItemStatus.Confirmed)
                continue;

            if (item.Type == WorkItemType.Event && item.StartAt is DateTimeOffset startAt)
            {
                DateTimeOffset reminderAt = item.RemindAt ?? startAt.AddMinutes(-10);
                DateTimeOffset endAt = item.EndAt ?? startAt;
                if (reminderAt <= nowUtc && nowUtc < endAt)
                {
                    DateTimeOffset localStart = TimeZoneInfo.ConvertTime(startAt, timeZone);
                    string progress = nowUtc < startAt ? "시작 예정" : "진행 중";
                    candidates.Add(new NotificationCandidate(
                        new NotificationKey(item.Id, NotificationKind.StartReminder, reminderAt),
                        item.Title,
                        $"{localStart.ToString("M월 d일 HH:mm", CultureInfo.GetCultureInfo("ko-KR"))} · {progress}"));
                }
            }
            else if (item.Type == WorkItemType.Todo && item.DueAt is DateTimeOffset dueAt)
            {
                DateTimeOffset reminderAt = item.RemindAt ?? dueAt.AddMinutes(-10);
                if (reminderAt <= nowUtc)
                {
                    DateTimeOffset localDue = TimeZoneInfo.ConvertTime(dueAt, timeZone);
                    candidates.Add(new NotificationCandidate(
                        new NotificationKey(item.Id, NotificationKind.StartReminder, reminderAt),
                        item.Title,
                        $"기한 {localDue.ToString("M월 d일 HH:mm", CultureInfo.GetCultureInfo("ko-KR"))}"));
                }
            }
        }

        if (includeMorningBriefing)
        {
            NotificationCandidate? briefing = CreateMorningBriefing(items, nowUtc);
            if (briefing is not null)
                candidates.Add(briefing);
        }

        return candidates
            .OrderBy(candidate => candidate.Key.ScheduledForUtc)
            .ThenBy(candidate => candidate.Key.Kind)
            .ToArray();
    }

    private NotificationCandidate? CreateMorningBriefing(
        IReadOnlyList<WorkItem> items,
        DateTimeOffset nowUtc)
    {
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        DateOnly today = DateOnly.FromDateTime(localNow.DateTime);
        DateOnly tomorrow = today.AddDays(1);
        DateTimeOffset dayStartUtc = LocalMidnightUtc(today);
        DateTimeOffset nextDayStartUtc = LocalMidnightUtc(tomorrow);
        var lines = items
            .Where(item => item.Status == WorkItemStatus.Confirmed && IsIncludedInBriefing(item, today, dayStartUtc, nextDayStartUtc))
            .OrderBy(GetBriefingOrder)
            .ThenBy(item => item.Title, StringComparer.CurrentCulture)
            .Select(FormatBriefingLine)
            .ToArray();

        if (lines.Length == 0)
            return null;

        return new NotificationCandidate(
            new NotificationKey(DailyBriefingItemId, NotificationKind.MorningBriefing, dayStartUtc),
            "오늘 일정",
            string.Join(Environment.NewLine, lines));
    }

    private bool IsIncludedInBriefing(
        WorkItem item,
        DateOnly today,
        DateTimeOffset dayStartUtc,
        DateTimeOffset nextDayStartUtc)
    {
        if (item.Type == WorkItemType.Event)
        {
            if (item.AllDay && item.StartDate is DateOnly startDate && item.EndDateExclusive is DateOnly endDate)
                return startDate < today.AddDays(1) && endDate > today;

            if (item.StartAt is not DateTimeOffset startAt)
                return false;

            if (item.EndAt is not DateTimeOffset endAt)
                return startAt >= dayStartUtc && startAt < nextDayStartUtc;

            return startAt < nextDayStartUtc && endAt > dayStartUtc;
        }

        if (item.Type != WorkItemType.Todo)
            return false;
        if (item.DueAt is DateTimeOffset dueAt)
            return dueAt >= dayStartUtc && dueAt < nextDayStartUtc;
        if (item.DueDate is DateOnly dueDate)
            return dueDate == today;

        // Unscheduled todos are part of the daily briefing until completed or cancelled.
        return true;
    }

    private string FormatBriefingLine(WorkItem item)
    {
        if (item.Type == WorkItemType.Event)
        {
            if (item.AllDay)
                return $"종일 · {item.Title}";

            if (item.StartAt is DateTimeOffset startAt)
            {
                DateTimeOffset localStart = TimeZoneInfo.ConvertTime(startAt, timeZone);
                return $"{localStart.ToString("HH:mm", CultureInfo.GetCultureInfo("ko-KR"))} · {item.Title}";
            }
        }

        if (item.Type == WorkItemType.Todo)
        {
            if (item.DueAt is DateTimeOffset dueAt)
            {
                DateTimeOffset localDue = TimeZoneInfo.ConvertTime(dueAt, timeZone);
                return $"{localDue.ToString("HH:mm", CultureInfo.GetCultureInfo("ko-KR"))} 마감 · {item.Title}";
            }

            if (item.DueDate is DateOnly dueDate)
                return $"{dueDate.ToString("M월 d일", CultureInfo.GetCultureInfo("ko-KR"))} 마감 · {item.Title}";

            return $"할 일 · {item.Title}";
        }

        return item.Title;
    }

    private int GetBriefingOrder(WorkItem item)
    {
        if (item.Type == WorkItemType.Event && item.AllDay)
            return 0;
        if (item.StartAt is DateTimeOffset startAt)
            return TimeZoneInfo.ConvertTime(startAt, timeZone).Hour * 60 + TimeZoneInfo.ConvertTime(startAt, timeZone).Minute;
        if (item.DueAt is DateTimeOffset dueAt)
            return TimeZoneInfo.ConvertTime(dueAt, timeZone).Hour * 60 + TimeZoneInfo.ConvertTime(dueAt, timeZone).Minute;
        return 24 * 60;
    }

    private DateTimeOffset LocalMidnightUtc(DateOnly date)
    {
        DateTime local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        TimeSpan offset = timeZone.IsAmbiguousTime(local)
            ? timeZone.GetAmbiguousTimeOffsets(local).Max()
            : timeZone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
