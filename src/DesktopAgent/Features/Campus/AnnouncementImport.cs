using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Campus;

internal sealed record AnnouncementDraft(string Subject, string Title, DateTime? DueDate,
    string? DueTime, string Format, string Requirements, string OriginalText)
{
    public DateTime? StartDate { get; init; }
    public string? StartTime { get; init; }
}

internal static class AnnouncementParser
{
    private static readonly Regex Date = new(@"(?<!\d)(?:(?<y>20\d{2})\s*(?:년\s*|[-./])\s*)?(?<m>\d{1,2})\s*(?:월\s*|[-./])\s*(?<d>\d{1,2})\s*일?(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Time = new(@"(?<meridiem>오전|오후)?\s*(?<hour>\d{1,2})\s*시(?:\s*(?<minute>\d{1,2})\s*분?)?|(?<!\d)(?<hour24>\d{1,2}):(?<minute24>\d{2})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Format = new(@"(?<![a-z])(?:pdf|pptx?|docx?|hwp|hwpx|zip)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Section = new(@"^\s*(?:\*\*)?\s*(?<name>(?:중간|기말)?\s*(?:시험|고사|과제|숙제|보고서|발표))\s*(?:\*\*)?\s*[:：]\s*(?:\*\*)?\s*$", RegexOptions.Compiled);
    private static readonly Regex BookSubject = new(@"[<〈]\s*(?<name>[^<>〈〉\r\n]{2,40})\s*[>〉]\s*(?:교재|책|뒤\s*워크북)", RegexOptions.Compiled);

    public static AnnouncementDraft Parse(string text)
    {
        var drafts = ParseAll(text);
        return drafts.FirstOrDefault(d => !d.Title.Contains("시험") && !d.Title.Contains("고사")) ?? drafts[0];
    }

    public static System.Collections.Generic.IReadOnlyList<AnnouncementDraft> ParseAll(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("공지 내용을 입력해 주세요.");
        if (text.Length > 8000) throw new ArgumentException("공지 내용은 8,000자 이내로 입력해 주세요.");
        string normalized = System.Net.WebUtility.HtmlDecode(text).Replace(' ', ' ').Replace("**", "").Replace("&#x20;", " ");
        string[] lines = normalized.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string subject = FindLabel(lines, "과목", "교과목", "강의명");
        if (subject.Length == 0)
            subject = BookSubject.Match(normalized).Groups["name"].Value.Trim();
        var sections = new System.Collections.Generic.List<(string Name, System.Collections.Generic.List<string> Lines)>();
        foreach (string line in lines)
        {
            var heading = Section.Match(line);
            if (heading.Success) sections.Add((heading.Groups["name"].Value.Replace(" ", ""), new()));
            else if (sections.Count > 0) sections[^1].Lines.Add(line);
        }
        if (sections.Count == 0) sections.Add((FindLabel(lines, "과제명", "과제", "제목"), lines.ToList()));
        return sections.Select(section => ParseSection(section.Name, section.Lines, subject, text)).ToArray();
    }

    private static AnnouncementDraft ParseSection(string heading, System.Collections.Generic.IReadOnlyList<string> lines, string subject, string original)
    {
        string title = heading.Length > 0 ? heading : FindLabel(lines.ToArray(), "과제명", "과제", "제목");
        if (title.Length == 0) title = lines.FirstOrDefault(line => line.Contains("과제") || line.Contains("제출") || line.Contains("발표")) ?? lines.FirstOrDefault() ?? "공지 일정";
        if (title == "중간과제" && lines.Any(line => line.Contains("워크북"))) title = "중간과제 · 워크북 제출";
        title = title.Length > 120 ? title[..120] : title;
        DateTime? due = null;
        string? dueTime = null;
        // A sentence can mention submission before the actual date. Choose a dated line.
        string dateLine = lines.Where(line => Date.IsMatch(line))
            .OrderByDescending(line => Regex.IsMatch(line, @"마감|기한|제\s*출\s*(?:날\s*짜|일|기\s*간)|시\s*험\s*(?:날\s*짜|일\s*시)"))
            .FirstOrDefault() ?? "";
        var dates = Date.Matches(dateLine);
        Match? match = dates.Count > 0 ? dates[^1] : null;
        DateTime? start = null;
        string? startTime = null;
        int firstYear = 0;
        if (dates.Count > 0) int.TryParse(dates[0].Groups["y"].Value, out firstYear);
        int year = firstYear;
        if (match is not null && int.TryParse(match.Groups["y"].Value, out int endYear)) year = endYear;
        if (match is not null && year > 0 && int.TryParse(match.Groups["m"].Value, out int month) &&
            int.TryParse(match.Groups["d"].Value, out int day))
        {
            try { due = new DateTime(year, month, day); }
            catch (ArgumentOutOfRangeException) { /* The user must set the date in the review card. */ }
            if (due is not null)
            {
                if (dates.Count > 1)
                {
                    var first = dates[0];
                    int startYear = firstYear > 0 ? firstYear : year;
                    try { start = new DateTime(startYear, int.Parse(first.Groups["m"].Value), int.Parse(first.Groups["d"].Value)); }
                    catch (ArgumentOutOfRangeException) { /* Keep the start date empty for review. */ }
                    startTime = ReadClock(Time.Matches(dateLine[(first.Index + first.Length)..match.Index]).Cast<Match>().FirstOrDefault());
                }
                var clocks = Time.Matches(dateLine[(match.Index + match.Length)..]).Cast<Match>().ToArray();
                dueTime = ReadClock(clocks.Length > 1 ? clocks[1] : clocks.FirstOrDefault());
                if (dates.Count == 1 && (heading.Contains("시험") || heading.Contains("고사")) && clocks.Length > 1)
                {
                    start = due;
                    startTime = ReadClock(clocks[0]);
                }
            }
        }
        string sectionText = string.Join("\n", lines);
        string format = string.Join(", ", Format.Matches(sectionText).Select(m => m.Value.ToUpperInvariant()).Distinct());
        string requirements = string.Join("\n", lines.Where(line => !line.StartsWith("시험날짜") && !line.StartsWith("제출날짜") &&
            !line.StartsWith("제출일") && !line.StartsWith("마감"))).Trim();
        return new(subject, title.Trim(), due, dueTime, format, requirements, original.Trim())
        { StartDate = start, StartTime = startTime };
    }

    private static string? ReadClock(Match? clock)
    {
        if (clock is null || !clock.Success) return null;
        string hourValue = clock.Groups["hour24"].Success ? clock.Groups["hour24"].Value : clock.Groups["hour"].Value;
        string minuteValue = clock.Groups["minute24"].Success ? clock.Groups["minute24"].Value : clock.Groups["minute"].Value;
        int hour = int.Parse(hourValue), minute = minuteValue.Length == 0 ? 0 : int.Parse(minuteValue);
        string meridiem = clock.Groups["meridiem"].Value;
        if (minute >= 60 || (meridiem.Length == 0 ? hour >= 24 : hour is < 1 or > 12)) return null;
        if (meridiem == "오후") hour = hour % 12 + 12;
        if (meridiem == "오전") hour %= 12;
        return $"{hour:00}:{minute:00}";
    }

    private static string FindLabel(string[] lines, params string[] labels)
    {
        foreach (string line in lines)
            foreach (string label in labels)
                if (Regex.IsMatch(line, "^" + Regex.Escape(label) + @"\s*[:：]"))
                    return Regex.Replace(line, "^" + Regex.Escape(label) + @"\s*[:：]\s*", "").Trim();
        return "";
    }
}

internal sealed record AnnouncementSource(string Subject, string Format, string Requirements,
    string OriginalText, DateOnly? StartDate, string? StartTime);

internal static class AnnouncementImport
{
    private const string Prefix = "campus-announcement:v1\n";
    public static async Task<Guid> SaveAsync(LocalProvider provider, AnnouncementDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 200 || draft.DueDate is null ||
            draft.Requirements.Length > 8000 || draft.OriginalText.Length > 8000 || draft.Subject.Length > 120 || draft.Format.Length > 120)
            throw new ArgumentException("과제명과 마감일을 확인해 주세요. 긴 내용은 8,000자 이내로 줄여 주세요.");
        if (draft.StartDate is not null && draft.StartDate.Value.Date > draft.DueDate.Value.Date)
            throw new ArgumentException("시작일은 마감일보다 늦을 수 없어요.");
        if (draft.StartTime is not null && draft.StartDate is null)
            throw new ArgumentException("시작 시각을 쓰려면 시작일을 선택해 주세요.");
        if (draft.StartDate?.Date == draft.DueDate.Value.Date && draft.StartTime is string startTime &&
            draft.DueTime is string dueTime && string.CompareOrdinal(startTime, dueTime) > 0)
            throw new ArgumentException("시작 시각은 마감 시각보다 늦을 수 없어요.");
        Guid id = Guid.NewGuid();
        var todo = new TodoItem { Id = id, Title = draft.Subject.Length == 0 ? draft.Title.Trim() : $"{draft.Subject.Trim()} · {draft.Title.Trim()}" };
        TodoSchedule.Apply(todo, draft.DueDate, draft.DueTime, draft.DueTime is not null, 10, TimeZoneInfo.Local);
        var source = new AnnouncementSource(draft.Subject.Trim(), draft.Format.Trim(), draft.Requirements.Trim(), draft.OriginalText.Trim(),
            draft.StartDate is DateTime startDate ? DateOnly.FromDateTime(startDate) : null, draft.StartTime);
        var item = new WorkItem { Id = id, Type = WorkItemType.Todo, Title = todo.Title,
            DueDate = todo.DueDate is DateTime day ? DateOnly.FromDateTime(day) : null,
            DueAt = todo.DueAt, RemindAt = todo.RemindAt, TimeZoneId = todo.TimeZoneId,
            Status = todo.ReminderEnabled ? WorkItemStatus.Confirmed : WorkItemStatus.Pending,
            Source = WorkItemSource.Clipboard, Body = Prefix + JsonSerializer.Serialize(source) };
        try { await PersonalOrganizerWindow.SaveChatTodoAsync(provider, item); }
        catch
        {
            // The database may have committed before the open Todo window failed to refresh.
            try { if (await provider.GetAsync(id) is not null) return id; }
            catch { /* Preserve the original save error if the database cannot be checked. */ }
            throw;
        }
        return id;
    }

    public static AnnouncementSource? ReadSource(WorkItem item)
    {
        if (item.Type != WorkItemType.Todo || item.Body?.StartsWith(Prefix, StringComparison.Ordinal) != true) return null;
        try { return JsonSerializer.Deserialize<AnnouncementSource>(item.Body[Prefix.Length..]); }
        catch (JsonException) { return null; }
    }

    internal static string WriteSource(AnnouncementSource source) => Prefix + JsonSerializer.Serialize(source);

}
