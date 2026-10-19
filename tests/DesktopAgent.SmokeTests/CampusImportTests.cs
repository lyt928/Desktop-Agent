using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Campus;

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
        var ambiguous = AnnouncementParser.Parse("과제: 보고서\n제출 기간: 2026-10-21 ~ 2026-10-23\nPDF 제출");
        Check(ambiguous.DueDate is null, "date range does not silently pick the opening date");
        var missing = AnnouncementParser.Parse("과제: 보고서\nPDF 제출");
        Check(missing.DueDate is null, "missing deadline remains for manual review");
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-Campus-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            var provider = new LocalProvider(Path.Combine(root, "events.db"));
            Guid id = await AnnouncementImport.SaveAsync(provider, parsed, null);
            var saved = await new LocalProvider(provider.DatabasePath).GetAsync(id);
            Check(saved is { Type: WorkItemType.Todo, DueAt: not null } &&
                saved.Title.Contains("산학협력") && saved.RemindAt == saved.DueAt.Value.AddMinutes(-10),
                "confirmed notice becomes one dated Todo with calendar-visible reminder");
            var source = AnnouncementImport.ReadSource(saved!);
            Check(source is not null && source.OriginalText.Contains("제출 형식") && source.Format == "PDF" &&
                source.ImageFile is null, "original notice and submission format survive process-independent reload");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
