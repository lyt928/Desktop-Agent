using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ScheduleAutomation;
using Xunit;

namespace DesktopAgent.Tests;

// Reference date for every case: Wednesday 2026-11-04 (Asia/Seoul), the same as the labelled data.
public class DateReadingTests
{
    private static readonly DateOnly Today = new(2026, 11, 4);

    [Theory]
    // A missing year comes from a year written in the same document.
    [InlineData("실시기간 2026/10/26 ~ 2026/12/11 / 제출 마감 : 12월10일", "2026-10-26,2026-12-11,2026-12-10")]
    // Otherwise the year closest to the reference date; past dates are kept, not moved forward.
    [InlineData("1월 5일 개강, 10월 30일 행사", "2027-01-05,2026-10-30")]
    // A written weekday picks the year it matches (2027-06-01 is a Tuesday).
    [InlineData("6월 1일(화) 행사", "2027-06-01")]
    // A range end before its start moves to the next year; a bare day takes the previous date's month.
    [InlineData("2026년 12월 28일 ~ 1월 3일", "2026-12-28,2027-01-03")]
    [InlineData("11월 9일부터 11일까지", "2026-11-09,2026-11-11")]
    // Relative days and weeks.
    [InlineData("내일까지, 이번 주 금요일까지, 다음 주 금요일 3시", "2026-11-05,2026-11-06,2026-11-13")]
    // Not dates: durations, "할 수 있다", a weekday that only confirms the date before it.
    [InlineData("만료일 전후 31일 이내에 받을 수 있습니다", "")]
    [InlineData("11/14 토 6시 동창회", "2026-11-14")]
    public void Document_dates_use_document_context(string text, string expected)
    {
        var dates = DateText.FindAll(text, Today).Select(d => d.Date.ToString("yyyy-MM-dd"));
        Assert.Equal(expected, string.Join(",", dates));
    }

    [Theory]
    [InlineData("12:10PM", "12:10", false)]
    [InlineData("3 PM", "15:00", false)]
    [InlineData("9 a.m.", "09:00", false)]
    [InlineData("저녁 8시", "20:00", false)]
    [InlineData("오전 아홉 시", "09:00", false)]
    [InlineData("오후 6시 반", "18:30", false)]
    // No meridiem or an ambiguous midnight: a time is given but the user must check it.
    [InlineData("6시 반", "18:30", true)]
    [InlineData("밤 12시", "00:00", true)]
    [InlineData("24시", "00:00", true)]
    public void Times_resolve_meridiem_words_and_english(string text, string expected, bool uncertain)
    {
        var token = Assert.Single(TimeText.FindTokens(text));
        Assert.True(TimeText.TryResolve(token, null, out var time, out _, out bool unsure, out _));
        Assert.Equal(expected, time.ToString("HH:mm"));
        Assert.Equal(uncertain, unsure);
    }

    [Theory]
    // Chat keeps its rules: a passed "이번 주" weekday is an error, past month-days and days move forward.
    [InlineData("이번 주 월요일 회의", null, false)]
    [InlineData("10월 1일 회의", "2027-10-01", true)]
    [InlineData("1일 회의", "2026-12-01", true)]
    [InlineData("수요일 회의", "2026-11-11", true)]
    [InlineData("2026-11-20 환영회", "2026-11-20", false)]
    [InlineData("2026년 11월 20일 환영회", "2026-11-20", false)]
    public void Chat_first_date_keeps_forward_rules(string text, string? expected, bool uncertain)
    {
        var result = DateText.FindFirst(text, Today);
        if (expected is null)
        {
            Assert.Equal(EventExtractionStatus.DateAlreadyPassed, result.Status);
            return;
        }
        Assert.True(result.Found);
        Assert.Equal(expected, result.Date.ToString("yyyy-MM-dd"));
        Assert.Equal(uncertain, result.Uncertain);
    }

    public static TheoryData<string, string> Cards => new()
    {
        // Real notice PDF (2026-11-05): year from the period line, English PM, title without bullet/date/(예정).
        { "▤ 실시기간 : 약7주간\n• 2026/10/26 ~ 2026/12/11\n▤ 최종결과물 제출 마감 : 12월10일 12:10PM(예정)", "기한|최종결과물 제출|2026-12-10 12:10" },
        // An event and a separate preparation task tied to it.
        { "11월 7일 오후 2시 발표회입니다. 참석자는 전날까지 발표 자료를 제출하세요.", "일정|발표회|2026-11-07 14:00 ; 기한|참석자는 발표 자료를 제출|2026-11-06" },
        // A heading line and its date line are one event; the place goes to the location.
        { "신입사원 환영회 / 11월 20일(금) 19:00, 회사 근처 OO호프 2층", "일정|신입사원 환영회|2026-11-20 19:00 @회사 근처 OO호프 2층" },
        // A changed event keeps only the new date and time.
        { "11월 7일 행사는 취소하고 11월 9일 오후 2시로 변경합니다.", "일정|11월 7일 행사는 취소하고 변경|2026-11-09 14:00" },
        // No date: a plain todo.
        { "책 반납하기. 발표 자료 수정하기.", "할일|책 반납하기 ; 할일|발표 자료 수정하기" },
        // "밤 12시" is 00:00 of the next day.
        { "오늘 밤 12시까지 보고서를 제출하세요.", "기한|보고서를 제출|2026-11-05 00:00" },
        // Casual notes (2026-11-27): a call ("어이") and plain endings ("있다", "해야한다") leave the title; a stay is an event.
        { "어이, 11월 27일 오후 6시에 학술제 발표가 있다\n11월 30일부터 12월 9일까지 서울에 머무른다\n12월 6일까지 과제를 제출해야한다",
          "일정|학술제 발표|2026-11-27 18:00 ; 일정|서울에 머무른다|2026-11-30 ; 기한|과제를 제출|2026-12-06" },
    };

