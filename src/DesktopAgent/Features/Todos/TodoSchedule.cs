using System;
using System.Globalization;

namespace DesktopAgent.Features.Todos;

internal static class TodoSchedule
{
    public static TimeZoneInfo Zone(TodoItem item)
    {
        try { return item.TimeZoneId is string id ? TimeZoneInfo.FindSystemTimeZoneById(id) : TimeZoneInfo.Local; }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    public static void Apply(TodoItem item, DateTime? date, string? time, bool remind, int minutesBefore, TimeZoneInfo zone)
    {
        DateTimeOffset? instant = null;
        if (time is not null)
        {
            if (date is null) throw new ArgumentException("먼저 기한 날짜를 선택하세요.");
            if (!TimeOnly.TryParseExact(time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
                throw new ArgumentException("시간은 09:30처럼 시:분으로 입력하세요.");
            var local = DateTime.SpecifyKind(date.Value.Date.Add(clock.ToTimeSpan()), DateTimeKind.Unspecified);
            if (DesktopAgent.Common.Events.LocalTimeResolver.Resolve(local, zone, out var resolved) != DesktopAgent.Common.Events.LocalTimeResolution.Success)
                throw new ArgumentException("시간대 전환으로 없거나 두 번 존재하는 시각입니다. 다른 시각을 선택하세요.");
            instant = resolved.ToUniversalTime();
        }
        if (remind && instant is null) throw new ArgumentException("알림을 켜려면 기한 시간을 지정하세요.");
        if (minutesBefore is not (0 or 10)) throw new ArgumentOutOfRangeException(nameof(minutesBefore));
        var reminder = remind ? instant!.Value.AddMinutes(-minutesBefore) : (DateTimeOffset?)null;
        item.DueDate = instant is null ? date?.Date : null;
        item.DueAt = instant;
        item.TimeZoneId = instant is null ? null : zone.Id;
        item.ReminderEnabled = remind;
        item.RemindAt = reminder;
    }
}
