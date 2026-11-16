using DesktopAgent.Common.Events;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.Planner;
using Xunit;

namespace DesktopAgent.Tests;

// Planner search rules (7-4c; the former unified search without the clipboard).
public class PlannerSearchTests
{
    private static readonly DateTimeOffset Base = new(2026, 11, 16, 9, 0, 0, TimeSpan.FromHours(9));

    private static WorkItem Item(string title, WorkItemType type = WorkItemType.Todo, string? body = null, string? location = null,
        WorkItemStatus status = WorkItemStatus.Confirmed, int minutes = 0) => new()
    {
        Id = Guid.NewGuid(), Type = type, Title = title, Body = body, Location = location, Status = status,
        CreatedAt = Base, UpdatedAt = Base.AddMinutes(minutes)
    };

    private static WorkItem Notice(string title, string subject, string original, int minutes = 0) =>
        Item(title, body: AnnouncementImport.WriteSource(new AnnouncementSource(subject, "PDF 제출", "보고서 5쪽", original, null, null)), minutes: minutes);

    [Fact]
    public void Title_memo_place_and_notice_original_match_newest_change_first()
    {
        var byTitle = Item("소프트웨어설계 발표", minutes: 1);
        var byMemo = Item("팀 회의", WorkItemType.Event, body: "발표 자료 확인", minutes: 3);
        var byPlace = Item("스터디", WorkItemType.Event, location: "공학관 발표실", minutes: 2);
        var byOriginal = Notice("기말 과제", "소분설", "기말 발표는 12월 5일", minutes: 4);
        var other = Item("장보기", minutes: 5);

        var hits = PlannerSearchIndex.Find("발표", [byTitle, byMemo, byPlace, byOriginal, other]);

        Assert.Equal(new[] { byOriginal.Id, byMemo.Id, byPlace.Id, byTitle.Id }, hits.Select(h => h.Item.Id));
        // Only the notice's own original matched → shown as '원문'.
        Assert.Equal(new[] { true, false, false, false }, hits.Select(h => h.SourceOnly));
    }

    [Fact]
    public void Notice_subject_and_format_match_and_case_and_blank_terms()
    {
        var notice = Notice("과제 제출", "Software Design", "원문 내용");
        Assert.Single(PlannerSearchIndex.Find("software", [notice]));
        Assert.Single(PlannerSearchIndex.Find("PDF", [notice]));
        Assert.Empty(PlannerSearchIndex.Find("   ", [notice]));
        Assert.Empty(PlannerSearchIndex.Find(null, [notice]));
    }

    [Fact]
    public void Cancelled_items_and_other_types_are_left_out()
    {
        var cancelled = Item("발표 준비", status: WorkItemStatus.Cancelled);
        var memo = Item("발표 메모", WorkItemType.Memo);
        var kept = Item("발표 연습");

        var hits = PlannerSearchIndex.Find("발표", [cancelled, memo, kept, kept]);

        Assert.Equal(new[] { kept.Id }, hits.Select(h => h.Item.Id));
    }
}