    [Fact]
    public async Task Chat_tonight_midnight_is_next_day_and_flagged()
    {
        var now = new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(9));
        var result = await new LocalRuleExtractor().ExtractAsync(new EventExtractionRequest("오늘 밤 12시 업데이트", now, "Asia/Seoul", "test"));
        Assert.NotNull(result.Draft);
        Assert.Equal(new DateOnly(2026, 11, 5), result.Draft!.Date);
        Assert.Equal(new TimeOnly(0, 0), result.Draft.StartTime);
        Assert.Contains(EventDraftField.Meridiem, result.UncertainFields);
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public void Notice_cards_get_kind_date_and_title(string text, string expected)
    {
        var cards = AnnouncementParser.ParseAll(text, Today).Select(Describe);
        Assert.Equal(expected, string.Join(" ; ", cards));
    }

    // A real class notice (2026-11-27), as typed and as Windows OCR read a screenshot of it (bold, underlined words
    // garbled: "제출"→"제춤", "12/2("→"12/기"). "24시" is 00:00 of the next day; "발표자"·"발표 PPT" are not events;
    // "궁금한 사항이 있으면 연락바랍니다" is optional; "활동지를 받습니다" asks readers to hand it in.
    private const string TeamNoticeTyped =
        "팀 발표 자료 제출 (팀활동지 대표 1부, 발표 PPT 자료) (12/2(수). 24시까지)\n조영재\n모든 섹션\n" +
        "팀 활동 하느라 고생이 많습니다.\n팀 발표는 12/1(화)에 모든 팀이 발표를 실시합니다. 발표자는 1~2명 이내입니다.\n" +
        "12/1(화)에 개별 활동지를 수기로 받습니다.\n" +
        "팀 발표 자료 제출은 12월 2일(수) 24시까지 팀 활동지 1부와 발표 PPT 자료를 제출바랍니다.\n" +
        "팀 제출시 팀명과 0조, 팀원 명을 함께 작성하여 제출하시길 바랍니다.\n궁금한 사항이 있으면 얼마든지 연락바랍니다.\n" +
        "개별 활동지는 수기로 작성하여 제출하고, 아래 팀 활동지는 파일로 제출바랍니다.\nAI시대_배움과진로_팀활동지.docx";
    private const string TeamNoticeOcr =
        "팀 발표 자료 제출 (팀활동지 대표 1부, 발표 PPT 자료) (12/기수).24시까지)\n조영재\n모든 세셔\n" +
        "팀 활동 하느라 고생이 많습니다.\n팀 발표는 12/1(화)에 모든 팁이 발표름 실시합니다. 발표자는 1~2명 이내입니다.\n" +
        "12/1(화)에 개별 활동지를 수기로 받습니다.\n" +
        "발표 자료 제춤우 12월 2일(순) 24시까지 팁 활돟지 1부와 발표 PPT 자료름 제춤바랍니다.\n" +
        "팀 제출시 팀명과 0조, 팀원 명을 함께 작성하여 제출하시길 바랍니다.\n궁금한 사항이 있으면 얼마든지 연락바랍니다.\n" +
        "개별 활동지는 수기로 작성하여 제출하고, 아래 팀 활동지는 파일로 제출바랍니다.\n시시대 배욱과진로 팀황독지.doc)(";

    [Theory]
    [InlineData(TeamNoticeTyped, "기한|2026-12-03 00:00 ; 일정|2026-12-01 ; 기한|2026-12-01 ; 기한|2026-12-03 00:00 ; 할일 ; 할일")]
    [InlineData(TeamNoticeOcr, "할일 ; 일정|2026-12-01 ; 기한|2026-12-01 ; 기한|2026-12-03 00:00 ; 할일 ; 할일")]
    public void Team_notice_keeps_its_deadlines_and_drops_noise(string text, string expected)
    {
        var cards = AnnouncementParser.ParseAll(text, Today).Select(d => d.Kind switch
        {
            AnnouncementKind.Event => $"일정|{d.StartDate:yyyy-MM-dd} {d.StartTime}".TrimEnd(),
            AnnouncementKind.DeadlineTodo => $"기한|{d.DueDate:yyyy-MM-dd} {d.DueTime}".TrimEnd(),
            _ => "할일"
        });
        Assert.Equal(expected, string.Join(" ; ", cards));
    }

    [Theory]
    // Cancelled, finished and quoted examples do not produce dated cards.
    [InlineData("11월 7일 설명회는 취소되었습니다. 새 일정은 추후 안내합니다.")]
    [InlineData("보고서 제출과 장비 반납을 모두 완료했습니다.")]
    [InlineData("예제: \"내일 오후 3시에 회의하자\"라는 문장에서 날짜를 추출해 보세요.")]
    public void Cancelled_done_or_example_text_has_no_dated_card(string text)
    {
        var cards = AnnouncementParser.ParseAll(text, Today);
        Assert.All(cards, c => Assert.Equal(AnnouncementKind.Todo, c.Kind));
        Assert.All(cards, c => Assert.Null(c.DueDate));
    }

    private static string Describe(AnnouncementDraft d) => d.Kind switch
    {
        AnnouncementKind.Event => $"일정|{d.Title}|{d.StartDate:yyyy-MM-dd} {d.StartTime}".TrimEnd() + (d.Location.Length > 0 ? $" @{d.Location}" : ""),
        AnnouncementKind.DeadlineTodo => $"기한|{d.Title}|{d.DueDate:yyyy-MM-dd} {d.DueTime}".TrimEnd(),
        _ => $"할일|{d.Title}"
    };
}
