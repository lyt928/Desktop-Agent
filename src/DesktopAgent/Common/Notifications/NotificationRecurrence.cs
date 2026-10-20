using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Common.Notifications;

/// <summary>Deliberately limited RFC 5545 subset. Unsupported rules never degrade into one-shot alarms.</summary>
public static class NotificationRecurrence
{
    private static readonly string[] Days = { "MO", "TU", "WE", "TH", "FR", "SA", "SU" };

    public static bool TryExpand(WorkItem item, DateTimeOffset from, DateTimeOffset until,
        out IReadOnlyList<WorkItem> occurrences, out string? error)
    {
        occurrences = Array.Empty<WorkItem>(); error = null;
        if (string.IsNullOrWhiteSpace(item.RecurrenceRule)) { occurrences = new[] { item }; return true; }
        if (item.Type != WorkItemType.Event || item.AllDay || item.StartAt is null)
        { error = "반복 알림은 시각 있는 일정만 지원합니다."; return false; }
        try
        {
            string raw = item.RecurrenceRule.Trim().ToUpperInvariant();
            if (raw.StartsWith("RRULE:", StringComparison.Ordinal)) raw = raw[6..];
            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string field in raw.Split(';'))
            {
                string[] pair = field.Split('=');
                if (pair.Length != 2 || !parts.TryAdd(pair[0], pair[1])) throw new FormatException();
            }
            if (parts.Keys.Any(k => k is not ("FREQ" or "INTERVAL" or "BYDAY" or "COUNT" or "UNTIL")) ||
                !parts.TryGetValue("FREQ", out string? frequency) || frequency is not ("DAILY" or "WEEKLY"))
                throw new FormatException();
            int interval = parts.TryGetValue("INTERVAL", out var value) ? Positive(value) : 1;
            int? count = parts.TryGetValue("COUNT", out value) ? Positive(value) : null;
            DateTimeOffset? end = null;
            if (parts.TryGetValue("UNTIL", out value))
            {
                if (count is not null || !DateTimeOffset.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    throw new FormatException();
                end = parsed;
            }
            if (string.IsNullOrWhiteSpace(item.TimeZoneId)) throw new FormatException();
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(item.TimeZoneId);
            DateTime localStart = TimeZoneInfo.ConvertTime(item.StartAt.Value, zone).DateTime;
            DateOnly first = DateOnly.FromDateTime(localStart);
            int firstDay = MondayIndex(localStart.DayOfWeek);
            var weekdays = new HashSet<int> { firstDay };
            if (parts.TryGetValue("BYDAY", out value))
            {
                if (frequency != "WEEKLY") throw new FormatException();
                weekdays = value.Split(',').Select(day => Array.IndexOf(Days, day)).ToHashSet();
                if (weekdays.Contains(-1) || !weekdays.Contains(firstDay)) throw new FormatException();
            }
            DateOnly last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(until, zone).DateTime);
            DateOnly scan = first;
            // With no COUNT, earlier days cannot affect this bounded query. Keep a margin for zone transitions.
            if (count is null)
            {
                DateOnly lower = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
                if (lower.DayNumber > first.DayNumber + 2) scan = lower.AddDays(-2);
            }
            int emitted = 0;
            var result = new List<WorkItem>();
            TimeSpan duration = (item.EndAt ?? item.StartAt.Value) - item.StartAt.Value;
            TimeSpan reminderOffset = item.StartAt.Value - (item.RemindAt ?? item.StartAt.Value.AddMinutes(-10));
            for (int number = scan.DayNumber; number <= last.DayNumber; number++)
            {
                DateOnly date = DateOnly.FromDayNumber(number);
                int delta = number - first.DayNumber;
                bool matches = frequency == "DAILY" ? delta % interval == 0 :
                    ((delta + firstDay) / 7) % interval == 0 && weekdays.Contains(MondayIndex(date.DayOfWeek));
                if (!matches) continue;
                DateTime local = date.ToDateTime(TimeOnly.FromDateTime(localStart), DateTimeKind.Unspecified);
                // RFC 5545: nonexistent times are ignored and do not consume COUNT.
                if (zone.IsInvalidTime(local)) continue;
                TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
                DateTimeOffset start = new DateTimeOffset(local, offset).ToUniversalTime();
                if (start < item.StartAt.Value) continue;
                if (end is not null && start > end) break;
                if (count is not null && ++emitted > count.Value) break;
                if (start < from || start > until) continue;
                result.Add(item with { StartAt = start, EndAt = item.EndAt is null ? null : start.Add(duration),
                    RemindAt = start.Subtract(reminderOffset) });
            }
            occurrences = result; return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException or TimeZoneNotFoundException or InvalidTimeZoneException)
        { error = "지원하지 않거나 잘못된 반복 규칙/시간대입니다. 매일·매주 규칙을 확인해 주세요."; return false; }
    }

    private static int MondayIndex(DayOfWeek day) => ((int)day + 6) % 7;
    private static int Positive(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
        ? number : throw new FormatException();
}
