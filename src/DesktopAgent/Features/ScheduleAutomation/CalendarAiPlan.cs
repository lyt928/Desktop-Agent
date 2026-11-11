using System;
using System.Globalization;
using System.Text.Json.Serialization;

namespace DesktopAgent.Features.ScheduleAutomation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CalendarAiPlan(
    [property: JsonRequired] string Action,
    [property: JsonRequired] string? Title,
    [property: JsonRequired] string? Date,
    [property: JsonRequired] string? Time,
    [property: JsonRequired] string? EndTime,
    [property: JsonRequired] bool? AllDay,
    [property: JsonRequired] string? Location,
    [property: JsonRequired] string? TargetTitle,
    [property: JsonRequired] string? TargetDate,
    [property: JsonRequired] string? TargetTime,
    [property: JsonRequired] bool UseLast,
    [property: JsonRequired] string Guidance,
    string? TargetId = null,
    string AnswerStyle = "conversation",
    string[]? AnswerEventIds = null)
{
    // Deletion has selectors, not replacement values. Accept equivalent field placement
    // without discarding conflicting conditions or allowing an unfiltered operation.
    internal CalendarAiPlan NormalizeDeletion()
    {
        if (Action != "delete") return this;
        if ((Title is not null && TargetTitle is not null && Title != TargetTitle) ||
            (Date is not null && TargetDate is not null && Date != TargetDate) ||
            (Time is not null && TargetTime is not null && Time != TargetTime)) return this;
        return this with
        {
            TargetTitle = TargetTitle ?? Title,
            TargetDate = TargetDate ?? Date,
            TargetTime = TargetTime ?? Time,
            Title = null, Date = null, Time = null,
            // Some models fill this optional creation flag with false for all actions.
            AllDay = AllDay == false ? null : AllDay
        };
    }

    internal bool Valid()
    {
        if (AnswerStyle is not ("conversation" or "schedule_list")) return false;
        // Read-only list rendering uses live IDs, not model prose or mutation fields.
        // In particular guidance may be empty because the app builds the whole list.
        if (AnswerStyle == "schedule_list") return Action == "answer" && AnswerEventIds is { Length: <= 120 } &&
            System.Linq.Enumerable.All(AnswerEventIds, value => Guid.TryParse(value, out var eventId) && eventId != Guid.Empty);
        if (AnswerEventIds is { Length: > 0 }) return false;
        // These actions never reach CRUD. Validate their answer instead of unrelated
        // unused title/date/time fields that a model may fill with empty strings.
        if (Action is "answer" or "needs_input") return !string.IsNullOrWhiteSpace(Guidance) && Guidance.Length <= 4000;
        if (Action is not ("create" or "update" or "delete" or "needs_input" or "answer") || string.IsNullOrWhiteSpace(Guidance) || Guidance.Length > 4000 ||
            Title is { Length: > 240 } || TargetTitle is { Length: > 240 } || Location is { Length: > 500 } ||
            (Title is not null && string.IsNullOrWhiteSpace(Title)) ||
            (TargetTitle is not null && !System.Linq.Enumerable.Any(TargetTitle, char.IsLetterOrDigit))) return false;
        if ((Date is not null && !TryDate(Date, out _)) || (TargetDate is not null && !TryDate(TargetDate, out _)) ||
            (Time is not null && !TryTime(Time, out _)) || (EndTime is not null && !TryTime(EndTime, out _)) ||
            (TargetTime is not null && !TryTime(TargetTime, out _))) return false;
        if (TargetId is not null && (!Guid.TryParse(TargetId, out var id) || id == Guid.Empty)) return false;
        if (Action == "create") return !UseLast && TargetTitle is null && TargetDate is null && TargetTime is null &&
            TargetId is null && Title is not null && Date is not null && AllDay is not null &&
            (AllDay.Value ? Time is null && EndTime is null : Time is not null && (EndTime is null || string.CompareOrdinal(Time, EndTime) < 0));
        if (!UseLast && TargetId is null && TargetTitle is null && TargetDate is null) return false;
        if (Action == "delete") return Title is null && Date is null && Time is null && EndTime is null && AllDay is null && Location is null;
        return (Title is not null || Date is not null || Time is not null || EndTime is not null || AllDay is not null || Location is not null) &&
            !(AllDay == true && (Time is not null || EndTime is not null));
    }

    internal static bool TryDate(string text, out DateOnly value) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    internal static bool TryTime(string text, out TimeOnly value) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
}
