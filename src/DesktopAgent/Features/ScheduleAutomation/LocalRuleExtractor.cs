using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.ScheduleAutomation;

/// <summary>Extracts a conservative, one-time event candidate without model or network calls.</summary>
internal sealed class LocalRuleExtractor : IEventExtractor
{
    public const string ExampleText = "내일 오후 3시 팀 회의";

    private static readonly Regex IsoDate = new(
        @"(?<!\d)(?<year>\d{4})-(?<month>\d{1,2})-(?<day>\d{1,2})(?!\d)(?:에는|에)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MonthDate = new(
        @"(?<!\d)(?<month>\d{1,2})\s*월\s*(?<day>\d{1,2})\s*일(?:에는|에)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RelativeDate = new(
        @"(?<!\d)(?:(?<days>\d+)\s*일\s*뒤|(?<weeks>\d+)\s*주\s*후)(?:에는|에)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RelativeWordDate = new(
        @"오늘|내일|모레|글피",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WeekdayDate = new(
        @"(?<![\p{L}\p{N}])(?:(?<week>다다음\s*주|다음\s*주|이번\s*주)\s*)?(?<weekday>[월화수목금토일])(?:요일)?(?:에는|에)?(?!\p{L})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DayOfMonth = new(
        @"(?<!\d)(?<day>\d{1,2})\s*일(?:에는|에)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KoreanTime = new(
        @"(?<!\d)(?:(?<period>오전|오후)\s*)?(?<hour>\d{1,2})\s*시(?!\s*간)(?:\s*(?<minute>\d{1,2})\s*분|(?<half>반))?(?:\s*(?<particle>에는|에))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ClockTime = new(
        @"(?<![\d:])(?<hour>\d{1,2}):(?<minute>\d{1,2})(?![\d:])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Repetition = new(
        @"격주|매일|매주|매달|매월",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<EventExtractionResult> ExtractAsync(EventExtractionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ScheduleInput.AllowedSource(request.Source) || request.Text?.Length > 8000)
            return Failure(EventExtractionStatus.NotFound, "입력 출처와 문장 길이를 확인해 주세요.") with { Source = request.Source };
        var result = await ExtractCoreAsync(request, cancellationToken);
        return result with { Source = request.Source, ReferenceTime = request.CurrentTime };
    }

    private Task<EventExtractionResult> ExtractCoreAsync(
        EventExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CalendarEventDraft.TryGetTimeZone(request.TimeZoneId, out var zone))
            return Task.FromResult(Failure(EventExtractionStatus.InvalidTimeZone,
                "시간대를 확인하지 못했어요. 캘린더에서 직접 등록해 주세요."));

        if (string.IsNullOrWhiteSpace(request.Text))
            return Task.FromResult(NotFound());

        var localNow = TimeZoneInfo.ConvertTime(request.CurrentTime, zone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var text = request.Text.Trim();
        bool hasRecurrence = Repetition.IsMatch(text);
        text = Repetition.Replace(text, " ");

        var date = FindDate(text, today);
        if (date.Status is not null)
            return Task.FromResult(Failure(date.Status.Value, date.Guidance!));
        if (date.Found)
            text = RemoveRange(text, date.Index, date.Length);

        var time = FindTime(text);
        if (time.Status is not null)
            return Task.FromResult(Failure(time.Status.Value, time.Guidance!));
        text = time.RemainingText;

        var uncertain = new List<EventDraftField>();
        var guidance = new List<string>();
        DateOnly eventDate;
        if (date.Found)
        {
            eventDate = date.Date;
            if (date.Uncertain)
            {
                uncertain.Add(EventDraftField.Date);
                guidance.Add(date.Guidance!);
            }
        }
        else if (time.Start is not null)
        {
            eventDate = time.Start.Value <= TimeOnly.FromDateTime(localNow.DateTime)
                ? today.AddDays(1)
                : today;
            uncertain.Add(EventDraftField.Date);
            guidance.Add("날짜를 말하지 않아 오늘 또는 다음 날로 잡았어요. 날짜를 확인해 주세요.");
        }
        else
        {
            return Task.FromResult(NotFound());
        }

        if (time.Start is null)
        {
            uncertain.Add(EventDraftField.Time);
            guidance.Add("시각을 찾지 못해 종일 일정으로 만들었어요. 종일 일정인지 확인해 주세요.");
        }
        if (time.UncertainMeridiem)
        {
            uncertain.Add(EventDraftField.Meridiem);
            guidance.Add("오전/오후를 말하지 않아 일반적인 시간대로 추정했어요. 시각을 확인해 주세요.");
        }
        if (time.UncertainEnd)
        {
            uncertain.Add(EventDraftField.EndTime);
            guidance.Add(time.EndGuidance ?? "종료 시각을 분명하게 해석하지 못했어요. 확인해 주세요.");
        }
        if (hasRecurrence)
        {
            uncertain.Add(EventDraftField.Recurrence);
            guidance.Add("반복 표현이 있어 첫 회차만 초안으로 만들었어요. 반복 일정은 아직 지원하지 않습니다.");
        }

        string title = CleanTitle(text);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = "새 일정";
            uncertain.Add(EventDraftField.Title);
            guidance.Add("제목을 찾지 못해 ‘새 일정’으로 두었어요. 제목을 입력해 주세요.");
        }

        if (!CalendarEventDraft.TryCreate(title, eventDate, time.Start, time.End,
                zone.Id, request.SourceRef ?? Guid.NewGuid().ToString("N"),
                out var draft, out var error))
        {
            if (error == CalendarEventDraftError.InvalidLocalTime)
                return Task.FromResult(Failure(EventExtractionStatus.InvalidTime,
                    "이 시간은 시간대 규칙상 존재하지 않거나 두 가지로 해석돼요. 다시 입력해 주세요."));
            if (error == CalendarEventDraftError.EndMustFollowStart)
            {
                time = time with { End = null, UncertainEnd = true,
                    EndGuidance = "종료 시각이 시작 시각보다 빠르게 해석돼 비웠어요. 종료 시각을 확인해 주세요." };
                if (!CalendarEventDraft.TryCreate(title, eventDate, time.Start, null,
                        zone.Id, request.SourceRef ?? Guid.NewGuid().ToString("N"),
                        out draft, out _))
                    return Task.FromResult(Failure(EventExtractionStatus.InvalidTime, "시각을 해석하지 못했어요. 다시 입력해 주세요."));
                if (!uncertain.Contains(EventDraftField.EndTime)) uncertain.Add(EventDraftField.EndTime);
                guidance.Add(time.EndGuidance!);
            }
            else
                return Task.FromResult(Failure(EventExtractionStatus.InvalidTime, "일정 초안을 만들지 못했어요. 날짜와 시각을 다시 입력해 주세요."));
        }

        var distinctUncertain = uncertain.Distinct().ToArray();
        string message = guidance.Count == 0
            ? "일정 초안을 만들었어요. 날짜와 시각을 확인해 주세요."
            : string.Join(" ", guidance);
        return Task.FromResult(new EventExtractionResult(
            EventExtractionStatus.DraftReady, draft, distinctUncertain, message));
    }

