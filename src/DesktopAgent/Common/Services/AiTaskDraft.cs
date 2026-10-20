using System;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DesktopAgent.Common.Services;

// Data only. No paths, commands, tool names, execution flags, or reminder switches.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiTaskDraft([property: JsonRequired] string Kind, [property: JsonRequired] string Title,
    [property: JsonRequired] string? Date, [property: JsonRequired] string? Time,
    [property: JsonRequired] string? EndTime, [property: JsonRequired] int? Seconds,
    [property: JsonRequired] string? Extension, [property: JsonRequired] string? Category, [property: JsonRequired] string Guidance)
{
    public bool Valid()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > (Kind is "memo" or "answer" ? 8000 : 500) ||
            Guidance is null || Guidance.Length > 1000) return false;
        if (Date is not null && !DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        if (Time is not null && !TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        if (EndTime is not null && !TimeOnly.TryParseExact(EndTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        if (Kind is not ("todo" or "schedule") && (Date is not null || Time is not null || EndTime is not null)) return false;
        if (Kind != "timer" && Seconds is not null || Kind != "file_rule" && (Extension is not null || Category is not null)) return false;
        return Kind switch
        {
            "todo" => EndTime is null && (Time is null || Date is not null),
            "schedule" => Date is not null && Time is not null && EndTime is not null && string.CompareOrdinal(Time, EndTime) < 0,
            "timer" => Seconds is >= 1 and <= 359999,
            "file_rule" => (Extension is null || Regex.IsMatch(Extension, @"^\.[A-Za-z0-9]{1,16}$")) && (Category is null || Category.Length <= 100),
            "memo" or "answer" or "needs_input" => true,
            _ => false
        };
    }
}

public static class TaskAiContract
{
    public const string Scope = "current-chat-text-2026-10-19-v1";
    public static readonly DateTimeOffset ExpiresAt = new(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(9));
    public static bool Allows(AiRequest request) => request.ConsentScopeId == Scope && request.Operation == "task.draft";
}
