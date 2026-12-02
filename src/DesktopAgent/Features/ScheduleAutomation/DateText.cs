using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DesktopAgent.Features.ScheduleAutomation;

// Shared Korean date/time reading for chat (LocalRuleExtractor) and documents (AnnouncementParser).
// Chat reads the first date by a fixed priority and moves past month-days forward. Documents read every
// date and resolve missing year/month from the document itself, then from the reference date.
internal sealed record DateResolution(bool Found, DateOnly Date, int Index, int Length,
    bool Uncertain, EventExtractionStatus? Status, string? Guidance)
{
    public static DateResolution None => new(false, default, -1, 0, false, null, null);
    public static DateResolution Success(DateOnly date, int index, int length,
        bool uncertain = false, string? guidance = null) =>
        new(true, date, index, length, uncertain, null, guidance);
    public static DateResolution Error(EventExtractionStatus status, string guidance) =>
        new(false, default, -1, 0, false, status, guidance);
}

// Inferred: the year, month or week was not written and was chosen from context; the user should check it.
internal sealed record DateMention(int Index, int Length, DateOnly Date, bool Inferred);

internal static class DateText
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    internal static readonly Regex IsoDate = new(
        @"(?<!\d)(?<year>\d{4})\s*(?:[-./]|년)\s*(?<month>\d{1,2})\s*(?:[-./]|월)\s*(?<day>\d{1,2})(?:\s*일)?(?!\d)(?:에는|에)?", Options);
    internal static readonly Regex MonthDate = new(
        @"(?<!\d)(?<month>\d{1,2})\s*월\s*(?<day>\d{1,2})\s*일(?:에는|에)?", Options);
    // Documents only: 12/9, 12/24 and 12.9(수). Chat keeps these out because "1/2" is often a fraction.
    private static readonly Regex NumericMonthDate = new(
        @"(?<![\d/.:])(?<month>1[0-2]|0?[1-9])(?:\s*/\s*(?<day>3[01]|[12]\d|0?[1-9])(?![\d/])|\.(?<day>3[01]|[12]\d|0?[1-9])(?=\s*\())", Options);
    internal static readonly Regex RelativeDate = new(
        @"(?<!\d)(?:(?<days>\d+)\s*일\s*뒤|(?<weeks>\d+)\s*주\s*(?:후|뒤))(?:에는|에)?", Options);
    internal static readonly Regex RelativeWordDate = new(@"오늘|내일|모레|글피", Options);
    internal static readonly Regex WeekdayDate = new(
        @"(?<![\p{L}\p{N}])(?:(?<week>다다음\s*주|다음\s*주|이번\s*주)\s*)?(?<weekday>[월화수목금토일])(?:요일(?:까지|부터|에는|에)?|(?:까지|부터|에는|에)?(?!\p{L}))", Options);
    internal static readonly Regex DayOfMonth = new(
        @"(?<!\d)(?<day>\d{1,2})\s*일(?:에는|에)?", Options);
    // Documents: "31일 이내", "3일간", "7일 전" are durations or offsets, not days of the month.
    private static readonly Regex DocumentDayOfMonth = new(
        @"(?<![\d/.])(?<day>3[01]|[12]\d|0?[1-9])\s*일(?!\s*(?:이내|간|동안|째|뒤|후|전|분))", Options);
    // Text between two dates that ends with a range mark: "(토) 오전 9시 ~ ", "부터 ".
    internal static readonly Regex RangeLink = new(@"^[^\n]{0,30}?(?:~|～|〜|–|—|-|부터)\s*$", Options);
    private static readonly Regex WeekdayAfter = new(@"^\s*\(?\s*(?<weekday>[월화수목금토일])(?:요일)?\s*\)?(?![\p{L}])", Options);

    // Chat priority: ISO > month-day > n days/weeks later > today/tomorrow > weekday > day of month.
    internal static DateResolution FindFirst(string text, DateOnly today)
    {
        var match = IsoDate.Match(text);
        if (match.Success)
        {
            if (!TryInt(match, "year", out int year) || !TryInt(match, "month", out int month) ||
                !TryInt(match, "day", out int day) || !TryDate(year, month, day, out var iso))
                return DateResolution.Error(EventExtractionStatus.InvalidDate, "존재하지 않는 날짜예요. 다시 입력해 주세요.");
            return DateResolution.Success(iso, match.Index, match.Length);
        }

        match = MonthDate.Match(text);
        if (match.Success)
        {
            if (!TryInt(match, "month", out int month) || !TryInt(match, "day", out int day) ||
                !TryDate(today.Year, month, day, out var monthDate))
                return DateResolution.Error(EventExtractionStatus.InvalidDate, "존재하지 않는 날짜예요. 다시 입력해 주세요.");

            bool moved = monthDate < today;
            if (moved)
            {
                if (!TryDate(today.Year + 1, month, day, out monthDate))
                    return DateResolution.Error(EventExtractionStatus.InvalidDate, "존재하지 않는 날짜예요. 다시 입력해 주세요.");
            }
            return DateResolution.Success(monthDate, match.Index, match.Length,
                moved, moved ? "말한 날짜가 지나 있어 다음 해로 옮겼어요. 연도를 확인해 주세요." : null);
        }

        match = RelativeDate.Match(text);
        if (match.Success)
        {
            if (TryInt(match, "days", out int days))
            {
                if (!TryAddDays(today, days, out var relative))
                    return DateResolution.Error(EventExtractionStatus.InvalidDate, "날짜 범위를 계산하지 못했어요. 다시 입력해 주세요.");
                return DateResolution.Success(relative, match.Index, match.Length);
            }
            if (TryInt(match, "weeks", out int weeks) && weeks <= int.MaxValue / 7 &&
                TryAddDays(today, weeks * 7, out var afterWeeks))
                return DateResolution.Success(afterWeeks, match.Index, match.Length);
            return DateResolution.Error(EventExtractionStatus.InvalidDate, "날짜 범위를 계산하지 못했어요. 다시 입력해 주세요.");
        }

        match = RelativeWordDate.Match(text);
        if (match.Success)
        {
            if (!TryAddDays(today, WordOffset(match.Value), out var relative))
                return DateResolution.Error(EventExtractionStatus.InvalidDate, "날짜 범위를 계산하지 못했어요. 다시 입력해 주세요.");
            return DateResolution.Success(relative, match.Index, match.Length);
        }

        match = WeekdayDate.Match(text);
        if (match.Success)
        {
            var (date, week) = Weekday(match, today, allowToday: false);
            if (week == "이번주" && date < today)
                return DateResolution.Error(EventExtractionStatus.DateAlreadyPassed, "이번 주의 해당 요일은 이미 지났어요. 날짜를 다시 확인해 주세요.");
            return week.Length > 0
                ? DateResolution.Success(date, match.Index, match.Length)
                : DateResolution.Success(date, match.Index, match.Length, true,
                    "요일만 말해 가장 가까운 미래 날짜로 잡았어요. 날짜를 확인해 주세요.");
        }

        match = DayOfMonth.Match(text);
        if (match.Success)
        {
            if (!TryInt(match, "day", out int day) || day < 1 || day > DateTime.DaysInMonth(today.Year, today.Month))
                return DateResolution.Error(EventExtractionStatus.InvalidDate, "존재하지 않는 날짜예요. 다시 입력해 주세요.");
            var dayDate = new DateOnly(today.Year, today.Month, day);
            bool moved = dayDate < today;
            if (moved)
            {
                var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
                if (day > DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month))
                    return DateResolution.Error(EventExtractionStatus.InvalidDate, "다음 달에는 해당 날짜가 없어요. 날짜를 다시 입력해 주세요.");
                dayDate = new DateOnly(nextMonth.Year, nextMonth.Month, day);
            }
            return DateResolution.Success(dayDate, match.Index, match.Length,
                moved, moved ? "말한 날짜가 지나 있어 다음 달로 옮겼어요. 월을 확인해 주세요." : null);
        }

        return DateResolution.None;
    }

    // Documents: every date in order. A missing year comes from the nearest earlier written year in the same
    // text (else the first written year), else the year closest to the reference date; past dates are kept.
    // A missing month comes from the previous date. A written weekday "(금)" picks the matching year.
    // A range end earlier than its start moves forward a year (or month).
    internal static IReadOnlyList<DateMention> FindAll(string text, DateOnly today)
    {
        var candidates = new List<(Match Match, char Kind)>();
        foreach (Match m in IsoDate.Matches(text)) candidates.Add((m, 'y'));
        foreach (Match m in MonthDate.Matches(text)) candidates.Add((m, 'm'));
        foreach (Match m in NumericMonthDate.Matches(text)) candidates.Add((m, 'm'));
        foreach (Match m in RelativeDate.Matches(text)) candidates.Add((m, 'r'));
        foreach (Match m in RelativeWordDate.Matches(text)) candidates.Add((m, 'w'));
        foreach (Match m in WeekdayDate.Matches(text)) candidates.Add((m, 'k'));
        foreach (Match m in DocumentDayOfMonth.Matches(text)) candidates.Add((m, 'd'));
        candidates.Sort((a, b) => a.Match.Index != b.Match.Index ? a.Match.Index.CompareTo(b.Match.Index) : b.Match.Length.CompareTo(a.Match.Length));
        var picked = new List<(Match Match, char Kind)>();
        foreach (var c in candidates)
            if (picked.Count == 0 || c.Match.Index >= picked[^1].Match.Index + picked[^1].Match.Length) picked.Add(c);

        var years = picked.Where(p => p.Kind == 'y').Select(p => (p.Match.Index, Year: int.Parse(p.Match.Groups["year"].Value, CultureInfo.InvariantCulture))).ToArray();
        var result = new List<DateMention>();
        DateMention? previous = null;
        foreach (var (m, kind) in picked)
        {
            bool linked = previous is not null && RangeLink.IsMatch(text[(previous.Index + previous.Length)..m.Index]);
            char? weekday = WeekdayAfter.Match(text[(m.Index + m.Length)..]) is { Success: true } w ? w.Groups["weekday"].Value[0] : null;
            DateMention? mention = null;
            switch (kind)
            {
                case 'y':
                    if (TryInt(m, "year", out int y) && TryInt(m, "month", out int mo) && TryInt(m, "day", out int d) && TryDate(y, mo, d, out var iso))
                        mention = new(m.Index, m.Length, iso, false);
                    break;
                case 'm':
                    if (!TryInt(m, "month", out int month) || !TryInt(m, "day", out int day)) break;
                    int? written = years.Where(x => x.Index < m.Index).Select(x => (int?)x.Year).LastOrDefault() ?? years.Select(x => (int?)x.Year).FirstOrDefault();
                    DateOnly? date = written is int year && TryDate(year, month, day, out var inYear) ? inYear : Nearest(today, month, day, weekday);
                    if (date is DateOnly found)
                    {
                        if (linked && found < previous!.Date && TryDate(found.Year + 1, month, day, out var next)) found = next;
                        mention = new(m.Index, m.Length, found, true);
                    }
                    break;
                case 'd':
                    if (!TryInt(m, "day", out int dom)) break;
                    var anchor = previous?.Date ?? today;
                    DateOnly? dayDate = previous is null
                        ? DayInMonth(today, dom)
                        : TryDate(anchor.Year, anchor.Month, dom, out var sameMonth) ? sameMonth : null;
                    if (dayDate is DateOnly dd)
                    {
                        if (linked && dd < anchor)
                        {
                            var nextMonth = new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(1);
                            if (TryDate(nextMonth.Year, nextMonth.Month, dom, out var moved)) dd = moved;
                        }
                        mention = new(m.Index, m.Length, dd, true);
                    }
                    break;
                case 'r':
                    if (TryInt(m, "days", out int days) && TryAddDays(today, days, out var after)) mention = new(m.Index, m.Length, after, false);
                    else if (TryInt(m, "weeks", out int weeks) && weeks <= 5000 && TryAddDays(today, weeks * 7, out var afterWeeks)) mention = new(m.Index, m.Length, afterWeeks, false);
                    break;
                case 'w':
                    mention = new(m.Index, m.Length, today.AddDays(WordOffset(m.Value)), false);
                    break;
                case 'k':
                    // "(금)" or "토" right after a date only confirms that date.
                    if (previous is not null && Regex.IsMatch(text[(previous.Index + previous.Length)..m.Index], @"^\s*\(?\s*$")) break;
                    // A lone "수" is usually "할 수 있다"; accept a bare weekday letter only in a list or after 매주/주.
                    if (!m.Value.Contains("요일") && m.Groups["week"].Length == 0 &&
                        !Regex.IsMatch(text[Math.Max(0, m.Index - 4)..Math.Min(text.Length, m.Index + m.Length + 2)], @"[월화수목금토일]\s*[·,/]\s*[월화수목금토일]|(?:매주|주)\s*\S?$|^\S*(?:매주|주)\s"))
                        break;
                    var (weekdayDate, week) = Weekday(m, today, allowToday: true);
                    mention = new(m.Index, m.Length, weekdayDate, week.Length == 0);
                    break;
            }
            if (mention is null) continue;
            result.Add(mention);
            previous = mention;
        }
        return result;
    }

    private static DateOnly? Nearest(DateOnly today, int month, int day, char? weekday)
    {
        var options = Enumerable.Range(today.Year - 1, 3)
            .Select(y => TryDate(y, month, day, out var d) ? (DateOnly?)d : null).OfType<DateOnly>().ToList();
        if (weekday is char w && options.Any(d => d.DayOfWeek == ParseWeekday(w)))
            options = options.Where(d => d.DayOfWeek == ParseWeekday(w)).ToList();
        return options.Count == 0 ? null : options.MinBy(d => Math.Abs(d.DayNumber - today.DayNumber));
    }

    // A day without a month ("25일까지"): this month, or next month when it is more than a week past.
    private static DateOnly? DayInMonth(DateOnly today, int day)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        foreach (var month in new[] { first, first.AddMonths(1) })
            if (TryDate(month.Year, month.Month, day, out var d) && d.DayNumber >= today.DayNumber - 7) return d;
        return null;
    }

    private static (DateOnly Date, string Week) Weekday(Match match, DateOnly today, bool allowToday)
    {
        var targetDay = ParseWeekday(match.Groups["weekday"].Value[0]);
        int dayOffset = ((int)targetDay - (int)DayOfWeek.Monday + 7) % 7;
        string week = Regex.Replace(match.Groups["week"].Value, @"\s", "");
        int mondayOffset = ((int)today.DayOfWeek + 6) % 7;
        DateOnly monday = today.AddDays(-mondayOffset);
        if (week == "이번주") return (monday.AddDays(dayOffset), week);
        if (week is "다음주" or "다다음주") return (monday.AddDays((week == "다음주" ? 7 : 14) + dayOffset), week);
        int daysUntil = ((int)targetDay - (int)today.DayOfWeek + 7) % 7;
        if (daysUntil == 0 && !allowToday) daysUntil = 7;
        return (today.AddDays(daysUntil), "");
    }

    private static int WordOffset(string word) => word switch { "오늘" => 0, "내일" => 1, "모레" => 2, _ => 3 };

    internal static DayOfWeek ParseWeekday(char value) => value switch
    {
        '월' => DayOfWeek.Monday, '화' => DayOfWeek.Tuesday, '수' => DayOfWeek.Wednesday,
        '목' => DayOfWeek.Thursday, '금' => DayOfWeek.Friday, '토' => DayOfWeek.Saturday,
        _ => DayOfWeek.Sunday
    };

    internal static bool TryDate(int year, int month, int day, out DateOnly date)
    {
        try { date = new DateOnly(year, month, day); return true; }
        catch (ArgumentOutOfRangeException) { date = default; return false; }
    }

    internal static bool TryInt(Match match, string group, out int value) =>
        int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool TryAddDays(DateOnly date, int days, out DateOnly result)
    {
        try { result = date.AddDays(days); return true; }
        catch (ArgumentOutOfRangeException) { result = default; return false; }
    }
}

