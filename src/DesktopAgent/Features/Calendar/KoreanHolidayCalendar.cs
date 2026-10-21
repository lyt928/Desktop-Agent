using System;
using System.Collections.Generic;

namespace DesktopAgent.Features.Calendar;

// Annual dates are reviewed against the Korea AeroSpace Administration's almanac
// announcements. New years and mid-year legal changes must be updated explicitly.
internal static class KoreanHolidayCalendar
{
    private static readonly IReadOnlyDictionary<DateOnly, string> dates = Build();

    internal static bool HasYear(int year) => year is 2026 or 2027;

    internal static string? GetName(DateOnly date) => dates.TryGetValue(date, out var name) ? name : null;

    private static IReadOnlyDictionary<DateOnly, string> Build()
    {
        var map = new Dictionary<DateOnly, string>();
        void Add(int year, int month, int day, string name) => map.Add(new DateOnly(year, month, day), name);

        Add(2026, 1, 1, "신정");
        Add(2026, 2, 16, "설날 연휴"); Add(2026, 2, 17, "설날"); Add(2026, 2, 18, "설날 연휴");
        Add(2026, 3, 1, "삼일절"); Add(2026, 3, 2, "대체공휴일(삼일절)");
        Add(2026, 5, 1, "노동절"); Add(2026, 5, 5, "어린이날");
        Add(2026, 5, 24, "부처님오신날"); Add(2026, 5, 25, "대체공휴일(부처님오신날)");
        Add(2026, 6, 3, "전국동시지방선거"); Add(2026, 6, 6, "현충일");
        Add(2026, 7, 17, "제헌절"); Add(2026, 8, 15, "광복절");
        Add(2026, 8, 17, "대체공휴일(광복절)");
        Add(2026, 9, 24, "추석 연휴"); Add(2026, 9, 25, "추석"); Add(2026, 9, 26, "추석 연휴");
        Add(2026, 10, 3, "개천절"); Add(2026, 10, 5, "대체공휴일(개천절)");
        Add(2026, 10, 9, "한글날"); Add(2026, 12, 25, "기독탄신일");

        Add(2027, 1, 1, "신정");
        Add(2027, 2, 6, "설날 연휴"); Add(2027, 2, 7, "설날"); Add(2027, 2, 8, "설날 연휴");
        Add(2027, 2, 9, "대체공휴일(설날)"); Add(2027, 3, 1, "삼일절");
        Add(2027, 5, 1, "노동절"); Add(2027, 5, 3, "대체공휴일(노동절)");
        Add(2027, 5, 5, "어린이날"); Add(2027, 5, 13, "부처님오신날");
        Add(2027, 6, 6, "현충일"); Add(2027, 7, 17, "제헌절");
        Add(2027, 7, 19, "대체공휴일(제헌절)"); Add(2027, 8, 15, "광복절");
        Add(2027, 8, 16, "대체공휴일(광복절)");
        Add(2027, 9, 14, "추석 연휴"); Add(2027, 9, 15, "추석"); Add(2027, 9, 16, "추석 연휴");
        Add(2027, 10, 3, "개천절"); Add(2027, 10, 4, "대체공휴일(개천절)");
        Add(2027, 10, 9, "한글날"); Add(2027, 10, 11, "대체공휴일(한글날)");
        Add(2027, 12, 25, "기독탄신일"); Add(2027, 12, 27, "대체공휴일(기독탄신일)");
        return map;
    }
}
