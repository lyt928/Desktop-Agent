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
            // "오늘 밤 12시" is 00:00 of the next day. Without a date the today/tomorrow rule below already does this.
            if (time.NextDay) eventDate = eventDate.AddDays(1);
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
            guidance.Add(time.NextDay
                ? "‘밤 12시’·‘24시’를 다음 날 0시로 잡았어요. 날짜와 시각을 확인해 주세요."
                : "오전/오후를 말하지 않아 일반적인 시간대로 추정했어요. 시각을 확인해 주세요.");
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

    // Date rules are shared with the document parser (DateText); chat keeps its first-match priority.
    private static DateResolution FindDate(string text, DateOnly today) => DateText.FindFirst(text, today);

    private static TimeResolution FindTime(string text)
    {
        var tokens = TimeText.FindTokens(text);
        if (tokens.Count == 0) return TimeResolution.None(text);

        var startToken = tokens[0];
        if (!TimeText.TryResolve(startToken, null, out var start, out var startMeridiem,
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
            if (!TimeText.TryResolve(endToken, startMeridiem, out var parsedEnd, out _,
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
            endGuidance, remaining, null, null) { NextDay = TimeText.MeansNextDay(startToken) };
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

    private static string RemoveRange(string text, int index, int length) =>
        text.Remove(index, length);

    private static EventExtractionResult NotFound() => Failure(EventExtractionStatus.NotFound,
        $"날짜나 시간을 찾지 못했어요. 예: ‘{ExampleText}’처럼 입력해 주세요.");

    private static EventExtractionResult Failure(EventExtractionStatus status, string message) =>
        new(status, null, Array.Empty<EventDraftField>(), message);

    private sealed record TimeResolution(TimeOnly? Start, TimeOnly? End,
        bool UncertainMeridiem, bool UncertainEnd, string? EndGuidance,
        string RemainingText, EventExtractionStatus? Status, string? Guidance)
    {
        // "밤 12시": midnight at the end of the stated day.
        public bool NextDay { get; init; }
        public static TimeResolution None(string text) => new(null, null, false, false, null, text, null, null);
        public static TimeResolution Error(EventExtractionStatus status, string guidance) =>
            new(null, null, false, false, null, string.Empty, status, guidance);
    }
}
