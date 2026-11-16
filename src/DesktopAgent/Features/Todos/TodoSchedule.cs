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
            if (date is null) throw new ArgumentException("먼저 기한 날짜 선택");
            if (!TimeOnly.TryParseExact(time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
                throw new ArgumentException("시각은 09:30처럼 시:분으로 입력");
            var local = DateTime.SpecifyKind(date.Value.Date.Add(clock.ToTimeSpan()), DateTimeKind.Unspecified);
            if (DesktopAgent.Common.Events.LocalTimeResolver.Resolve(local, zone, out var resolved) != DesktopAgent.Common.Events.LocalTimeResolution.Success)
                throw new ArgumentException("시간대 전환으로 없거나 두 번 있는 시각 · 다른 시각 선택");
            instant = resolved.ToUniversalTime();
        }
        if (remind && instant is null) throw new ArgumentException("알림은 기한 시각을 정한 뒤 사용");
        // 0 / 10 from the panel's choices; other leads come from items made elsewhere and are kept when the due moves.
        if (minutesBefore is < 0 or > 60 * 24 * 7) throw new ArgumentOutOfRangeException(nameof(minutesBefore));
        var reminder = remind ? instant!.Value.AddMinutes(-minutesBefore) : (DateTimeOffset?)null;
        item.DueDate = instant is null ? date?.Date : null;
        item.DueAt = instant;
        item.TimeZoneId = instant is null ? null : zone.Id;
        item.ReminderEnabled = remind;
        item.RemindAt = reminder;
    }
}
