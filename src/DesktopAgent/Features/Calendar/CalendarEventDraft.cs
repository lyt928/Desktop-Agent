using System;

namespace DesktopAgent.Features.Calendar;

/// <summary>A local, one-off calendar candidate that is not saved until the user confirms it.</summary>
public sealed record CalendarEventDraft
{
    private CalendarEventDraft(
        string summary,
        DateOnly date,
        TimeOnly? startTime,
        TimeOnly? endTime,
        string timeZoneId,
        string sourceRef,
        string? description,
        string? location,
        DateTimeOffset? startAtOverride = null,
        DateTimeOffset? endAtOverride = null)
    {
        Summary = summary;
        Date = date;
        StartTime = startTime;
        EndTime = endTime;
        TimeZoneId = timeZoneId;
        SourceRef = sourceRef;
        Description = NormalizeOptionalText(description);
        Location = NormalizeOptionalText(location);
        StartAt = startAtOverride ?? Resolve(date, startTime, timeZoneId);
        EndAt = endAtOverride ?? Resolve(date, endTime, timeZoneId);
    }

    public string Summary { get; }
    public DateOnly Date { get; }
    public TimeOnly? StartTime { get; }
    public TimeOnly? EndTime { get; }
    public string TimeZoneId { get; }
    public string SourceRef { get; }
    public bool AllDay => StartTime is null;
    public DateTimeOffset? StartAt { get; }
    public DateTimeOffset? EndAt { get; }
    public string? Description { get; }
    public string? Location { get; }

    public static bool TryCreate(
        string? summary,
        DateOnly date,
        TimeOnly? startTime,
        TimeOnly? endTime,
        string timeZoneId,
        string sourceRef,
        out CalendarEventDraft? draft,
        out CalendarEventDraftError error,
        string? description = null,
        string? location = null)
    {
        draft = null;
        if (string.IsNullOrWhiteSpace(summary))
        {
            error = CalendarEventDraftError.MissingSummary;
            return false;
        }

        if (startTime is null && endTime is not null)
        {
            error = CalendarEventDraftError.StartTimeRequired;
            return false;
        }

        if (startTime is not null && endTime is not null && endTime <= startTime)
        {
            error = CalendarEventDraftError.EndMustFollowStart;
            return false;
        }

        if (!TryGetTimeZone(timeZoneId, out var zone))
        {
            error = CalendarEventDraftError.InvalidTimeZone;
            return false;
        }

        if ((startTime is not null && !CanResolve(date, startTime.Value, zone)) ||
            (endTime is not null && !CanResolve(date, endTime.Value, zone)))
        {
            error = CalendarEventDraftError.InvalidLocalTime;
            return false;
        }

        draft = new CalendarEventDraft(
            summary.Trim(), date, startTime, endTime, zone.Id,
            string.IsNullOrWhiteSpace(sourceRef) ? Guid.NewGuid().ToString("N") : sourceRef.Trim(),
            description, location);
        error = CalendarEventDraftError.None;
        return true;
    }

    // Kept for callers that already have fully resolved instants.
    public static bool TryCreate(
        string? summary,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        out CalendarEventDraft? draft,
        out CalendarEventDraftError error,
        string? description = null,
        string? location = null)
    {
        draft = null;
        if (string.IsNullOrWhiteSpace(summary))
        {
            error = CalendarEventDraftError.MissingSummary;
            return false;
        }

        if (endAt <= startAt)
        {
            error = CalendarEventDraftError.EndMustFollowStart;
            return false;
        }

        draft = new CalendarEventDraft(
            summary.Trim(), DateOnly.FromDateTime(startAt.DateTime),
            TimeOnly.FromDateTime(startAt.DateTime), TimeOnly.FromDateTime(endAt.DateTime),
            TimeZoneInfo.Local.Id, Guid.NewGuid().ToString("N"), description, location,
            startAt, endAt);
        error = CalendarEventDraftError.None;
        return true;
    }

    internal static bool TryGetTimeZone(string? id, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(id)) return false;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
            return true;
        }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
    }

    internal static bool CanResolve(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        return DesktopAgent.Common.Events.LocalTimeResolver.Resolve(local, zone, out _) == DesktopAgent.Common.Events.LocalTimeResolution.Success;
    }

    private static DateTimeOffset? Resolve(DateOnly date, TimeOnly? time, string zoneId)
    {
        if (time is null || !TryGetTimeZone(zoneId, out var zone)) return null;
        var local = DateTime.SpecifyKind(date.ToDateTime(time.Value), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static string? NormalizeOptionalText(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }
}

public enum CalendarEventDraftError
{
    None,
    MissingSummary,
    StartTimeRequired,
    EndMustFollowStart,
    InvalidTimeZone,
    InvalidLocalTime
}
