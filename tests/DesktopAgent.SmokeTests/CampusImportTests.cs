using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Todos;

internal static class CampusImportTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Campus import: " + message);
        Console.WriteLine("PASS Campus: " + message);
    }

    public static async Task RunAsync()
    {
        var parsed = AnnouncementParser.Parse("과목: 산학협력\n과제명: 중간 발표 자료\n마감: 2026년 10월 23일 오후 6시\n제출 형식: PDF\n발표 자료를 제출하세요.");
        Check(parsed.Subject == "산학협력" && parsed.Title == "중간 발표 자료" &&
            parsed.DueDate == new DateTime(2026, 10, 23) && parsed.DueTime == "18:00" && parsed.Format == "PDF",
            "Korean notice extracts reviewable subject, title, deadline and format");
        const string campusNotice = "여러분 안녕하세요\n중간시험과 과제 공지합니다.\n중간시험:\n시험범위 : 1주~7주 강의\n시험날짜 : 2026년 10월 21일 (수) 17:00 ~ 22:00 (오후 10시)\n중간과제 :\n<1과~6과 교재 뒤 워크북 쓰기>\n<이지 중국어> 교재 뒤 워크북 1과(P4-5), 3과(P12-13), 5과(P20-21)를 작성하여 매 과 우측 상단에 학교/학과/이름 기입하고 핸드폰 가로사진 1장으로 찍어(모두 3장) 과제에 업로드 제출.\n제출날짜 : 2026년 10월 20일 ~ 10월 27일 23:59";
        var candidates = AnnouncementParser.ParseAll(campusNotice);
        Check(candidates.Count == 2 && candidates[0].Title.Contains("중간시험") &&
            candidates[0].StartDate == new DateTime(2026, 10, 21) && candidates[0].StartTime == "17:00" &&
            candidates[0].DueDate == new DateTime(2026, 10, 21) && candidates[0].DueTime == "22:00",
            "exam is separate from assignment and preserves its start and end time");
        var assignment = candidates[1];
        Check(assignment.Subject == "이지 중국어" && assignment.Title.Contains("워크북") &&
            assignment.StartDate == new DateTime(2026, 10, 20) && assignment.StartTime is null &&
            assignment.DueDate == new DateTime(2026, 10, 27) && assignment.DueTime == "23:59" &&
            assignment.Requirements.Contains("학교/학과/이름") && assignment.Requirements.Contains("모두 3장"),
            "pasted notice fills subject, workbook details, and submission window deadline");
        var range = AnnouncementParser.Parse("과제: 보고서\n제출날짜: 2026-10-21 ~ 2026-10-23\nPDF 제출");
        Check(range.StartDate == new DateTime(2026, 10, 21) && range.DueDate == new DateTime(2026, 10, 23),
            "dated submission window keeps both its first and final day");
        var missing = AnnouncementParser.Parse("과제: 보고서\nPDF 제출");
        Check(missing.DueDate is null, "missing deadline remains for manual review");
        var deadlineOnly = AnnouncementParser.Parse("과제: 보고서\n제출날짜: 2026년 10월 28일 18:00");
        Check(deadlineOnly.StartDate is null && deadlineOnly.StartTime is null &&
            deadlineOnly.DueDate == new DateTime(2026, 10, 28) && deadlineOnly.DueTime == "18:00",
            "single deadline does not invent a start date");
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-Campus-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            var provider = new LocalProvider(Path.Combine(root, "events.db"));
            Guid id = await AnnouncementImport.SaveAsync(provider, parsed);
            var saved = await new LocalProvider(provider.DatabasePath).GetAsync(id);
            Check(saved is { Type: WorkItemType.Todo, DueAt: not null } &&
                saved.Title.Contains("산학협력") && saved.RemindAt == saved.DueAt.Value.AddMinutes(-10),
                "confirmed notice becomes one dated Todo with calendar-visible reminder");
            var source = AnnouncementImport.ReadSource(saved!);
            Check(source is not null && source.OriginalText.Contains("제출 형식") && source.Format == "PDF" &&
                source.StartDate is null, "original text and submission format survive process-independent reload");
            Guid assignmentId = await AnnouncementImport.SaveAsync(provider, assignment);
            var savedAssignment = await new LocalProvider(provider.DatabasePath).GetAsync(assignmentId);
            Check(savedAssignment?.DueAt is not null &&
                AnnouncementImport.ReadSource(savedAssignment)?.StartDate == new DateOnly(2026, 10, 20),
                "start date and deadline survive reload for continuous calendar display");
            var sourceBeforeEdit = AnnouncementImport.ReadSource(savedAssignment!)!;
            var editedAssignment = savedAssignment! with {
                Title = "이지 중국어 · 워크북 수정",
                Body = AnnouncementImport.WriteSource(sourceBeforeEdit with {
                    StartDate = new DateOnly(2026, 10, 22), Requirements = "수정된 제출 내용" }),
                DueAt = savedAssignment.DueAt!.Value.AddDays(1)
            };
            Check(await provider.UpdateAsync(editedAssignment), "calendar can update imported Todo in place");
            var afterEdit = await new LocalProvider(provider.DatabasePath).GetAsync(assignmentId);
            Check(afterEdit?.Title == "이지 중국어 · 워크북 수정" &&
                CalendarTodoBridge.StartDate(afterEdit) == new DateOnly(2026, 10, 22) &&
                AnnouncementImport.ReadSource(afterEdit)?.Requirements == "수정된 제출 내용" &&
                AnnouncementImport.ReadSource(afterEdit)?.OriginalText == sourceBeforeEdit.OriginalText,
                "editing imported Todo keeps one ID and preserves original notice");
            var eventItem = new WorkItem { Type = WorkItemType.Event, Title = "팀플 발표", Body = "슬라이드 검토",
                AllDay = true, StartDate = new DateOnly(2026, 10, 20),
                EndDateExclusive = new DateOnly(2026, 10, 28), Status = WorkItemStatus.Confirmed };
            await provider.CreateAsync(eventItem);
            var converted = CalendarTodoBridge.ConvertEvent(eventItem);
            Check(await provider.UpdateAsync(converted), "manual event converts without making a duplicate");
            var reopened = new LocalProvider(provider.DatabasePath);
            var transferred = await reopened.GetAsync(eventItem.Id);
            var dueDay = await reopened.ListAsync(new WorkItemQuery { Type = WorkItemType.Todo,
                StartDate = new DateOnly(2026, 10, 27), EndDateExclusive = new DateOnly(2026, 10, 28) });
            Check(transferred is { Type: WorkItemType.Todo, DueDate: not null } &&
                transferred.DueDate == new DateOnly(2026, 10, 27) &&
                CalendarTodoBridge.StartDate(transferred) == new DateOnly(2026, 10, 20) &&
                CalendarTodoBridge.Notes(transferred) == "슬라이드 검토" &&
                dueDay.Count(item => item.Id == eventItem.Id) == 1,
                "converted event remains one calendar-visible Todo with its range and notes");
            var timedEvent = new WorkItem { Type = WorkItemType.Event, Title = "시험",
                StartAt = new DateTimeOffset(2026, 10, 21, 8, 0, 0, TimeSpan.Zero),
                EndAt = new DateTimeOffset(2026, 10, 21, 13, 0, 0, TimeSpan.Zero) };
            var timedTodo = CalendarTodoBridge.ConvertEvent(timedEvent);
            Check(timedTodo.Id == timedEvent.Id && timedTodo.DueAt == timedEvent.EndAt &&
                timedTodo.DueDate is null && CalendarTodoBridge.StartDate(timedTodo) is not null &&
                CalendarTodoBridge.StartTime(timedTodo) is not null,
                "timed event conversion keeps the original start and uses its end as the deadline");
            var todoStore = new TodoStore(reopened, Path.Combine(root, "missing-legacy.json"));
            var baseline = await todoStore.LoadAsync();
            var edited = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<TodoItem>>(
                System.Text.Json.JsonSerializer.Serialize(baseline.Items))!;
            edited.Single(item => item.Id == eventItem.Id).Deleted = true;
            await todoStore.SaveAsync(baseline, edited);
            Check((await reopened.GetAsync(eventItem.Id))?.Status == WorkItemStatus.Cancelled &&
                (await todoStore.LoadAsync()).Items.Single(item => item.Id == eventItem.Id).Deleted,
                "deleting a calendar-visible Todo uses the recoverable Todo trash");
            bool rejected = false;
            try { await AnnouncementImport.SaveAsync(provider, assignment with { StartDate = new DateTime(2026, 10, 28) }); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "start after deadline cannot be stored");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }

        var first = new CampusRange(Guid.NewGuid(), new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 27));
        var overlapping = new CampusRange(Guid.NewGuid(), new DateOnly(2026, 10, 22), new DateOnly(2026, 10, 25));
        var later = new CampusRange(Guid.NewGuid(), new DateOnly(2026, 10, 28), new DateOnly(2026, 10, 30));
        var crossing = new CampusRange(Guid.NewGuid(), new DateOnly(2026, 10, 24), new DateOnly(2026, 10, 29));
        var ranges = new[] { first, overlapping, later, crossing };
        var colors = CampusRangeLayout.AssignColors(ranges);
        var firstWeek = CampusRangeLayout.PlaceWeek(new DateOnly(2026, 10, 19), ranges, colors);
        var secondWeek = CampusRangeLayout.PlaceWeek(new DateOnly(2026, 10, 26), ranges, colors);
        Check(firstWeek.Single(bar => bar.Id == first.Id).Lane == 0 &&
            firstWeek.Single(bar => bar.Id == overlapping.Id).Lane == 1 &&
            firstWeek.Single(bar => bar.Id == crossing.Id).Lane == 2 &&
            colors[first.Id] != colors[overlapping.Id] && colors[overlapping.Id] != colors[crossing.Id],
            "overlapping ranges stack above the bottom lane and use distinct colors");
        Check(secondWeek.Single(bar => bar.Id == first.Id).Lane == 0 &&
            secondWeek.Single(bar => bar.Id == crossing.Id).Lane == 1 &&
            secondWeek.Single(bar => bar.Id == later.Id).Lane == 0 &&
            colors[crossing.Id] != colors[later.Id],
            "ranges continue across weeks and non-overlapping ranges reuse the bottom lane");
    }
}
