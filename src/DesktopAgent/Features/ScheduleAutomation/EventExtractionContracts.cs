using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.ScheduleAutomation;

public sealed record EventExtractionRequest(
    string Text,
    DateTimeOffset CurrentTime,
    string TimeZoneId,
    string? SourceRef = null);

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
}

public interface IEventExtractor
{
    Task<EventExtractionResult> ExtractAsync(
        EventExtractionRequest request,
        CancellationToken cancellationToken = default);
}
