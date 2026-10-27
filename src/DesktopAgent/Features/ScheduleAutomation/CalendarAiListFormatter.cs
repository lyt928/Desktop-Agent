using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DesktopAgent.Features.ScheduleAutomation;

internal static class CalendarAiListFormatter
{
    // Model chooses the relevant records; the app owns layout, dates and weekdays.
    internal static string Format(CalendarAiPlan plan, IReadOnlyList<string> lookups)
    {
        var available = new Dictionary<Guid, JsonElement>();
        bool truncated = false;
        foreach (string lookup in lookups)
        {
            using var json = JsonDocument.Parse(lookup);
            truncated |= json.RootElement.GetProperty("truncated").GetBoolean();
            foreach (var item in json.RootElement.GetProperty("events").EnumerateArray())
                available[item.GetProperty("id").GetGuid()] = item.Clone();
        }
        if (lookups.Count == 0) throw new CalendarAiException("일정 목록을 조회하지 못했어요. 다시 요청해 주세요.");
        var chosen = new List<JsonElement>();
        foreach (Guid id in (plan.AnswerEventIds ?? Array.Empty<string>()).Select(Guid.Parse).Distinct())
        {
            if (!available.TryGetValue(id, out var item))
                throw new CalendarAiException("조회 결과에서 해당 일정을 확인하지 못했어요. 다시 요청해 주세요.");
            chosen.Add(item);
        }
        DateTimeOffset Start(JsonElement item) => item.GetProperty("allDay").GetBoolean()
            ? new DateTimeOffset(DateOnly.ParseExact(item.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(9))
            : DateTimeOffset.Parse(item.GetProperty("start").GetString()!, CultureInfo.InvariantCulture).ToOffset(TimeSpan.FromHours(9));
        string Clean(string? value) => (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        var groups = chosen.OrderBy(Start).GroupBy(i => DateOnly.FromDateTime(Start(i).DateTime));
        string text = string.Join("\n\n", groups.Select(group =>
            group.Key.ToString("M월 d일 (ddd)", CultureInfo.GetCultureInfo("ko-KR")) + "\n" +
            string.Join("\n", group.Select(item => "• " + (item.GetProperty("allDay").GetBoolean() ? "종일" : Start(item).ToString("HH:mm", CultureInfo.InvariantCulture)) +
                " " + Clean(item.GetProperty("title").GetString())))));
        if (text.Length == 0) text = "해당 기간에 등록된 일정이 없어요.";
        if (truncated) text += "\n일부 결과만 조회됐어요. 기간을 좁혀 주세요.";
        if (chosen.Any(i => i.GetProperty("recurring").GetBoolean())) text += "\n반복 일정은 원본 날짜만 표시했어요.";
        return text;
    }
}
