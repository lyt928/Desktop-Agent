using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.ScheduleAutomation;

internal enum EventDeletionSearchStatus
{
    CandidatesFound,
    TargetRequired,
    NoMatch,
    InvalidDate,
    UnsupportedRecurringOnly
}

internal sealed record EventDeletionSearchResult(
    EventDeletionSearchStatus Status,
    IReadOnlyList<WorkItem> Candidates,
    string Guidance);

internal enum EventDeletionStatus
{
    Deleted,
    Missing,
    Changed
}

internal sealed class LocalEventDeletionService
{
    private static readonly Regex DeleteCommand = new(
        @"(?:삭제|지워|지우|없애|제거|취소)(?:해)?(?:\s*(?:줘요?|주세요|줄래요?|할까요|할래요?|할게요?|해도\s*돼))?(?=\s|[?!.。,]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex GenericEventWords = new(
        @"(?:^|\s)(?:일정|약속)(?:은|는|을|를|이|가|의)?(?=\s|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ExtraRequestWords = new(
        @"(?:좀|부탁해요?|부탁드립니다|해줘요?|해주세요|해줄래요?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    private readonly IWorkItemProvider provider;
    private readonly IEventExtractor extractor;

    public LocalEventDeletionService(IWorkItemProvider provider, IEventExtractor extractor)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
    }

    public static bool IsDeleteCommand(string? input) => DeleteCommand.IsMatch(input ?? string.Empty);

    public async Task<EventDeletionSearchResult> FindCandidatesAsync(
        string input,
        DateTimeOffset currentTime,
        string timeZoneId)
    {
        string query = CleanCommand(input);
        if (string.IsNullOrWhiteSpace(query))
            return Result(EventDeletionSearchStatus.TargetRequired,
                "삭제할 일정의 제목이나 날짜를 알려주세요. 예: ‘내일 오후 3시 팀 회의 삭제해줘’처럼 입력해 주세요.");

        EventExtractionResult extracted = await extractor.ExtractAsync(
            new EventExtractionRequest(query, currentTime, timeZoneId));
        if (extracted.Status == EventExtractionStatus.InvalidDate)
            return Result(EventDeletionSearchStatus.InvalidDate,
                "날짜를 해석하지 못했어요. 날짜와 일정 제목을 다시 알려주세요.");

        DateOnly? date = null;
        TimeOnly? time = null;
        string? title = query;
        if (extracted.Draft is { } draft)
        {
            if (!extracted.UncertainFields.Contains(EventDraftField.Date)) date = draft.Date;
            if (draft.StartTime is not null &&
                !extracted.UncertainFields.Contains(EventDraftField.Time) &&
                !extracted.UncertainFields.Contains(EventDraftField.Meridiem))
                time = draft.StartTime;
            title = extracted.UncertainFields.Contains(EventDraftField.Title) || draft.Summary == "새 일정"
                ? null
                : draft.Summary;
        }

        string normalizedTitle = NormalizeForMatch(title);
        if (date is null && time is null && normalizedTitle.Length == 0)
            return Result(EventDeletionSearchStatus.TargetRequired,
                "어떤 일정을 삭제할지 찾지 못했어요. 제목이나 날짜를 알려주세요. 예: ‘내일 팀 회의 삭제해줘’.");

        IReadOnlyList<WorkItem> allEvents = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Event });
        var matching = allEvents
            .Where(item => item.Type == WorkItemType.Event && item.Status != WorkItemStatus.Cancelled)
            .Where(item => string.IsNullOrWhiteSpace(item.RecurrenceRule))
            .Where(item => Matches(item, normalizedTitle, date, time, timeZoneId))
            .ToArray();
        if (matching.Length == 0)
        {
            bool recurringMatch = allEvents
                .Where(item => item.Type == WorkItemType.Event && item.Status != WorkItemStatus.Cancelled &&
                    !string.IsNullOrWhiteSpace(item.RecurrenceRule))
                .Any(item => Matches(item, normalizedTitle, date, time, timeZoneId));
            return recurringMatch
                ? Result(EventDeletionSearchStatus.UnsupportedRecurringOnly,
                    "반복 일정이 일치하지만, 채팅에서는 반복 일정 전체 삭제를 지원하지 않아요. 캘린더 화면에서 반복 규칙을 확인해 주세요.")
                : Result(EventDeletionSearchStatus.NoMatch,
                    "조건에 맞는 일정을 찾지 못했어요. 날짜와 제목을 확인해 다시 말해 주세요.");
        }

        return new EventDeletionSearchResult(EventDeletionSearchStatus.CandidatesFound, matching,
            matching.Length == 1
                ? "이 일정을 영구 삭제할까요? 확인을 누르기 전까지 일정은 그대로 남아 있어요."
                : "일정이 여러 개예요. 삭제할 일정을 선택해 주세요.");
    }

    public async Task<EventDeletionStatus> DeleteConfirmedAsync(WorkItem expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        WorkItem? current = await provider.GetAsync(expected.Id);
        if (current is null || current.Type != WorkItemType.Event || current.Status == WorkItemStatus.Cancelled)
            return EventDeletionStatus.Missing;
        if (current != expected)
            return EventDeletionStatus.Changed;
        return await provider.DeleteAsync(expected.Id)
            ? EventDeletionStatus.Deleted
            : EventDeletionStatus.Missing;
    }

    private static bool Matches(WorkItem item, string normalizedTitle, DateOnly? date, TimeOnly? time, string timeZoneId)
    {
        if (normalizedTitle.Length > 0 && !NormalizeForMatch(item.Title).Contains(normalizedTitle, StringComparison.Ordinal))
            return false;

        DateOnly? itemDate = GetLocalDate(item, timeZoneId);
        if (date is not null && itemDate != date) return false;
        if (time is not null)
        {
            if (item.AllDay || item.StartAt is null || !CalendarEventDraft.TryGetTimeZone(timeZoneId, out var zone))
                return false;
            if (TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartAt.Value, zone).DateTime) != time)
                return false;
        }
        return true;
    }

    private static DateOnly? GetLocalDate(WorkItem item, string timeZoneId)
    {
        if (item.AllDay) return item.StartDate;
        if (item.StartAt is null || !CalendarEventDraft.TryGetTimeZone(timeZoneId, out var zone)) return null;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartAt.Value, zone).DateTime);
    }

    private static string CleanCommand(string? input)
    {
        string cleaned = DeleteCommand.Replace(input ?? string.Empty, " ");
        cleaned = GenericEventWords.Replace(cleaned, " ");
        cleaned = ExtraRequestWords.Replace(cleaned, " ");
        cleaned = Whitespace.Replace(cleaned, " ").Trim(' ', '\t', '\r', '\n', '.', ',', '，', '?', '!', '。');
        return Regex.Replace(cleaned, @"(?:을|를|은|는|이|가|에서|으로|로)$", string.Empty);
    }

    private static string NormalizeForMatch(string? value) =>
        Regex.Replace(value ?? string.Empty, @"[\s\p{P}\p{S}]+", string.Empty).ToUpperInvariant();

    private static EventDeletionSearchResult Result(EventDeletionSearchStatus status, string guidance) =>
        new(status, Array.Empty<WorkItem>(), guidance);
}
