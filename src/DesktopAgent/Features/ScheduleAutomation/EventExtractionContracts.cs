using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.ScheduleAutomation;

public sealed record EventExtractionRequest(
    string Text,
    DateTimeOffset CurrentTime,
    string TimeZoneId,
    string? SourceRef = null,
    WorkItemSource Source = WorkItemSource.Chat);

public enum EventExtractionMethod { LocalRules, Ai }

public enum EventExtractionStatus
{
    DraftReady,
    NotFound,
    InvalidDate,
    DateAlreadyPassed,
    InvalidTime,
    InvalidTimeZone
}

public enum EventDraftField
{
    Title,
    Date,
    Time,
    Meridiem,
    EndTime,
    Recurrence
}

public sealed record EventExtractionResult(
    EventExtractionStatus Status,
    CalendarEventDraft? Draft,
    IReadOnlyList<EventDraftField> UncertainFields,
    string Guidance)
{
    public bool NeedsManualInput => Draft is null;
    public WorkItemSource Source { get; init; } = WorkItemSource.Chat;
    public EventExtractionMethod Method { get; init; } = EventExtractionMethod.LocalRules;
    public DateTimeOffset? ReferenceTime { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<Task>? RevalidateSource { get; init; }
}

public interface IEventExtractor
{
    Task<EventExtractionResult> ExtractAsync(
        EventExtractionRequest request,
        CancellationToken cancellationToken = default);
}
