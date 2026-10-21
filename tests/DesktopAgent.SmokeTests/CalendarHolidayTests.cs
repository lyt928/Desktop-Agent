using System;
using System.IO;
using System.Threading.Tasks;
using DesktopAgent.Features.Calendar;

internal static class CalendarHolidayTests
{
    public static async Task RunAsync()
    {
        Check(KoreanHolidayCalendar.GetName(new DateOnly(2026, 10, 9)) == "한글날" &&
              KoreanHolidayCalendar.GetName(new DateOnly(2026, 10, 5)) == "대체공휴일(개천절)",
            "2026 holiday and substitute holiday have distinct labels");
        Check(KoreanHolidayCalendar.GetName(new DateOnly(2027, 2, 9)) == "대체공휴일(설날)" &&
              KoreanHolidayCalendar.GetName(new DateOnly(2027, 7, 17)) == "제헌절",
            "2027 announced dates are available");
        Check(!KoreanHolidayCalendar.HasYear(2028) &&
              KoreanHolidayCalendar.GetName(new DateOnly(2028, 1, 1)) is null,
            "unreviewed years are never guessed");

        string path = Path.Combine(Path.GetTempPath(), "DesktopAgent-Calendar-" + Guid.NewGuid() + ".json");
        try
        {
            var store = new CalendarSettingsStore(path);
            Check((await store.LoadAsync()).ShowKoreanHolidays, "new calendar shows holidays by default");
            await store.SaveAsync(new CalendarPreferences(false));
            Check(!(await new CalendarSettingsStore(path).LoadAsync()).ShowKoreanHolidays,
                "holiday setting survives a fresh store instance");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Calendar holiday: " + message);
        Console.WriteLine("PASS Calendar holiday: " + message);
    }
}
