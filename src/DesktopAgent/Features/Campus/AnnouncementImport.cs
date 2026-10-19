using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;
using Tesseract;

namespace DesktopAgent.Features.Campus;

internal sealed record AnnouncementDraft(string Subject, string Title, DateTime? DueDate,
    string? DueTime, string Format, string Requirements, string OriginalText);

internal static class AnnouncementParser
{
    private static readonly Regex Date = new(@"(?<!\d)(?:(?<y>20\d{2})\s*(?:년\s*|[-./])\s*)?(?<m>\d{1,2})\s*(?:월\s*|[-./])\s*(?<d>\d{1,2})\s*일?(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Time = new(@"(?<meridiem>오전|오후)?\s*(?<hour>\d{1,2})\s*시(?:\s*(?<minute>\d{1,2})\s*분?)?|(?<!\d)(?<hour24>\d{1,2}):(?<minute24>\d{2})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Format = new(@"(?<![a-z])(?:pdf|pptx?|docx?|hwp|hwpx|zip)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Section = new(@"^\s*(?:\*\*)?\s*(?<name>(?:중간|기말)?\s*(?:시험|고사|과제|숙제|보고서|발표))\s*(?:\*\*)?\s*[:：]\s*(?:\*\*)?\s*$", RegexOptions.Compiled);
    private static readonly Regex BookSubject = new(@"[<〈]\s*(?<name>[^<>〈〉\r\n]{2,40})\s*[>〉]\s*(?:교재|책|뒤\s*워크북)", RegexOptions.Compiled);

    public static AnnouncementDraft Parse(string text) => ParseAll(text)
        .FirstOrDefault(d => !d.Title.Contains("시험") && !d.Title.Contains("고사")) ?? ParseAll(text)[0];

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
        string dateLine = lines.FirstOrDefault(line => line.Contains("마감") || line.Contains("제출기한") ||
            line.Contains("제출 기한") || line.Contains("제출일") || line.Contains("제출날짜") ||
            line.Contains("시험날짜") || line.Contains("시험일시") || line.Contains("시험 일시")) ?? "";
        var dates = Date.Matches(dateLine);
        Match? match = dates.Count > 0 ? dates[^1] : null;
        int year = 0;
        if (match is not null && (int.TryParse(match.Groups["y"].Value, out year) ||
            (dates.Count > 1 && int.TryParse(dates[0].Groups["y"].Value, out year))) &&
            int.TryParse(match.Groups["m"].Value, out int month) && int.TryParse(match.Groups["d"].Value, out int day))
        {
            try { due = new DateTime(year, month, day); }
            catch (ArgumentOutOfRangeException) { /* The user must set the date in the review card. */ }
            if (due is not null)
            {
                var clocks = Time.Matches(dateLine[(match.Index + match.Length)..]);
                Match? clock = clocks.Count > 0 ? clocks[^1] : null;
                if (clock is not null && clock.Success)
                {
                    string hourValue = clock.Groups["hour24"].Success ? clock.Groups["hour24"].Value : clock.Groups["hour"].Value;
                    string minuteValue = clock.Groups["minute24"].Success ? clock.Groups["minute24"].Value : clock.Groups["minute"].Value;
                    int hour = int.Parse(hourValue), minute = minuteValue.Length == 0 ? 0 : int.Parse(minuteValue);
                    string meridiem = clock.Groups["meridiem"].Value;
                    if (minute < 60 && (meridiem.Length == 0 ? hour < 24 : hour is >= 1 and <= 12))
                    {
                        if (meridiem == "오후") hour = hour % 12 + 12;
                        if (meridiem == "오전") hour %= 12;
                        dueTime = $"{hour:00}:{minute:00}";
                    }
                }
            }
        }
        string sectionText = string.Join("\n", lines);
        string format = string.Join(", ", Format.Matches(sectionText).Select(m => m.Value.ToUpperInvariant()).Distinct());
        string requirements = string.Join("\n", lines.Where(line => !line.StartsWith("시험날짜") && !line.StartsWith("제출날짜") &&
            !line.StartsWith("제출일") && !line.StartsWith("마감"))).Trim();
        return new(subject, title.Trim(), due, dueTime, format, requirements, original.Trim());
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
    string OriginalText, string? ImageFile);

internal static class AnnouncementImport
{
    private const string Prefix = "campus-announcement:v1\n";
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "Announcements");

    public static async Task<string> RecognizeAsync(byte[] png)
    {
        if (png.Length is < 1 or > 10_000_000) throw new ArgumentException("캡처 이미지는 10MB 이하여야 해요.");
        return await Task.Run(() =>
        {
            string data = Path.Combine(AppContext.BaseDirectory, "Assets", "Ocr");
            if (!File.Exists(Path.Combine(data, "kor.traineddata")) || !File.Exists(Path.Combine(data, "eng.traineddata")))
                throw new IOException("한국어·영어 글자 인식 자료가 없습니다. 앱을 다시 빌드해 주세요.");
            using var engine = new TesseractEngine(data, "kor+eng", EngineMode.LstmOnly);
            using var image = Pix.LoadFromMemory(png);
            using var page = engine.Process(image);
            string result = page.GetText().Trim();
            if (result.Length == 0) throw new IOException("캡처에서 글자를 찾지 못했어요. 공지 부분을 더 크게 캡처해 주세요.");
            if (result.Length > 8000) throw new IOException("인식한 글이 너무 길어요. 과제 공지 부분만 캡처해 주세요.");
            return result;
        });
    }

    public static async Task<Guid> SaveAsync(LocalProvider provider, AnnouncementDraft draft, byte[]? png)
    {
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 200 || draft.DueDate is null ||
            draft.Requirements.Length > 8000 || draft.OriginalText.Length > 8000 || draft.Subject.Length > 120 || draft.Format.Length > 120)
            throw new ArgumentException("과제명과 마감일을 확인해 주세요. 긴 내용은 8,000자 이내로 줄여 주세요.");
        if (png is { Length: > 10_000_000 }) throw new ArgumentException("캡처 이미지는 10MB 이하여야 해요.");
        Guid id = Guid.NewGuid();
        string? imageFile = png is null ? null : id.ToString("N") + ".png";
        string? imagePath = imageFile is null ? null : Path.Combine(Root, imageFile);
        var todo = new TodoItem { Id = id, Title = draft.Subject.Length == 0 ? draft.Title.Trim() : $"{draft.Subject.Trim()} · {draft.Title.Trim()}" };
        TodoSchedule.Apply(todo, draft.DueDate, draft.DueTime, draft.DueTime is not null, 10, TimeZoneInfo.Local);
        var source = new AnnouncementSource(draft.Subject.Trim(), draft.Format.Trim(), draft.Requirements.Trim(), draft.OriginalText.Trim(), imageFile);
        var item = new WorkItem { Id = id, Type = WorkItemType.Todo, Title = todo.Title,
            DueDate = todo.DueDate is DateTime day ? DateOnly.FromDateTime(day) : null,
            DueAt = todo.DueAt, RemindAt = todo.RemindAt, TimeZoneId = todo.TimeZoneId,
            Status = todo.ReminderEnabled ? WorkItemStatus.Confirmed : WorkItemStatus.Pending,
            Source = WorkItemSource.Clipboard, Body = Prefix + JsonSerializer.Serialize(source) };
        try
        {
            if (imagePath is not null)
            {
                Directory.CreateDirectory(Root);
                await using var file = new FileStream(imagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    81920, FileOptions.Asynchronous | FileOptions.WriteThrough);
                await file.WriteAsync(png!);
                await file.FlushAsync();
            }
            await PersonalOrganizerWindow.SaveChatTodoAsync(provider, item);
        }
        catch
        {
            // A Todo refresh can fail after the database commit. Preserve that successful result.
            bool? committed = null;
            try { committed = await provider.GetAsync(id) is not null; }
            catch { /* Preserve a possible source file if the database cannot be checked. */ }
            if (committed == true) return id;
            if (committed == false && imagePath is not null && File.Exists(imagePath)) File.Delete(imagePath);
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

    public static string? ImagePath(AnnouncementSource source)
    {
        if (source.ImageFile is null || Path.GetFileName(source.ImageFile) != source.ImageFile ||
            !Regex.IsMatch(source.ImageFile, @"^[a-f0-9]{32}\.png$")) return null;
        string path = Path.Combine(Root, source.ImageFile);
        return File.Exists(path) ? path : null;
    }
}
