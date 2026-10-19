using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.FileOrganization;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Chat;

internal enum LocalTaskKind { Todo, Memo, Timer, FileRule }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record LocalTaskDraft(Guid Id, LocalTaskKind Kind, string Title,
    DateOnly? Date = null, TimeOnly? Time = null, bool Reminder = false, string TimeZoneId = "Asia/Seoul",
    int Seconds = 0, string? Extension = null, string? CategoryId = null)
{
    public LocalTaskDraft Validate()
    {
        if (Id == Guid.Empty || !Enum.IsDefined(Kind) || string.IsNullOrWhiteSpace(Title) || Title.Length > (Kind == LocalTaskKind.Memo ? 8000 : 500))
            throw new ArgumentException("초안 종류와 내용을 확인해 주세요.");
        if (Kind != LocalTaskKind.Todo && (Date is not null || Time is not null || Reminder))
            throw new ArgumentException("이 작업은 할 일의 기한/알림 필드를 사용할 수 없어요.");
        if (Kind != LocalTaskKind.Timer && Seconds != 0 || Kind != LocalTaskKind.FileRule && (Extension is not null || CategoryId is not null))
            throw new ArgumentException("허용하지 않은 작업 필드입니다.");
        if (Kind == LocalTaskKind.Timer && Seconds is < 1 or > 359999) throw new ArgumentException("타이머는 1초~99시간 59분 59초로 입력하세요.");
        if (Kind == LocalTaskKind.FileRule && (Extension is null || !Regex.IsMatch(Extension, @"^\.[a-zA-Z0-9]{1,16}$") || string.IsNullOrWhiteSpace(CategoryId)))
            throw new ArgumentException("확장자와 기존 창고 분류를 선택하세요.");
        if (Kind == LocalTaskKind.Todo) ToTodo();
        return this with { Title = Title.Trim(), Extension = Extension?.ToLowerInvariant() };
    }

    public WorkItem ToTodo()
    {
        var todo = new TodoItem { Id = Id, Title = Title };
        TodoSchedule.Apply(todo, Date?.ToDateTime(TimeOnly.MinValue), Time?.ToString("HH:mm", CultureInfo.InvariantCulture),
            Reminder, 10, TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));
        return new WorkItem { Id = Id, Type = WorkItemType.Todo, Title = Title.Trim(), DueAt = todo.DueAt,
            DueDate = todo.DueDate is DateTime day ? DateOnly.FromDateTime(day) : null, RemindAt = todo.RemindAt,
            TimeZoneId = TimeZoneId, Status = Reminder ? WorkItemStatus.Confirmed : WorkItemStatus.Pending, Source = WorkItemSource.Chat };
    }
}

internal sealed record LocalTaskParse(bool Handled, LocalTaskDraft? Draft, string Guidance);

internal static class LocalTaskExtractor
{
    public static LocalTaskParse Parse(string input, IReadOnlyList<StorageCategory> categories)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 8000) return new(true, null, "내용을 8,000자 이내로 입력하세요.");
        var prefix = Regex.Match(input.Trim(), @"^(?<kind>할\s*일|todo|메모|타이머|파일\s*규칙)\s*[:：]\s*(?<body>[\s\S]*)$", RegexOptions.IgnoreCase);
        if (!prefix.Success)
        {
            bool denied = Regex.IsMatch(input, @"^\s*[\[{]|\b(?:powershell|cmd\.exe|bash)\b|^\s*(?:파일|폴더)\s*(?:을|를)?\s*(?:이동|삭제)|(?:셸|쉘|명령).*(?:실행)|메일.*(?:발송|보내)", RegexOptions.IgnoreCase);
            return new(denied, null, denied ? "이 채팅은 허용된 로컬 초안만 만들어요. 명령 실행·원본 파일 변경·외부 발송은 지원하지 않습니다." : "");
        }
        string body = prefix.Groups["body"].Value.Trim();
        if (body.Length == 0) return new(true, null, "콜론 뒤에 내용을 입력하세요.");
        string kind = Regex.Replace(prefix.Groups["kind"].Value.ToLowerInvariant(), @"\s", "");
        if (kind == "메모") return new(true, new(Guid.NewGuid(), LocalTaskKind.Memo, body), "임시 메모 초안 · 확인 전에는 열지 않아요.");
        if (kind == "타이머")
        {
            var units = Regex.Matches(body, @"(?<![\d.])(?<n>\d+)\s*(?<unit>시간|분|초)");
            long seconds = 0;
            foreach (Match match in units)
            {
                if (!long.TryParse(match.Groups["n"].Value, out long value) || value > 359999) return new(true, null, "타이머 시간이 너무 큽니다.");
                seconds += value * (match.Groups["unit"].Value == "시간" ? 3600 : match.Groups["unit"].Value == "분" ? 60 : 1);
            }
            if (units.Count == 0 || seconds is < 1 or > 359999 || Regex.IsMatch(body, @"\d\.\d|[-−]\s*\d"))
                return new(true, null, "예: 타이머: 25분 집중 · 1초~99시간 59분 59초를 입력하세요.");
            string title = Regex.Replace(body, @"\d+\s*(시간|분|초)", "").Trim();
            return new(true, new(Guid.NewGuid(), LocalTaskKind.Timer, title.Length == 0 ? "타이머" : title, Seconds: (int)seconds), "타이머 설정 초안 · 저장해도 시작하지 않아요.");
        }
        if (kind == "파일규칙")
        {
            var match = Regex.Match(body, """(?<ext>\.[a-zA-Z0-9]{1,16}|PDF)\s*(?:파일)?(?:를|을)?\s*[‘'"“]?(?<category>.+?)[’'"”]?\s*분류""", RegexOptions.IgnoreCase);
            string? extension = match.Success ? match.Groups["ext"].Value.ToLowerInvariant() : null;
            if (extension == "pdf") extension = ".pdf";
            string name = match.Groups["category"].Value.Trim(' ', '\'', '"', '‘', '’', '“', '”');
            string? category = categories.SingleOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
            return new(true, new(Guid.NewGuid(), LocalTaskKind.FileRule, body, Extension: extension, CategoryId: category),
                "파일 분류 규칙 초안 · 확장자/기존 분류를 확인하세요. 저장 뒤 적용 전 미리보기를 거칩니다.");
        }
        DateOnly? date = null; TimeOnly? time = null;
        if (TodoTitleSchedule.TryParse(body, out DateTime parsedDate, out string? parsedTime))
        {
            date = DateOnly.FromDateTime(parsedDate);
            if (parsedTime is not null) time = TimeOnly.ParseExact(parsedTime, "HH:mm", CultureInfo.InvariantCulture);
        }
        else if (Regex.IsMatch(body, @"\d{4}[-./년]|오늘|내일|모레|\d+\s*(?:시|월|일)|오전|오후"))
            return new(true, null, "할 일 기한은 명시적인 날짜로 입력하세요. 예: 할 일: 2026년 10월 21일 오후 3시 보고서 제출");
        return new(true, new(Guid.NewGuid(), LocalTaskKind.Todo, body, date, time), "할 일 초안 · 기한/알림을 확인한 뒤 저장하세요.");
    }
}
