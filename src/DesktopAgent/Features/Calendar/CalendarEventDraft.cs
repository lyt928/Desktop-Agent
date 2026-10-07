using System;

namespace DesktopAgent.Features.Calendar;

/// <summary>
/// A one-time, timed calendar event awaiting the user's confirmation.
/// This model does not persist or transmit event data.
/// </summary>
public sealed record CalendarEventDraft
{
    private CalendarEventDraft(
        string summary,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        string? description,
        string? location)
    {
        Summary = summary;
        StartAt = startAt;
        EndAt = endAt;
        Description = NormalizeOptionalText(description);
        Location = NormalizeOptionalText(location);
    }

    public string Summary { get; }

    /// <summary>An absolute start instant that retains its UTC offset.</summary>
    public DateTimeOffset StartAt { get; }

    /// <summary>An absolute end instant that retains its UTC offset.</summary>
    public DateTimeOffset EndAt { get; }

    public string? Description { get; }

    public string? Location { get; }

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
            summary.Trim(),
            startAt,
            endAt,
            description,
            location);
        error = CalendarEventDraftError.None;
        return true;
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
    EndMustFollowStart
}
