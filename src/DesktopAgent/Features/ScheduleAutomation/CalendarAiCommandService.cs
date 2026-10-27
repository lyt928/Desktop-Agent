using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed record CalendarAiAction(Guid Id, string Kind, WorkItem? Expected, WorkItem? Proposed, string Guidance);
internal sealed record CalendarAiPrepared(CalendarAiAction? Action, IReadOnlyList<WorkItem> Candidates, string Guidance);
internal sealed record CalendarAiApplied(bool Success, string Message);

internal sealed class CalendarAiCommandService(IWorkItemProvider provider)
{
    private Guid? lastItemId;
    private readonly HashSet<Guid> knownItems = new();
    private int contextVersion;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<Guid, CalendarAiApplied> completed = new();
    private static TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul");

    internal void ResetContext() { lock (knownItems) { contextVersion++; lastItemId = null; knownItems.Clear(); } }

    internal async Task<string> QueryAsync(string arguments, CancellationToken stop)
    {
        int version;
        lock (knownItems) version = contextVersion;
        using var json = JsonDocument.Parse(arguments);
        var root = json.RootElement;
        var names = root.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Length != 3 || names.Distinct().Count() != 3 || names.Any(n => n is not ("startDate" or "endDateExclusive" or "title")))
            throw new CalendarAiException("일정 조회 조건을 확인하지 못했습니다.");
        string? startText = root.GetProperty("startDate").GetString();
        string? endText = root.GetProperty("endDateExclusive").GetString();
        string? title = root.GetProperty("title").GetString();
        DateOnly? start = null, end = null;
        if (startText is not null) { if (!CalendarAiPlan.TryDate(startText, out var date)) throw new CalendarAiException("조회 시작 날짜가 올바르지 않습니다."); start = date; }
        if (endText is not null) { if (!CalendarAiPlan.TryDate(endText, out var date)) throw new CalendarAiException("조회 종료 날짜가 올바르지 않습니다."); end = date; }
        if ((start is not null && end is not null && end <= start) || title is { Length: > 240 })
            throw new CalendarAiException("일정 조회 범위가 올바르지 않습니다.");
        var items = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Event, StartDate = start,
            EndDateExclusive = end, TimeZoneId = "Asia/Seoul" }, stop).ConfigureAwait(false);
        var matches = items.Where(i => i.Status == WorkItemStatus.Confirmed &&
            (string.IsNullOrWhiteSpace(title) || Normalize(i.Title).Contains(Normalize(title), StringComparison.Ordinal)))
            .OrderBy(LocalDate).ThenBy(i => i.StartAt).Take(41).ToArray();
        var shown = matches.Take(40).ToArray();
        // Bound the ID capability set as well as the wire payload.
        lock (knownItems)
        {
            stop.ThrowIfCancellationRequested();
            if (version != contextVersion) throw new OperationCanceledException(stop);
            if (knownItems.Count + shown.Length > 200) knownItems.Clear();
            foreach (var item in shown) knownItems.Add(item.Id);
        }
        return JsonSerializer.Serialize(new
        {
            startDate = startText, endDateExclusive = endText, truncated = matches.Length > 40,
            note = "Live stored events only. Recurring series are shown at their stored original date; occurrences are not expanded. If truncated, narrow the query; never claim the list is complete.",
            events = shown.Select(CalendarAiContext.Event)
        });
    }

    internal async Task<CalendarAiPrepared> PrepareAsync(CalendarAiPlan plan, DateTimeOffset now, CancellationToken stop = default)
    {
        if (!plan.Valid()) return Empty("AI 일정 조건을 확인하지 못했습니다. 다시 입력해 주세요.");
        if (plan.Action is "needs_input" or "answer") return Empty(plan.Guidance);
        if (plan.Action == "create")
        {
            if (!CalendarEventDraft.TryCreate(plan.Title, DateOnly.ParseExact(plan.Date!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                ParseTime(plan.Time), ParseTime(plan.EndTime), "Asia/Seoul", Guid.NewGuid().ToString("N"), out var draft, out _, location: plan.Location))
                return Empty("날짜나 시작·종료 시각을 확인해 주세요.");
            var item = new WorkItem
            {
                Type = WorkItemType.Event, Title = draft!.Summary, AllDay = draft.AllDay,
                StartAt = draft.StartAt, EndAt = draft.EndAt,
                StartDate = draft.AllDay ? draft.Date : null,
                EndDateExclusive = draft.AllDay ? draft.Date.AddDays(1) : null,
                TimeZoneId = draft.TimeZoneId, Location = draft.Location, Source = WorkItemSource.Chat,
                CreatedAt = now, UpdatedAt = now
            }.NormalizeAndValidate();
            return new(new(Guid.NewGuid(), "create", null, item, plan.Guidance), Array.Empty<WorkItem>(), plan.Guidance);
        }
        lock (knownItems)
            if (plan.TargetId is not null && !knownItems.Contains(Guid.Parse(plan.TargetId)))
                return Empty("일정을 다시 조회한 뒤 변경해 주세요. 이전 참조를 확인할 수 없습니다.");
        var items = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Event }, stop).ConfigureAwait(false);
        var candidates = items.Where(item => item.Status == WorkItemStatus.Confirmed &&
            (!plan.UseLast || (lastItemId is not null && item.Id == lastItemId)) && Matches(item, plan)).ToArray();
        lock (knownItems)
            foreach (var item in candidates.Take(8)) knownItems.Add(item.Id);
        if (candidates.Length == 0) return Empty(plan.UseLast && lastItemId is null ? "이 대화에서 방금 저장한 일정이 없습니다. 날짜와 제목을 알려 주세요." : "조건에 맞는 일정을 찾지 못했어요. 날짜와 제목을 더 구체적으로 알려 주세요.");
        if (candidates.Length > 8) return Empty("일정이 너무 많습니다. 날짜와 제목을 더 구체적으로 알려 주세요.");
        if (candidates.Length > 1) return new(null, candidates, "변경할 일정을 하나 선택해 주세요.");
        return PrepareTarget(plan, candidates[0]);
    }

    internal CalendarAiPrepared PrepareTarget(CalendarAiPlan plan, WorkItem item)
    {
        if (!plan.Valid() || item.Type != WorkItemType.Event || item.Status != WorkItemStatus.Confirmed || !Matches(item, plan))
            return Empty("일정 대상이 요청 조건과 다릅니다. 다시 입력해 주세요.");
        if (!string.IsNullOrWhiteSpace(item.RecurrenceRule)) return Empty("반복 일정은 캘린더에서 반복 범위를 확인한 뒤 변경해 주세요.");
        if (plan.Action == "delete") return new(new(Guid.NewGuid(), "delete", item, null, plan.Guidance), Array.Empty<WorkItem>(), plan.Guidance);
        if (plan.Action != "update") return Empty("허용되지 않은 일정 작업입니다.");
        try
        {
            WorkItem next = Patch(item, plan);
            return new(new(Guid.NewGuid(), "update", item, next, plan.Guidance), Array.Empty<WorkItem>(), plan.Guidance);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        { return Empty("변경할 날짜·시각이 올바르지 않습니다. 종일 일정을 시간 일정으로 바꿀 때는 시작 시각도 알려 주세요."); }
    }

    internal async Task<CalendarAiApplied> ApplyAsync(CalendarAiAction action, CancellationToken stop = default)
    {
        await gate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            if (completed.TryGetValue(action.Id, out var prior)) return prior;
            bool success;
            if (action.Kind == "create" && action.Expected is null && action.Proposed is { Type: WorkItemType.Event } proposed)
            {
                WorkItem? current = await provider.GetAsync(proposed.Id, stop).ConfigureAwait(false);
                if (current is null) await provider.CreateAsync(proposed, stop).ConfigureAwait(false);
                success = MatchesSaved(await provider.GetAsync(proposed.Id, stop).ConfigureAwait(false), proposed);
            }
            else if (provider is IConditionalWorkItemProvider conditional && action.Expected is { } expected &&
                     expected.Type == WorkItemType.Event && string.IsNullOrWhiteSpace(expected.RecurrenceRule))
            {
                success = action.Kind switch
                {
                    "delete" when action.Proposed is null => await conditional.DeleteIfUnchangedAsync(expected, stop).ConfigureAwait(false),
                    "update" when action.Proposed is { } next && next.Id == expected.Id => await conditional.UpdateIfUnchangedAsync(expected, next, stop).ConfigureAwait(false),
                    _ => false
                };
                if (success)
                {
                    WorkItem? actual = await provider.GetAsync(expected.Id, stop).ConfigureAwait(false);
                    success = action.Kind == "delete" ? actual is null : MatchesSaved(actual, action.Proposed!);
                }
            }
            else success = false;
            string verb = action.Kind switch { "create" => "등록", "update" => "수정", _ => "삭제" };
            var result = new CalendarAiApplied(success, success ? $"일정을 {verb}했습니다." : "확인하는 동안 일정이 바뀌었거나 결과를 확인할 수 없습니다. 캘린더를 확인한 뒤 다시 요청해 주세요.");
            if (success)
            {
                completed[action.Id] = result;
                lastItemId = action.Kind == "delete" ? null : action.Proposed!.Id;
                lock (knownItems)
                {
                    if (action.Proposed is not null) knownItems.Add(action.Proposed.Id);
                    if (action.Kind == "delete" && action.Expected is not null) knownItems.Remove(action.Expected.Id);
                }
            }
            return result;
        }
        finally { gate.Release(); }
    }

    private static WorkItem Patch(WorkItem item, CalendarAiPlan plan)
    {
        DateOnly date = plan.Date is null ? LocalDate(item) : DateOnly.ParseExact(plan.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool allDay = plan.AllDay ?? (plan.Time is null ? item.AllDay : false);
        var next = item with { Title = plan.Title ?? item.Title, Location = plan.Location ?? item.Location };
        bool timingChanged = plan.Date is not null || plan.Time is not null || plan.EndTime is not null || plan.AllDay is not null;
        if (!timingChanged) return next.NormalizeAndValidate();
        if (allDay)
        {
            if (plan.Time is not null || plan.EndTime is not null) throw new ArgumentException();
            int days = item.AllDay ? item.EndDateExclusive!.Value.DayNumber - item.StartDate!.Value.DayNumber : 1;
            return (next with { AllDay = true, StartDate = date, EndDateExclusive = date.AddDays(days),
                StartAt = null, EndAt = null, RemindAt = null, TimeZoneId = "Asia/Seoul" }).NormalizeAndValidate();
        }
        TimeOnly? time = ParseTime(plan.Time) ?? (item.StartAt is DateTimeOffset oldStart ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(oldStart, Zone).DateTime) : null);
        if (time is null || !CalendarEventDraft.TryCreate(next.Title, date, time, ParseTime(plan.EndTime), "Asia/Seoul", "patch", out var draft, out _))
            throw new ArgumentException();
        DateTimeOffset start = draft!.StartAt!.Value;
        DateTimeOffset? end = plan.EndTime is not null ? draft.EndAt : item.EndAt is not null && item.StartAt is not null ? start + (item.EndAt.Value - item.StartAt.Value) : null;
        DateTimeOffset? reminder = item.RemindAt is not null && item.StartAt is not null ? item.RemindAt.Value + (start - item.StartAt.Value) : null;
        return (next with { AllDay = false, StartDate = null, EndDateExclusive = null, StartAt = start, EndAt = end,
            RemindAt = reminder, TimeZoneId = "Asia/Seoul" }).NormalizeAndValidate();
    }

    private static bool Matches(WorkItem item, CalendarAiPlan plan) =>
        (plan.TargetId is null || item.Id == Guid.Parse(plan.TargetId)) &&
        (plan.TargetTitle is null || Normalize(item.Title).Contains(Normalize(plan.TargetTitle), StringComparison.Ordinal)) &&
        (plan.TargetDate is null || LocalDate(item) == DateOnly.ParseExact(plan.TargetDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)) &&
        (plan.TargetTime is null || (!item.AllDay && item.StartAt is { } start && TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, Zone).DateTime) == ParseTime(plan.TargetTime)));
    private static DateOnly LocalDate(WorkItem item) => item.AllDay ? item.StartDate!.Value : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartAt!.Value, Zone).DateTime);
    private static string Normalize(string value) => Regex.Replace(value, @"[\s\p{P}\p{S}]+", "").ToUpperInvariant();
    private static TimeOnly? ParseTime(string? text) => text is null ? null : TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture);
    private static bool MatchesSaved(WorkItem? actual, WorkItem proposed) => actual is not null && (actual with { UpdatedAt = proposed.UpdatedAt }) == proposed;
    private static CalendarAiPrepared Empty(string guidance) => new(null, Array.Empty<WorkItem>(), guidance);
}
