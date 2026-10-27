using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed record CalendarAiMessage(string Role, string Content);

// Calendar-only conversation; never pulls unrelated chat, notes or event bodies.
internal sealed class CalendarAiContext
{
    private readonly List<CalendarAiMessage> messages = new();
    internal IReadOnlyList<CalendarAiMessage> Snapshot() => messages.ToArray();
    internal void Clear() => messages.Clear();
    internal void Add(string role, string content)
    {
        if (role is not ("user" or "assistant")) throw new ArgumentException(nameof(role));
        messages.Add(new(role, content));
        while (messages.Count > 24 || messages.Sum(m => m.Content.Length) > 24000) messages.RemoveAt(0);
    }

    internal static object Event(WorkItem item) => new
    {
        id = item.Id, title = item.Title.Length <= 240 ? item.Title : item.Title[..240],
        dateLabel = (item.StartDate ?? DateOnly.FromDateTime(item.StartAt!.Value.ToOffset(TimeSpan.FromHours(9)).DateTime))
            .ToString("M월 d일 (ddd)", CultureInfo.GetCultureInfo("ko-KR")),
        timeLabel = item.AllDay ? "종일" : item.StartAt!.Value.ToOffset(TimeSpan.FromHours(9)).ToString("HH:mm", CultureInfo.InvariantCulture),
        start = item.StartAt?.ToOffset(TimeSpan.FromHours(9)).ToString("O"),
        end = item.EndAt?.ToOffset(TimeSpan.FromHours(9)).ToString("O"),
        date = item.StartDate?.ToString("yyyy-MM-dd"), endDateExclusive = item.EndDateExclusive?.ToString("yyyy-MM-dd"),
        allDay = item.AllDay, location = item.Location is { Length: > 240 } location ? location[..240] : item.Location,
        recurring = !string.IsNullOrWhiteSpace(item.RecurrenceRule)
    };

    internal void RecordAction(CalendarAiAction action, string status) => Add("assistant", JsonSerializer.Serialize(new
    {
        operation = action.Kind, status,
        before = action.Expected is null ? null : Event(action.Expected),
        after = action.Proposed is null ? null : Event(action.Proposed)
    }));
}
