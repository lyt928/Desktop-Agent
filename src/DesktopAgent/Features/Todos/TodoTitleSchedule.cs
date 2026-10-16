using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopAgent.Features.Todos;

internal static partial class TodoTitleSchedule
{
    [GeneratedRegex(@"(?<!\d)(?<year>\d{4})(?:\s*년\s*|[-./\s]+)(?<month>\d{1,2})\s*(?:월|[-./\s])\s*(?<day>\d{1,2})\s*일?(?:\s+(?<ampm>오전|오후)?\s*(?<hour>\d{1,2})(?:\s*시(?:\s*(?<minute>\d{1,2})\s*분?)?|:(?<minute2>\d{2})))?(?!\d)")]
    private static partial Regex DateAndTime();

    public static bool TryParse(string title, out DateTime date, out string? time)
    {
        date = default;
        time = null;
        Match match = DateAndTime().Match(title);
        if (!match.Success) return false;
        if (!int.TryParse(match.Groups["year"].Value, out int year) ||
            !int.TryParse(match.Groups["month"].Value, out int month) ||
            !int.TryParse(match.Groups["day"].Value, out int day)) return false;
        try { date = new DateTime(year, month, day); }
        catch (ArgumentOutOfRangeException) { return false; }

        if (!match.Groups["hour"].Success)
        {
            if (Regex.IsMatch(title[(match.Index + match.Length)..], @"^\s+(?:오전|오후)?\s*\d{1,2}(?::\d{2}|\s*시)")) return false;
            return true;
        }
        int hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        Group minuteGroup = match.Groups["minute2"].Success ? match.Groups["minute2"] : match.Groups["minute"];
        int minute = minuteGroup.Success ? int.Parse(minuteGroup.Value, CultureInfo.InvariantCulture) : 0;
        string ampm = match.Groups["ampm"].Value;
        if (minute > 59 || hour > (ampm.Length > 0 ? 12 : 23) || (ampm.Length > 0 && hour == 0)) return false;
        if (ampm == "오후") hour = hour % 12 + 12;
        if (ampm == "오전") hour %= 12;
        time = $"{hour:00}:{minute:00}";
        return true;
    }

    public static void ApplyIfUnchanged(TodoItem item, string previousTitle)
    {
        bool previousWasAutomatic = TryParse(previousTitle, out DateTime previousDate, out string? previousTime) &&
            Matches(item, previousDate, previousTime);
        if ((item.DueDate is not null || item.DueAt is not null) && !previousWasAutomatic) return;
        if (!TryParse(item.Title, out DateTime date, out string? time))
        {
            if (previousWasAutomatic) TodoSchedule.Apply(item, null, null, false, 10, TimeZoneInfo.Local);
            return;
        }
        if (Matches(item, date, time)) return;
        bool remind = previousWasAutomatic && time is not null && item.ReminderEnabled;
        int leadMinutes = item.DueAt is not null && item.RemindAt == item.DueAt ? 0 : 10;
        try { TodoSchedule.Apply(item, date, time, remind, leadMinutes, TimeZoneInfo.Local); }
        catch (ArgumentException) { /* Keep the previous valid schedule if the typed time is invalid locally. */ }
    }

    private static bool Matches(TodoItem item, DateTime date, string? time)
    {
        if (time is null) return item.DueDate?.Date == date.Date && item.DueAt is null;
        if (item.DueAt is null) return false;
        TimeZoneInfo zone = TodoSchedule.Zone(item);
        DateTime local = TimeZoneInfo.ConvertTime(item.DueAt.Value, zone).DateTime;
        return local.Date == date.Date && local.ToString("HH:mm", CultureInfo.InvariantCulture) == time;
    }
}
