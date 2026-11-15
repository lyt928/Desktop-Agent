using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Campus;

internal sealed record AnnouncementSource(string Subject, string Format, string Requirements,
    string OriginalText, DateOnly? StartDate, string? StartTime);

internal static class AnnouncementImport
{
    private const string Prefix = "campus-announcement:v1\n";
    // Todo kinds go to Todo; an event card goes to the calendar (SaveEventAsync).
    public static Task<Guid> SaveAnyAsync(LocalProvider provider, AnnouncementDraft draft) =>
        draft.Kind == AnnouncementKind.Event ? SaveEventAsync(provider, draft) : SaveAsync(provider, draft);

    /// <summary>
    /// 7-3b: a meeting sentence sent from the recording window keeps its source (Meeting / Voice) and a stable id
    /// derived from its source reference, as the chat registration did. Notices use the defaults above.
    /// </summary>
    public static Task<Guid> SaveAnyAsync(LocalProvider provider, AnnouncementDraft draft, WorkItemSource source, Guid id) =>
        draft.Kind == AnnouncementKind.Event ? SaveEventAsync(provider, draft, source, id) : SaveAsync(provider, draft, source, id);

    public static Task<Guid> SaveAsync(LocalProvider provider, AnnouncementDraft draft) => SaveAsync(provider, draft, WorkItemSource.Clipboard, Guid.NewGuid());

    private static async Task<Guid> SaveAsync(LocalProvider provider, AnnouncementDraft draft, WorkItemSource itemSource, Guid id)
    {
        // A plain todo may have no date; a deadline todo needs its due date.
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 200 ||
            (draft.DueDate is null && (draft.Kind != AnnouncementKind.Todo || draft.DueTime is not null)) ||
            draft.Requirements.Length > 8000 || draft.OriginalText.Length > 8000 || draft.Subject.Length > 120 || draft.Format.Length > 120)
            throw new ArgumentException("과제명과 마감일을 확인해 주세요. 긴 내용은 8,000자 이내로 줄여 주세요.");
        if (draft.StartDate is not null && (draft.DueDate is null || draft.StartDate.Value.Date > draft.DueDate.Value.Date))
            throw new ArgumentException("시작일은 마감일보다 늦을 수 없어요.");
        if (draft.StartTime is not null && draft.StartDate is null)
            throw new ArgumentException("시작 시각을 쓰려면 시작일을 선택해 주세요.");
        if (draft.StartDate?.Date == draft.DueDate?.Date && draft.StartTime is string startTime &&
            draft.DueTime is string dueTime && string.CompareOrdinal(startTime, dueTime) > 0)
            throw new ArgumentException("시작 시각은 마감 시각보다 늦을 수 없어요.");
        var todo = new TodoItem { Id = id, Title = draft.Subject.Length == 0 ? draft.Title.Trim() : $"{draft.Subject.Trim()} · {draft.Title.Trim()}" };
        TodoSchedule.Apply(todo, draft.DueDate, draft.DueTime, draft.DueTime is not null, 10, TimeZoneInfo.Local);
        var source = new AnnouncementSource(draft.Subject.Trim(), draft.Format.Trim(), draft.Requirements.Trim(), draft.OriginalText.Trim(),
            draft.StartDate is DateTime startDate ? DateOnly.FromDateTime(startDate) : null, draft.StartTime);
        var item = new WorkItem { Id = id, Type = WorkItemType.Todo, Title = todo.Title,
            DueDate = todo.DueDate is DateTime day ? DateOnly.FromDateTime(day) : null,
            DueAt = todo.DueAt, RemindAt = todo.RemindAt, TimeZoneId = todo.TimeZoneId,
            Status = todo.ReminderEnabled ? WorkItemStatus.Confirmed : WorkItemStatus.Pending,
            Source = itemSource, Body = Prefix + JsonSerializer.Serialize(source) };
        try { await TodoView.SaveChatTodoAsync(provider, item); }
        catch
        {
            // The database may have committed before the open Todo window failed to refresh.
            try { if (await provider.GetAsync(id) is not null) return id; }
            catch { /* Preserve the original save error if the database cannot be checked. */ }
            throw;
        }
        return id;
    }

    // Same rules as the calendar editor: a timed event (optional end, 10-minute reminder) or an all-day range.
    public static Task<Guid> SaveEventAsync(LocalProvider provider, AnnouncementDraft draft) => SaveEventAsync(provider, draft, WorkItemSource.Clipboard, Guid.NewGuid());

    private static async Task<Guid> SaveEventAsync(LocalProvider provider, AnnouncementDraft draft, WorkItemSource itemSource, Guid id)
    {
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 200 || draft.StartDate is null ||
            draft.Requirements.Length > 8000 || draft.Subject.Length > 120 || draft.Location.Length > 200)
            throw new ArgumentException("일정 이름과 시작일을 확인해 주세요.");
        var zone = TimeZoneInfo.Local;
        DateOnly startDate = DateOnly.FromDateTime(draft.StartDate.Value);
        DateOnly endDate = draft.DueDate is DateTime due ? DateOnly.FromDateTime(due) : startDate;
        if (endDate < startDate) throw new ArgumentException("종료일은 시작일보다 빠를 수 없어요.");
        if (draft.StartTime is null && draft.DueTime is not null) throw new ArgumentException("종료 시각을 쓰려면 시작 시각을 적어 주세요.");
        string title = draft.Subject.Trim().Length == 0 ? draft.Title.Trim() : $"{draft.Subject.Trim()} · {draft.Title.Trim()}";
        var item = new WorkItem { Id = id, Type = WorkItemType.Event, Title = title,
            Location = draft.Location.Trim(), Body = draft.Requirements.Trim(), TimeZoneId = zone.Id,
            Source = itemSource, Status = WorkItemStatus.Confirmed };
        if (draft.StartTime is null)
            item = item with { AllDay = true, StartDate = startDate, EndDateExclusive = endDate.AddDays(1) };
        else
        {
            var startAt = Instant(startDate, draft.StartTime, zone, "시작");
            DateTimeOffset? endAt = draft.DueTime is null ? null : Instant(endDate, draft.DueTime, zone, "종료");
            if (endAt <= startAt) throw new ArgumentException("종료 시각은 시작 시각보다 뒤여야 해요.");
            item = item with { StartAt = startAt, EndAt = endAt, RemindAt = startAt.AddMinutes(-10) };
        }
        await provider.CreateAsync(item);
        return item.Id;
    }

    private static DateTimeOffset Instant(DateOnly date, string time, TimeZoneInfo zone, string field)
    {
        if (!TimeOnly.TryParseExact(time.Trim(), "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var clock))
            throw new ArgumentException($"{field} 시각은 24시간제 HH:mm으로 적어 주세요.");
        if (LocalTimeResolver.Resolve(DateTime.SpecifyKind(date.ToDateTime(clock), DateTimeKind.Unspecified), zone, out var instant) != LocalTimeResolution.Success)
            throw new ArgumentException($"{field} 시각이 시간대 전환으로 없거나 두 번 있는 시각이에요.");
        return instant.ToUniversalTime();
    }

    public static AnnouncementSource? ReadSource(WorkItem item)
    {
        if (item.Type != WorkItemType.Todo || item.Body?.StartsWith(Prefix, StringComparison.Ordinal) != true) return null;
        try { return JsonSerializer.Deserialize<AnnouncementSource>(item.Body[Prefix.Length..]); }
        catch (JsonException) { return null; }
    }

    internal static string WriteSource(AnnouncementSource source) => Prefix + JsonSerializer.Serialize(source);

}