    private static DateResolution FindDate(string text, DateOnly today)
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
            int days = match.Value switch { "오늘" => 0, "내일" => 1, "모레" => 2, _ => 3 };
            if (!TryAddDays(today, days, out var relative))
                return DateResolution.Error(EventExtractionStatus.InvalidDate, "날짜 범위를 계산하지 못했어요. 다시 입력해 주세요.");
            return DateResolution.Success(relative, match.Index, match.Length);
        }

        match = WeekdayDate.Match(text);
        if (match.Success)
        {
            var targetDay = ParseWeekday(match.Groups["weekday"].Value[0]);
            int dayOffset = ((int)targetDay - (int)DayOfWeek.Monday + 7) % 7;
            string week = Regex.Replace(match.Groups["week"].Value, @"\s", "");
            int mondayOffset = ((int)today.DayOfWeek + 6) % 7;
            DateOnly monday = today.AddDays(-mondayOffset);
            if (week == "이번주")
            {
                var thisWeek = monday.AddDays(dayOffset);
                if (thisWeek < today)
                    return DateResolution.Error(EventExtractionStatus.DateAlreadyPassed, "이번 주의 해당 요일은 이미 지났어요. 날짜를 다시 확인해 주세요.");
                return DateResolution.Success(thisWeek, match.Index, match.Length);
            }
            if (week is "다음주" or "다다음주")
            {
                int weeks = week == "다음주" ? 1 : 2;
                return DateResolution.Success(monday.AddDays(weeks * 7 + dayOffset), match.Index, match.Length);
            }

            int daysUntil = ((int)targetDay - (int)today.DayOfWeek + 7) % 7;
            if (daysUntil == 0) daysUntil = 7;
            var nearest = today.AddDays(daysUntil);
            return DateResolution.Success(nearest, match.Index, match.Length, true,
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

    private static TimeResolution FindTime(string text)
    {
        var tokens = FindTimeTokens(text);
        if (tokens.Count == 0) return TimeResolution.None(text);

        var startToken = tokens[0];
        if (!TryResolveTime(startToken, null, out var start, out var startMeridiem,
                out bool uncertainMeridiem, out bool startInvalid))
            return startInvalid
                ? TimeResolution.Error(EventExtractionStatus.InvalidTime, "시각을 해석하지 못했어요. 예: ‘오후 3시’, ‘15:00’처럼 다시 입력해 주세요.")
                : TimeResolution.None(text);

        int? endTokenIndex = null;
        for (int i = 1; i < tokens.Count; i++)
        {
            string between = text.Substring(tokens[i - 1].Index + tokens[i - 1].Length,
                tokens[i].Index - (tokens[i - 1].Index + tokens[i - 1].Length));
            if (Regex.IsMatch(between, @"(?:부터|~|～|〜|–|—|-)\s*$", RegexOptions.CultureInvariant))
            {
                endTokenIndex = i;
                break;
            }
        }

        TimeOnly? end = null;
        bool uncertainEnd = tokens.Count > 1 && endTokenIndex is null;
        string? endGuidance = uncertainEnd ? "시각이 여러 개 있어 종료 시각을 구분하지 못했어요. 종료 시각을 확인해 주세요." : null;
        var removalSpans = tokens.Select(x => (x.Index, x.Length)).ToList();
        if (endTokenIndex is int index)
        {
            var endToken = tokens[index];
            if (!TryResolveTime(endToken, startMeridiem, out var parsedEnd, out _,
                    out _, out bool endInvalid))
            {
                if (endInvalid)
                    return TimeResolution.Error(EventExtractionStatus.InvalidTime, "종료 시각을 해석하지 못했어요. 다시 입력해 주세요.");
                uncertainEnd = true;
                endGuidance = "종료 시각을 해석하지 못했어요. 확인해 주세요.";
            }
            else
            {
                end = parsedEnd;
                if (end <= start)
                {
                    if (endToken.Period is null && parsedEnd.Hour <= 12 && parsedEnd.Hour + 12 < 24 &&
                        new TimeOnly(parsedEnd.Hour + 12, parsedEnd.Minute) > start)
                        end = new TimeOnly(parsedEnd.Hour + 12, parsedEnd.Minute);
                    else
                    {
                        end = null;
                        uncertainEnd = true;
                        endGuidance = "종료 시각이 시작 시각보다 빠르게 해석돼 비웠어요. 종료 시각을 확인해 주세요.";
                    }
                }
            }

            var secondEnd = endToken.Index + endToken.Length;
            var afterEnd = text[secondEnd..];
            var until = Regex.Match(afterEnd, @"^\s*까지", RegexOptions.CultureInvariant);
            if (until.Success) removalSpans.Add((secondEnd, until.Length));
            string connector = text.Substring(startToken.Index + startToken.Length,
                endToken.Index - (startToken.Index + startToken.Length));
            var from = Regex.Match(connector, @"부터\s*$", RegexOptions.CultureInvariant);
            if (from.Success)
                removalSpans.Add((startToken.Index + startToken.Length - from.Length, from.Length));
        }

        string remaining = text;
        foreach (var span in removalSpans.OrderByDescending(x => x.Index))
            remaining = RemoveRange(remaining, span.Index, span.Length);

        return new TimeResolution(start, end, uncertainMeridiem, uncertainEnd,
            endGuidance, remaining, null, null);
    }

    private static List<TimeToken> FindTimeTokens(string text)
    {
        var found = new List<TimeToken>();
        Add(KoreanTime.Matches(text), isClock: false);
        Add(ClockTime.Matches(text), isClock: true);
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

        void Add(MatchCollection matches, bool isClock)
        {
            foreach (Match match in matches)
            {
                bool hasHalf = !isClock && match.Groups["half"].Success;
                int minute = hasHalf ? 30 : int.Parse(match.Groups["minute"].Value.Length == 0 ? "0" : match.Groups["minute"].Value,
                    System.Globalization.CultureInfo.InvariantCulture);
                string hourText = match.Groups["hour"].Value;
                int hour = int.Parse(hourText, System.Globalization.CultureInfo.InvariantCulture);
                found.Add(new TimeToken(match.Index, match.Length, hour, minute,
                    isClock || !match.Groups["period"].Success ? null : match.Groups["period"].Value,
                    isClock, hourText.Length == 2 && hourText[0] == '0'));
            }
        }
    }

    private static bool TryResolveTime(
        TimeToken token,
        Meridiem? inherited,
        out TimeOnly time,
        out Meridiem? meridiem,
        out bool uncertain,
        out bool invalid)
    {
        time = default;
        meridiem = null;
        uncertain = false;
        invalid = false;
        if (token.Minute is < 0 or > 59 || token.Hour is < 0 or > 23)
        {
            invalid = true;
            return false;
        }

        int hour;
        if (token.Period == "오전" || token.Period == "오후")
        {
            if (token.Hour is < 1 or > 12)
            {
                invalid = true;
                return false;
            }
            meridiem = token.Period == "오전" ? Meridiem.Am : Meridiem.Pm;
            hour = token.Hour % 12 + (meridiem == Meridiem.Pm ? 12 : 0);
        }
        else if (inherited is not null && token.Hour is >= 1 and <= 12)
        {
            meridiem = inherited;
            hour = token.Hour % 12 + (inherited == Meridiem.Pm ? 12 : 0);
        }
        else if (token.IsClock && (token.HasLeadingZero || token.Hour >= 13 || token.Hour == 0))
        {
            hour = token.Hour;
            if (hour < 12) meridiem = Meridiem.Am;
            else if (hour >= 12) meridiem = Meridiem.Pm;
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

    private static string CleanTitle(string text)
    {
        string title = Regex.Replace(text, @"[\s,，.。·;；:：!?！？~～–—-]+", " ").Trim();
        string previous;
        do
        {
            previous = title;
            title = Regex.Replace(title,
                @"(?:일정\s*)?(?:일정\s*잡아줘|잡아줘|등록해줘|추가해줘|등록해|추가해|잡아|등록|추가|해줘|부탁해)$",
                "", RegexOptions.CultureInvariant).Trim();
            title = Regex.Replace(title, @"(?:있어|있음|예정)$", "", RegexOptions.CultureInvariant).Trim();
            title = Regex.Replace(title, @"^(?:에|에는|은|는|이|가|을|를|으로|로|와|과)\s+", "", RegexOptions.CultureInvariant).Trim();
        } while (title != previous);
        return title;
    }

    private static bool TryDate(int year, int month, int day, out DateOnly date)
    {
        try { date = new DateOnly(year, month, day); return true; }
        catch (ArgumentOutOfRangeException) { date = default; return false; }
    }

    private static bool TryInt(Match match, string group, out int value) =>
        int.TryParse(match.Groups[group].Value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    private static bool TryAddDays(DateOnly date, int days, out DateOnly result)
    {
        try { result = date.AddDays(days); return true; }
        catch (ArgumentOutOfRangeException) { result = default; return false; }
    }

    private static DayOfWeek ParseWeekday(char value) => value switch
    {
        '월' => DayOfWeek.Monday, '화' => DayOfWeek.Tuesday, '수' => DayOfWeek.Wednesday,
        '목' => DayOfWeek.Thursday, '금' => DayOfWeek.Friday, '토' => DayOfWeek.Saturday,
        _ => DayOfWeek.Sunday
    };

    private static string RemoveRange(string text, int index, int length) =>
        text.Remove(index, length);

    private static EventExtractionResult NotFound() => Failure(EventExtractionStatus.NotFound,
        $"날짜나 시간을 찾지 못했어요. 예: ‘{ExampleText}’처럼 입력해 주세요.");

    private static EventExtractionResult Failure(EventExtractionStatus status, string message) =>
        new(status, null, Array.Empty<EventDraftField>(), message);

    private enum Meridiem { Am, Pm }
    private sealed record TimeToken(int Index, int Length, int Hour, int Minute,
        string? Period, bool IsClock, bool HasLeadingZero);
    private sealed record DateResolution(bool Found, DateOnly Date, int Index, int Length,
        bool Uncertain, EventExtractionStatus? Status, string? Guidance)
    {
        public static DateResolution None => new(false, default, -1, 0, false, null, null);
        public static DateResolution Success(DateOnly date, int index, int length,
            bool uncertain = false, string? guidance = null) =>
            new(true, date, index, length, uncertain, null, guidance);
        public static DateResolution Error(EventExtractionStatus status, string guidance) =>
            new(false, default, -1, 0, false, status, guidance);
    }
    private sealed record TimeResolution(TimeOnly? Start, TimeOnly? End,
        bool UncertainMeridiem, bool UncertainEnd, string? EndGuidance,
        string RemainingText, EventExtractionStatus? Status, string? Guidance)
    {
        public static TimeResolution None(string text) => new(null, null, false, false, null, text, null, null);
        public static TimeResolution Error(EventExtractionStatus status, string guidance) =>
            new(null, null, false, false, null, string.Empty, status, guidance);
    }
}
