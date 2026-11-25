using System;

namespace DesktopAgent.Common.Events;

public enum WorkItemType
{
    Event,
    Todo,
    Memo
}

public enum WorkItemStatus
{
    Pending,
    Confirmed,
    Done,
    Cancelled
}

public enum WorkItemSource
{
    Manual,
    Chat,
    Voice,
    Meeting,
    Clipboard,
    Email
}

/// <summary>
/// Shared local record for calendar events, todos, and short notes.
/// Timed values are normalized to UTC by the provider. All-day events use date-only values.
/// </summary>
public sealed record WorkItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required WorkItemType Type { get; init; }
    public required string Title { get; init; }
    public string? Body { get; init; }

    /// <summary>Start instant for timed items. Stored and returned in UTC.</summary>
    public DateTimeOffset? StartAt { get; init; }

    /// <summary>Exclusive end instant for timed events; null represents a point event.</summary>
    public DateTimeOffset? EndAt { get; init; }

    public bool AllDay { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDateExclusive { get; init; }

    /// <summary>Original time zone identifier used to interpret local times and recurrence.</summary>
    public string? TimeZoneId { get; init; }

    /// <summary>Todo due instant, stored in UTC. Mutually exclusive with DueDate.</summary>
    public DateTimeOffset? DueAt { get; init; }
    public DateOnly? DueDate { get; init; }

    public string? Location { get; init; }
    public string? RecurrenceRule { get; init; }
    public WorkItemStatus Status { get; init; } = WorkItemStatus.Confirmed;
    public WorkItemSource Source { get; init; } = WorkItemSource.Manual;
    public DateTimeOffset? RemindAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    internal WorkItem NormalizeAndValidate()
    {
        if (Id == Guid.Empty)
            throw new ArgumentException("A work item must have a non-empty ID.", nameof(Id));
        if (!Enum.IsDefined(Type))
            throw new ArgumentOutOfRangeException(nameof(Type));
        if (!Enum.IsDefined(Status))
            throw new ArgumentOutOfRangeException(nameof(Status));
        if (!Enum.IsDefined(Source))
            throw new ArgumentOutOfRangeException(nameof(Source));
        if (string.IsNullOrWhiteSpace(Title))
            throw new ArgumentException("A work item title is required.", nameof(Title));
        if (DueAt is not null && DueDate is not null)
            throw new ArgumentException("A todo can have either a timed due value or a date-only due value.");
        if (Type != WorkItemType.Todo && (DueAt is not null || DueDate is not null))
            throw new ArgumentException("Only todos can have a due value.");

        if (AllDay)
        {
            if (Type != WorkItemType.Event)
                throw new ArgumentException("Only events can use an all-day date range.");
            if (StartDate is null || EndDateExclusive is null || EndDateExclusive <= StartDate)
                throw new ArgumentException("An all-day event needs a valid date range with an exclusive end date.");
            if (StartAt is not null || EndAt is not null)
                throw new ArgumentException("All-day events use date-only values, not UTC instants.");
        }
        else
        {
            if (StartDate is not null || EndDateExclusive is not null)
                throw new ArgumentException("Date-only event values require AllDay to be true.");
            if (Type == WorkItemType.Event && StartAt is null)
                throw new ArgumentException("An event needs a timed start or an all-day date range.");
            if (EndAt is not null && StartAt is null)
                throw new ArgumentException("An end instant requires a start instant.");
            if (EndAt is not null && EndAt <= StartAt)
                throw new ArgumentException("The end instant must be later than the start instant.");
        }

        if (!string.IsNullOrWhiteSpace(RecurrenceRule) && StartAt is null && StartDate is null)
            throw new ArgumentException("A recurring item needs a start value.");

        return this with
        {
            Title = Title.Trim(),
            Body = NormalizeOptional(Body),
            StartAt = StartAt?.ToUniversalTime(),
            EndAt = EndAt?.ToUniversalTime(),
            TimeZoneId = NormalizeOptional(TimeZoneId),
            DueAt = DueAt?.ToUniversalTime(),
            Location = NormalizeOptional(Location),
            RecurrenceRule = NormalizeOptional(RecurrenceRule),
            RemindAt = RemindAt?.ToUniversalTime(),
            CreatedAt = CreatedAt.ToUniversalTime(),
            UpdatedAt = UpdatedAt.ToUniversalTime()
        };
    }

    private static string? NormalizeOptional(string? value)
    {
        string? normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }
}

/// <summary>A date-based query range. EndDateExclusive follows iCalendar's all-day end convention.</summary>
public sealed record WorkItemQuery
{
    public WorkItemType? Type { get; init; }
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDateExclusive { get; init; }
    public string? TimeZoneId { get; init; }
    public bool IncludeUnscheduled { get; init; }

    internal (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetUtcRange()
    {
        if (StartDate is null && EndDateExclusive is null)
            return (DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        if (StartDate is not null && EndDateExclusive is not null && EndDateExclusive <= StartDate)
            throw new ArgumentException("The query end date must be later than its start date.");

        TimeZoneInfo timeZone = TimeZoneId is null
            ? TimeZoneInfo.Local
            : TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

        DateTimeOffset startUtc = StartDate is null
            ? DateTimeOffset.MinValue
            : ToUtcMidnight(StartDate.Value, timeZone);
        DateTimeOffset endUtc = EndDateExclusive is null
            ? DateTimeOffset.MaxValue
            : ToUtcMidnight(EndDateExclusive.Value, timeZone);
        return (startUtc, endUtc);
    }

    internal bool Includes(WorkItem item, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        if (StartDate is null && EndDateExclusive is null)
            return true;

        if (item.AllDay && item.StartDate is not null && item.EndDateExclusive is not null)
        {
            bool startsBeforeEnd = EndDateExclusive is null || item.StartDate < EndDateExclusive;
            bool endsAfterStart = StartDate is null || item.EndDateExclusive > StartDate;
            return startsBeforeEnd && endsAfterStart;
        }

        // A converted calendar event may retain its start for recurrence, but the
        // Todo's deadline is the date that must make it appear in calendar queries.
        if (item.Type == WorkItemType.Todo)
        {
            if (item.DueAt is not null)
                return item.DueAt >= startUtc && item.DueAt < endUtc;
            if (item.DueDate is not null)
                return (StartDate is null || item.DueDate >= StartDate) &&
                       (EndDateExclusive is null || item.DueDate < EndDateExclusive);
            return IncludeUnscheduled;
        }

        if (item.StartAt is not null)
        {
            DateTimeOffset itemEnd = item.EndAt ?? item.StartAt.Value;
            return item.EndAt is null
                ? item.StartAt >= startUtc && item.StartAt < endUtc
                : item.StartAt < endUtc && itemEnd > startUtc;
        }

        return IncludeUnscheduled;
    }

    private static DateTimeOffset ToUtcMidnight(DateOnly date, TimeZoneInfo timeZone)
    {
        DateTime localMidnight = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(localMidnight, timeZone);
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }
}