internal enum Meridiem { Am, Pm }
internal sealed record TimeToken(int Index, int Length, int Hour, int Minute,
    string? Period, bool IsClock, bool HasLeadingZero);

internal static class TimeText
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private const string Periods = "오전|오후|아침|새벽|저녁|밤|낮|점심";
    private static readonly Regex KoreanTime = new(
        $@"(?:(?<period>{Periods})\s*)?(?<!\d)(?<hour>\d{{1,2}})\s*시(?!\s*간)(?:\s*(?<minute>\d{{1,2}})\s*분|\s*(?<half>반))?(?:\s*(?<particle>에는|에))?", Options);
    // "아홉 시", "열한 시 반". Excludes words such as 시간, 시작, 시험.
    private static readonly Regex KoreanWordTime = new(
        $@"(?:(?<period>{Periods})\s*|(?<![가-힣]))(?<word>열한|열두|열|한|두|세|네|다섯|여섯|일곱|여덟|아홉)\s*시(?!\s*간|작|험|절|청|장|민|계|설|각|즌|대|공|트|도|합)(?:\s*(?<minute>\d{{1,2}})\s*분|\s*(?<half>반))?(?:\s*(?<particle>에는|에))?", Options);
    // "12:10PM", "3 PM", "9 a.m."
    private static readonly Regex EnglishTime = new(
        @"(?<![\d:])(?<hour>\d{1,2})(?::(?<minute>\d{2}))?\s*(?<ampm>[AaPp])\.?\s?[Mm]\.?(?![A-Za-z])", Options);
    private static readonly Regex ClockTime = new(
        @"(?<![\d:])(?<hour>\d{1,2}):(?<minute>\d{1,2})(?![\d:])", Options);
    private static readonly string[] WordHours = { "", "한", "두", "세", "네", "다섯", "여섯", "일곱", "여덟", "아홉", "열", "열한", "열두" };

    internal static List<TimeToken> FindTokens(string text)
    {
        var found = new List<TimeToken>();
        foreach (Match m in KoreanTime.Matches(text)) found.Add(Token(m, int.Parse(m.Groups["hour"].Value, CultureInfo.InvariantCulture), m.Groups["hour"].Value, false));
        foreach (Match m in KoreanWordTime.Matches(text)) found.Add(Token(m, Array.IndexOf(WordHours, m.Groups["word"].Value), "", false));
        foreach (Match m in ClockTime.Matches(text)) found.Add(Token(m, int.Parse(m.Groups["hour"].Value, CultureInfo.InvariantCulture), m.Groups["hour"].Value, true));
        foreach (Match m in EnglishTime.Matches(text))
            found.Add(Token(m, int.Parse(m.Groups["hour"].Value, CultureInfo.InvariantCulture), m.Groups["hour"].Value, false) with
            { Period = char.ToUpperInvariant(m.Groups["ampm"].Value[0]) == 'A' ? "AM" : "PM" });
        found.Sort((a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : b.Length.CompareTo(a.Length));
        var nonOverlapping = new List<TimeToken>();
        foreach (var token in found)
        {
            if (nonOverlapping.Count == 0 || token.Index >= nonOverlapping[^1].Index + nonOverlapping[^1].Length)
                nonOverlapping.Add(token);
            else if (token.Index == nonOverlapping[^1].Index && token.Length > nonOverlapping[^1].Length)
                nonOverlapping[^1] = token;
        }
        return nonOverlapping;

        static TimeToken Token(Match match, int hour, string hourText, bool isClock)
        {
            int minute = match.Groups["half"].Success ? 30
                : match.Groups["minute"].Value.Length == 0 ? 0 : int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
            return new TimeToken(match.Index, match.Length, hour, minute,
                isClock || !match.Groups["period"].Success ? null : match.Groups["period"].Value,
                isClock, hourText.Length == 2 && hourText[0] == '0');
        }
    }

    // "밤 12시" and "24시" resolve to 00:00 and belong to the day after the stated date. They stay flagged as uncertain.
    internal static bool MeansNextDay(TimeToken token) =>
        (token.Hour == 12 && token.Period == "밤") || (token.Hour == 24 && token.Minute == 0 && token.Period is null);

    internal static bool TryResolve(TimeToken token, Meridiem? inherited, out TimeOnly time,
        out Meridiem? meridiem, out bool uncertain, out bool invalid)
    {
        time = default;
        meridiem = null;
        uncertain = false;
        invalid = false;
        // "24시까지" (midnight): 00:00 like "밤 12시"; callers move the date to the next day (MeansNextDay).
        if (token.Hour == 24 && token.Minute == 0 && token.Period is null)
        {
            time = TimeOnly.MinValue;
            meridiem = Meridiem.Am;
            uncertain = true;
            return true;
        }
        if (token.Minute is < 0 or > 59 || token.Hour is < 0 or > 23)
        {
            invalid = true;
            return false;
        }

        int hour;
        if (token.Period is not null)
        {
            if (token.Hour is < 1 or > 12)
            {
                invalid = true;
                return false;
            }
            meridiem = token.Period switch
            {
                "오전" or "아침" or "새벽" or "AM" => Meridiem.Am,
                // 밤 12시 is midnight; 낮/점심 cover late morning to afternoon.
                "밤" when token.Hour == 12 => Meridiem.Am,
                "낮" or "점심" => token.Hour is 12 or <= 6 ? Meridiem.Pm : Meridiem.Am,
                _ => Meridiem.Pm
            };
            hour = token.Hour % 12 + (meridiem == Meridiem.Pm ? 12 : 0);
            // "밤 12시" is 00:00; callers move the date to the next day (MeansNextDay) and keep it flagged for checking.
            if (token.Hour == 12 && token.Period is "밤" or "새벽") uncertain = true;
        }
        else if (inherited is not null && token.Hour is >= 1 and <= 12)
        {
            meridiem = inherited;
            hour = token.Hour % 12 + (inherited == Meridiem.Pm ? 12 : 0);
        }
        else if (token.IsClock && (token.HasLeadingZero || token.Hour >= 13 || token.Hour == 0))
        {
            hour = token.Hour;
            meridiem = hour < 12 ? Meridiem.Am : Meridiem.Pm;
        }
        else if (token.Hour >= 13 || token.Hour == 0)
        {
            hour = token.Hour;
            meridiem = hour == 0 ? Meridiem.Am : Meridiem.Pm;
        }
        else
        {
            uncertain = true;
            meridiem = token.Hour <= 6 ? Meridiem.Pm : token.Hour == 12 ? Meridiem.Pm : Meridiem.Am;
            hour = token.Hour % 12 + (meridiem == Meridiem.Pm ? 12 : 0);
        }

        if (hour >= 24)
        {
            invalid = true;
            return false;
        }
        time = new TimeOnly(hour, token.Minute);
        return true;
    }
}
