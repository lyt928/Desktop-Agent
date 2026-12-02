using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DesktopAgent.Features.ScheduleAutomation;

namespace DesktopAgent.Features.Campus;

// Todo: no date. DeadlineTodo: due date (까지·마감·이내 ...). Event: a point in time (time, range or place).
internal enum AnnouncementKind { Todo, DeadlineTodo, Event }

// Todo kinds: Due* is the deadline, Start* an optional period start.
// Event: Start* is the start, Due* the optional end (date and/or time).
internal sealed record AnnouncementDraft(string Subject, string Title, DateTime? DueDate,
    string? DueTime, string Format, string Requirements, string OriginalText)
{
    public DateTime? StartDate { get; init; }
    public string? StartTime { get; init; }
    public AnnouncementKind Kind { get; init; } = AnnouncementKind.DeadlineTodo;
    public string Location { get; init; } = "";
    // A year, month or week was chosen from context; the card asks the user to check it.
    public bool DateInferred { get; init; }
}

// Reads a notice into review cards. Never saves; the user confirms each card.
internal static class AnnouncementParser
{
    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private static readonly Regex Format = new(@"(?<![a-z])(?:pdf|pptx?|docx?|hwp|hwpx|zip)(?![a-z])", RegexOptions.IgnoreCase | Options);
    private static readonly Regex Section = new(@"^\s*(?:\*\*)?\s*(?<name>(?:중간|기말)?\s*(?:시험|고사|과제|숙제|보고서|발표))\s*(?:\*\*)?\s*[:：]\s*(?:\*\*)?\s*$", Options);
    private static readonly Regex BookSubject = new(@"[<〈]\s*(?<name>[^<>〈〉\r\n]{2,40})\s*[>〉]\s*(?:교재|책|뒤\s*워크북)", Options);
    private static readonly Regex ClauseBreak = new(@"\s+/\s+|(?<!\d)\s+[-–—]\s+(?!\d)|(?<=[.!?。])\s+|(?<=[다요]\.)(?=[^\s\d'""”’])|(?<=습니다|입니다|예요|이에요|해요|세요)\s+(?=\S)", Options);

    private static readonly Regex Deadline = new(@"까지|마감|기한|이내|내에|전에|제출일|\bdue\b", RegexOptions.IgnoreCase | Options);
    private static readonly Regex Action = new(
        @"제출|내\s*주|내세요|준비|신청|확인해|회신|지참|반납|구매|구입|사\s*와|사\s*오|수정|업데이트|채워|채우|처리|참여|응답|작성|보내|챙기|챙겨|정해|정하|발급|주문|납부|가져오|가져와|검토|연락|전달|정리해|접수|등록하|등록해|예약하|읽어|풀어|외우|복습|예습|공유|입금|송금|결제|이수|올려|올리|반영|금식|출력|인쇄|예매|알려|답장|가입|받으|받아|(?:을|를)\s+(?:\S+\s+)?받(?:습니다|겠습니다)|사\s*놓|하기(?=[\s,.]|$)", Options);
    private static readonly Regex Event = new(
        @"회의(?!실)|미팅|시험|고사|수업|강의(?!실)|설명회|발표회|행사|환영회|송년회|신년회|회식|입학식|졸업식|개강식|종강|면접|진료|상담|세미나|특강|모임|약속|스터디|콘서트|공연|본선|예선|대회|리뷰|만남|축제|등산|파티|워크숍|오리엔테이션|\bOT\b|예배|경기|견학|교육|훈련|여행|캠프|결혼식|돌잔치|생일|식사|저녁\s*약속|발표(?!자|\s*(?:자료|PPT|ppt|파일|슬라이드))|예약(?!은|을|도|해|하)|재진|클래스|웨비나|헌혈|데모|생신|풋살|실습|동창회|이사(?!회|장|님)|검진|봉사|나눔|개강|보자|만나|머무|머물|체류|출장|휴가|귀국|출국", Options);
    private static readonly Regex PlaceWord = new(@"강당|회의실|센터|도서관|학생회관|강의실|체육관|호실|카페|식당|호프|본관|별관|캠퍼스|운동장|광장|홀\b|\d+\s*층|\d+\s*호(?!\S*선)", Options);
    private static readonly Regex Ended = new(@"완료했|완료되었|마쳤|끝냈|끝났|보냈고|보냈습니다|제출했|취소해\s*두|반납했", Options);
    // "아직 응답하지 않으셨습니다" restates a reminder; the request follows in its own sentence.
    private static readonly Regex NotDone = new(@"(?:하지|되지)\s*않", Options);
    private static readonly Regex DueCue = new(@"까지|마감|전에|전까지|이내|내에", Options);
    private static readonly Regex Heading = new(@"안내|공고|알림|일정|공지", Options);
    private static readonly Regex HeadingLine = new(@"^\W*\S.{0,38}?\s*(?:안내|공고|알림|공지)\s*\W*$", Options);
    private static readonly Regex Sentence = new(@"(?:예요|이에요|입니다|해요|습니다|어요|아요|그대로)[.!]?$", Options);
    private static readonly Regex Cancelled = new(@"취소|연기|철회", Options);
    private static readonly Regex Changed = new(@"변경|옮깁|옮겨|로\s*바뀝|다시\s*열", Options);
    // "궁금한 사항이 있으면 연락바랍니다", "원하시면 ~하세요": optional guidance, not a todo (labeling guide).
    private static readonly Regex Optional = new(@"있으면|있으시면|있을\s*경우|원하시면|원하면|궁금한|궁금하신", Options);
    // A request ending: with a date and a deadline word the line asks for something even when OCR garbled the verb.
    private static readonly Regex Request = new(@"(?:바랍니다|주세요|주십시오|부탁드립니다|부탁해요)[.!)]*$", Options);
    private static readonly Regex Example = new(@"예시|예제|예\s*[:：)]|예를\s*들어|연습\s*문제", Options);
    private static readonly Regex BeforeEvent = new(@"(?<day>전날|당일)|그\s*전(?:까지|에)|미리|(?:회의|미팅|발표|시험|수업|행사|데모|면접)\s*(?:시작\s*)?전(?:까지|에)", Options);
    private static readonly Regex Greeting = new(@"^(?:안녕하세요|안녕하십니까)[^,.!]*[,.!]\s*", Options);
    // A call at the start of a casual note ("어이, ...", "여러분 ...") is not part of the title.
    private static readonly Regex Interjection = new(@"^(?:어이|저기요|저기|여러분|얘들아|야)\s*[,!~]*\s+", Options);
    private static readonly Regex PlaceLabel = new(@"^\s*(?:장소|위치|집결지)\s*(?:[:：]|은|는)\s*", Options);
    private static readonly Regex Bullet = new(@"^[\s▤▣■□▪▫▶►▷◆◇○●◎◦•·ㆍ※★☆\-–—*>]+|^\(?\d{1,2}[.)]\s+", Options);
    private static readonly Regex Noise = new(@"\(\s*[월화수목금토일]\s*\)|\((?:예정|잠정|변경\s*가능|가)\)|\(\s*\)", Options);
    private static readonly Regex Ending = new(
        @"(?:해\s*)?(?:주세요|드려요|이?\s*확정되었습니다|이?\s*확인되었습니다|이?\s*완료되었습니다|되었습니다|되었어요|주시기\s*바랍니다|주십시오|주시고|바랍니다|부탁드립니다|부탁해요|부탁해|하세요|하십시오|합니다|입니다|있습니다|있어요|됩니다|예정입니다|열립니다|진행합니다|진행됩니다|잡혔습니다|해요|하자|가자|해줘|하기로\s*했습니다|해야\s*한다|해야\s*해|한다|된다|있다)[.!]*$", Options);
    private static readonly Regex TrailingLabel = new(@"(?:\s*(?:마감|기한|까지|전까지|이내|제출일|일시|일정|날짜|기간|시간|예정|안내)\s*[:：]?)+$", Options);
    private static readonly Regex TrailingParticle = new(@"(?<=\S)(?:은|는|이|가|을|를|에서|에|으로|로)$", Options);

    public static IReadOnlyList<AnnouncementDraft> ParseAll(string text) => ParseAll(text, DateOnly.FromDateTime(DateTime.Now));

    public static IReadOnlyList<AnnouncementDraft> ParseAll(string text, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("공지 내용을 입력해 주세요.");
        if (text.Length > 8000) throw new ArgumentException("공지 내용은 8,000자 이내로 입력해 주세요.");
        string normalized = System.Net.WebUtility.HtmlDecode(text).Replace(' ', ' ').Replace("**", "").Replace("&#x20;", " ")
            .Replace("\r\n", "\n").Replace('\r', '\n');
        var dates = DateText.FindAll(normalized, today);
        var times = TimeText.FindTokens(normalized);
        var lines = Spans(normalized, new Regex("\n"), 0, normalized.Length);
        string[] lineTexts = lines.Select(x => normalized[x.Start..x.End]).ToArray();
        string subject = FindLabel(lineTexts, "과목", "교과목", "강의명");
        if (subject.Length == 0) subject = BookSubject.Match(normalized).Groups["name"].Value.Trim();
        string format = string.Join(", ", Format.Matches(normalized).Select(m => m.Value.ToUpperInvariant()).Distinct());
        var doc = new Document(normalized, dates, times, subject, format, text.Trim());

        // Headed sections ("과제:", "기말고사:") keep one card per section, as before.
        var sections = new List<(string Name, List<(int Start, int End)> Lines)>();
        foreach (var line in lines)
        {
            var heading = Section.Match(normalized[line.Start..line.End]);
            if (heading.Success) sections.Add((heading.Groups["name"].Value.Replace(" ", ""), new()));
            else if (sections.Count > 0) sections[^1].Lines.Add(line);
        }
        if (sections.Count > 0)
            return sections.Select(s => ParseSection(doc, s.Name, s.Lines)).ToArray();

        var items = ParseItems(doc, lines);
        string label = FindLabel(lineTexts, "과제명", "과제", "제목");
        if (items.Count == 1 && label.Length > 0 && items[0].Kind != AnnouncementKind.Event)
            items[0] = items[0] with { Title = Cap(label) };
        if (items.Count == 1) items[0] = items[0] with { Requirements = string.Join("\n", lineTexts).Trim() };
        if (items.Count == 0)
            items.Add(new AnnouncementDraft(subject, Cap(label.Length > 0 ? label : CleanTitle(lineTexts[0])) is { Length: > 0 } t ? t : "공지 일정",
                null, null, format, string.Join("\n", lineTexts).Trim(), doc.Original) { Kind = AnnouncementKind.Todo });
        return items;
    }

    private sealed record Document(string Text, IReadOnlyList<DateMention> Dates, IReadOnlyList<TimeToken> Times,
        string Subject, string Format, string Original);

    private sealed class Clause
    {
        public int Start, End;
        public string Text = "";
        public List<DateMention> Dates = new();
        public List<TimeToken> Times = new();
        public bool Deadline, Action, Event, Place, Ended, Cancelled, Changed, Example, NoAction;
    }

    private sealed class Item
    {
        public AnnouncementKind Kind;
        public string Title = "";
        public List<Clause> Clauses = new();
        public DateOnly? Start, End;
        public TimeOnly? StartTime, EndTime;
        public string Location = "";
        public bool Inferred;
        public bool StartNextDay, EndNextDay; // a clock of "밤 12시" moves that date one day forward
        public bool HasDate => Start is not null || End is not null;
    }

    private static List<Clause> Clauses(Document doc, IEnumerable<(int Start, int End)> lines)
    {
        var clauses = new List<Clause>();
        foreach (var line in lines)
            foreach (var (start, end) in Spans(doc.Text, ClauseBreak, line.Start, line.End))
            {
                string text = doc.Text[start..end];
                var clause = new Clause
                {
                    Start = start, End = end, Text = text,
                    Dates = doc.Dates.Where(d => d.Index >= start && d.Index < end).ToList(),
                    Times = doc.Times.Where(t => t.Index >= start && t.Index < end).ToList(),
                    Action = Action.IsMatch(text), Event = Event.IsMatch(text),
                    Place = PlaceWord.IsMatch(text), NoAction = NotDone.IsMatch(text), Ended = Ended.IsMatch(text), Cancelled = Cancelled.IsMatch(text),
                    Changed = Changed.IsMatch(text), Example = Example.IsMatch(text)
                };
                clause.Deadline = HasDeadline(text, start, clause.Times);
                // "12월 2일 24시까지 ... 제출바랍니다": a dated deadline asked for is a todo.
                if (!clause.Action && clause.Deadline && clause.Dates.Count > 0 && Request.IsMatch(text.TrimEnd())) clause.Action = true;
                if (clause.Changed && clause.Dates.Count > 1)
                {
                    // "7일 행사는 취소하고 9일 오후 2시로 변경" keeps only the new date and time.
                    var last = clause.Dates[^1];
                    clause.Dates = new() { last };
                    clause.Times = clause.Times.Where(t => t.Index > last.Index).ToList();
                }
                clauses.Add(clause);
            }
        return clauses;
    }

    private static List<AnnouncementDraft> ParseItems(Document doc, IEnumerable<(int Start, int End)> lines)
    {
        var items = new List<Item>();
        Clause? context = null;     // last dated clause that did not become a card ("기간은 9일부터 11일까지입니다")
        Clause? heading = null;     // last clause with neither date nor cue ("헌혈 버스 방문 안내"), a title candidate
        Item? pending = null;       // card from the previous clause still waiting for a date
        Clause? previousClause = null;
        foreach (var clause in Clauses(doc, lines))
        {
            bool dated = clause.Dates.Count > 0 || clause.Times.Count > 0;
            if (clause.Example || clause.Ended || (clause.Cancelled && !clause.Changed)) { pending = null; continue; }
            if (!dated && Optional.IsMatch(clause.Text)) continue;
            if (clause.NoAction) clause.Action = false;
            if (clause.Dates.Count == 0 && clause.Times.Count == 0 && HeadingLine.IsMatch(clause.Text))
            {
                // "과제 제출 안내", "면접 일정 안내": a title for the lines below, not a card of its own.
                heading = clause;
                pending = null;
                previousClause = clause;
                continue;
            }
            var lastEvent = items.LastOrDefault(x => x.Kind == AnnouncementKind.Event && x.Start is not null);
            var placeLabel = PlaceLabel.Match(clause.Text);
            if (placeLabel.Success && clause.Dates.Count == 0 && clause.Times.Count == 0)
            {
                // "장소: 학생회관 2층 대회의실" belongs to the event above even when the room name holds an event word.
                var target = items.LastOrDefault(x => x.Kind == AnnouncementKind.Event);
                if (target is not null && target.Location.Length == 0)
                {
                    target.Location = CleanPlace(clause.Text[placeLabel.Length..]);
                    target.Clauses.Add(clause);
                }
                continue;
            }
            var anchor = BeforeEvent.Match(clause.Text);
            bool anchored = anchor.Success && lastEvent is not null && clause.Action && clause.Dates.Count == 0;
            // A clock without a deadline word is a point in time: an event even without an event word.
            AnnouncementKind? kind =
                anchored || (clause.Deadline && clause.Action) ? AnnouncementKind.DeadlineTodo
                : clause.Times.Count > 0 && !clause.Deadline ? AnnouncementKind.Event
                : clause.Event && dated ? AnnouncementKind.Event
                : clause.Action ? (clause.Dates.Count > 0 ? AnnouncementKind.DeadlineTodo : AnnouncementKind.Todo)
                : clause.Event ? AnnouncementKind.Event
                : null;
            if (kind == AnnouncementKind.Event && !clause.Action && pending is { Kind: AnnouncementKind.Event, HasDate: false })
            {
                // An undated event line followed by its dated line is one event ("면접 일정 안내 / 2차 면접이 16일 오후 2시로").
                string own = CleanTitle(clause, doc);
                if (Heading.IsMatch(pending.Clauses[0].Text) && own.Length >= 2 && own != FindPlace(clause, doc)) pending.Title = own;
                // "상담 예약이 확인되었습니다. 11월 10일 오후 5시, 상담센터": the time line completes the event above.
                pending.Clauses.Add(clause);
                Fill(pending, clause, doc);
                pending = null;
                continue;
            }
            if (kind is null)
            {
                var placeOnly = PlaceLabel.Match(clause.Text);
                if (!dated && lastEvent is not null && lastEvent.Location.Length == 0 &&
                    (placeOnly.Success || (PlaceWord.IsMatch(clause.Text) && clause.Text.Length <= 30 && !Sentence.IsMatch(clause.Text))))
                {
                    // "장소: 주민센터 3층", "학생회관 앞" under an event.
                    lastEvent.Location = CleanPlace(clause.Text[(placeOnly.Success ? placeOnly.Length : 0)..]);
                    lastEvent.Clauses.Add(clause);
                }
                else if (clause.Dates.Count == 0 && clause.Times.Count > 0 && clause.Deadline &&
                    items.LastOrDefault() is { Kind: AnnouncementKind.DeadlineTodo, End: not null, EndTime: null } due &&
                    ReferenceEquals(due.Clauses[^1], previousClause))
                {
                    // "(12/2(수). 24시까지)": the clock after the dated sentence is that deadline's time.
                    due.Clauses.Add(clause);
                    Fill(due, clause, doc);
                    previousClause = clause;
                }
                else if (dated && pending is { HasDate: false })
                {
                    // "신입사원 환영회 / 11월 20일(금) 19:00, OO호프 2층": the date line completes the card.
                    pending.Clauses.Add(clause);
                    Fill(pending, clause, doc);
                    if (pending.Kind == AnnouncementKind.Todo && pending.HasDate) pending.Kind = AnnouncementKind.DeadlineTodo;
                    pending = null;
                }
                else if (clause.Dates.Count > 0) context = clause;
                else if (!dated) heading = clause;
                continue;
            }
            var lastItem = items.LastOrDefault();
            if (kind == AnnouncementKind.Event && clause.Dates.Count == 0 && clause.Times.Count > 0 && !clause.Action &&
                lastItem is { Kind: AnnouncementKind.Event, Start: not null, StartTime: null } && ReferenceEquals(lastItem.Clauses[^1], previousClause))
            {
                // "다음 주 수요일은 특강이 있어요. 오후 세 시에 대강당으로": the next sentence gives the event's time.
                lastItem.Clauses.Add(clause);
                Fill(lastItem, clause, doc);
                previousClause = clause;
                continue;
            }
            var item = new Item { Kind = kind.Value, Title = CleanTitle(clause, doc) };
            item.Clauses.Add(clause);
            Fill(item, clause, doc);
            // A line holding only date, time and place takes its title from the line above ("헌혈 버스 방문 안내").
            if ((item.Title.Length < 2 || item.Title == item.Location) && heading is not null) item.Title = CleanTitle(heading, doc);
            if (item.End is null && item.Start is null && item.Kind != AnnouncementKind.Event)
            {
                if (anchored)
                {
                    // "참석자는 전날까지", "그 전까지", "미리": relative to the event card above.
                    item.End = anchor.Groups["day"].Value == "전날" ? lastEvent!.Start!.Value.AddDays(-1) : lastEvent!.Start;
                    item.Inferred |= lastEvent.Inferred;
                }
                else if (clause.Deadline && context is not null)
                {
                    // "기간 내에 처리하세요" takes the period stated just before.
                    item.End = context.Dates[^1].Date;
                    if (context.Dates.Count > 1) item.Start = context.Dates[0].Date;
                    item.Inferred |= context.Dates.Any(d => d.Inferred);
                    item.Kind = AnnouncementKind.DeadlineTodo;
                }
                else if (item.Kind == AnnouncementKind.DeadlineTodo) item.Kind = AnnouncementKind.Todo;
                if (item.End is null) item.EndTime = null;
            }
            items.Add(item);
            pending = item.HasDate ? null : item;
            previousClause = clause;
            heading = null;
        }
        return items.Select(item => ToDraft(doc, item)).ToList();
    }

    private static string CleanPlace(string text)
    {
        string place = Ending.Replace(Regex.Replace(text, @"\s+", " ").Trim(' ', '.', ',', ':', '：'), "");
        place = Regex.Replace(place, @"(?:입니다|이에요|예요)$", "").Trim();
        return place.Length > 120 ? place[..120] : place;
    }

    // "까지" right after the end of a clock range ("한 시부터 세 시까지") ends the range; it is not a deadline.
    private static bool HasDeadline(string text, int start, IReadOnlyList<TimeToken> times)
    {
        var chars = text.ToCharArray();
        for (int i = 1; i < times.Count; i++)
        {
            int prevEnd = times[i - 1].Index + times[i - 1].Length - start, end = times[i].Index + times[i].Length - start;
            if (prevEnd < 0 || end > chars.Length) continue;
            if (!Regex.IsMatch(text[prevEnd..(times[i].Index - start)], @"부터|~|～|〜|–|—|-")) continue;
            var until = Regex.Match(text[end..], @"^\s*까지");
            for (int k = end; until.Success && k < end + until.Length; k++) chars[k] = ' ';
        }
        return Deadline.IsMatch(new string(chars));
    }

    // Puts a clause's dates and times on the card according to its kind.
    private static void Fill(Item item, Clause clause, Document doc)
    {
        if (clause.Dates.Count == 0 && clause.Times.Count == 0) return;
        var dates = clause.Dates;
        item.Inferred |= dates.Any(d => d.Inferred);
        if (item.Kind == AnnouncementKind.Event)
        {
            if (dates.Count > 0) item.Start ??= dates[0].Date;
            var (start, end, endIndex) = TimeRange(doc.Text, clause.Times);
            if (item.StartTime is null && start is not null) item.StartNextDay = TimeText.MeansNextDay(clause.Times[0]);
            if (item.EndTime is null && end is not null) item.EndNextDay = TimeText.MeansNextDay(clause.Times.First(t => t.Index == endIndex));
            item.StartTime ??= start;
            item.EndTime ??= end;
            // "11월 28일 오전 9시 ~ 29일 오후 6시": the date between the two times is the end date.
            var endDate = endIndex is int ei ? dates.LastOrDefault(d => d.Index < ei && d.Index > clause.Times[0].Index) : null;
            if (endDate is not null) item.End = endDate.Date;
            else if (dates.Count > 1 && DateText.RangeLink.IsMatch(doc.Text[(dates[0].Index + dates[0].Length)..dates[1].Index]))
                item.End = dates[1].Date;
            if (item.Location.Length == 0) item.Location = FindPlace(clause, doc);
        }
        else
        {
            if (dates.Count > 0)
            {
                // The date tied to the deadline word ("금요일까지 ..., 월요일에 리뷰"), else the last one.
                var due = dates.FirstOrDefault(d => DueCue.IsMatch(doc.Text[d.Index..Math.Min(doc.Text.Length, d.Index + d.Length + 8)])) ?? dates[^1];
                item.End ??= due.Date;
                int at = dates.IndexOf(due);
                if (at > 0 && DateText.RangeLink.IsMatch(doc.Text[(dates[at - 1].Index + dates[at - 1].Length)..due.Index]))
                    item.Start ??= dates[at - 1].Date;
                // The clock written after the due date, else the only clock in the clause.
                var clock = clause.Times.FirstOrDefault(t => t.Index > due.Index) ?? (clause.Times.Count == 1 ? clause.Times[0] : null);
                if (clock is not null && item.EndTime is null && TimeText.TryResolve(clock, null, out var time, out _, out _, out _))
                {
                    item.EndTime = time;
                    item.EndNextDay = TimeText.MeansNextDay(clock);
                }
            }
            else if (clause.Times.Count > 0 && item.EndTime is null && TimeText.TryResolve(clause.Times[0], null, out var time, out _, out _, out _))
            {
                item.EndTime = time;
                item.EndNextDay = TimeText.MeansNextDay(clause.Times[0]);
            }
        }
    }

    private static (TimeOnly? Start, TimeOnly? End, int? EndIndex) TimeRange(string text, IReadOnlyList<TimeToken> times)
    {
        if (times.Count == 0 || !TimeText.TryResolve(times[0], null, out var start, out var meridiem, out _, out _))
            return (null, null, null);
        for (int i = 1; i < times.Count; i++)
        {
            string between = text[(times[i - 1].Index + times[i - 1].Length)..times[i].Index];
            if (!Regex.IsMatch(between, @"(?:부터|~|～|〜|–|—|-)") || between.Length > 30) continue;
            if (TimeText.TryResolve(times[i], meridiem, out var end, out _, out _, out _)) return (start, end, times[i].Index);
        }
        return (start, null, null);
    }

    private static string FindPlace(Clause clause, Document doc)
    {
        string text = Strip(clause, doc);
        foreach (string part in text.Split(',', '，').Reverse())
        {
            var cue = PlaceWord.Match(part);
            if (!cue.Success) continue;
            // From the first word that holds the place cue up to a particle such as "에서".
            var words = part.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int first = Array.FindIndex(words, w => PlaceWord.IsMatch(w) && !Regex.IsMatch(w, "(?:은|는)$"));
            if (first < 0) continue;
            bool wholePart = text.Contains(',') || text.Contains('，');
            int from = wholePart ? 0 : Math.Max(0, first);
            var picked = new List<string>();
            for (int i = from; i < words.Length; i++)
            {
                string word = words[i];
                var particle = Regex.Match(word, @"^(?<w>.+?)(?:에서|에|으로)$");
                if (particle.Success && i >= first) { picked.Add(particle.Groups["w"].Value); break; }
                if (Ending.IsMatch(word)) break;
                picked.Add(word);
            }
            string place = string.Join(" ", picked).Trim(' ', '.', ':', '：', '~', '-');
            if (place.Length > 0) return place.Length > 120 ? place[..120] : place;
        }
        return "";
    }

    // Clause text without bullets, dates, clocks, "(금)" and "(예정)".
    private static string Strip(Clause clause, Document doc)
    {
        var chars = doc.Text[clause.Start..clause.End].ToCharArray();
        foreach (var d in clause.Dates) Blank(chars, d.Index - clause.Start, d.Length);
        foreach (var t in clause.Times) Blank(chars, t.Index - clause.Start, t.Length);
        string text = Noise.Replace(new string(chars), " ");
        text = Bullet.Replace(text, "");
        return Regex.Replace(text, @"\s+", " ").Trim();

        static void Blank(char[] chars, int index, int length)
        {
            for (int i = Math.Max(0, index); i < Math.Min(chars.Length, index + length); i++) chars[i] = ' ';
        }
    }

    private static string CleanTitle(Clause clause, Document doc)
    {
        string text = Strip(clause, doc);
        // "최종결과물 제출 마감 : 12월10일" -> label before the colon when it names the work.
        var label = Regex.Match(text, @"^(?<label>[^:：]{2,40})[:：]");
        if (label.Success && (Action.IsMatch(label.Groups["label"].Value) || Event.IsMatch(label.Groups["label"].Value) || Deadline.IsMatch(label.Groups["label"].Value)))
            text = label.Groups["label"].Value;
        else
        {
            string place = clause.Event ? FindPlace(clause, doc) : "";
            if (place.Length > 0) text = Regex.Replace(text.Replace(place, " "), @"\s(?:에서|에)(?=\s|$)", " ");
        }
        return CleanTitle(text);
    }

    private static string CleanTitle(string text)
    {
        string title = Bullet.Replace(Interjection.Replace(Greeting.Replace(Noise.Replace(text, " "), ""), ""), "");
        // "전날까지", "그 전까지" became the due date; they are not part of the name.
        title = Regex.Replace(title, @"(?:그\s*)?전날\s*(?:까지|에)?|그\s*전(?:까지|에)|당일(?:까지|에)?", " ");
        title = Regex.Replace(title, @"[\s,，;；~～–—]+", " ").Trim(' ', ':', '：', '-', '·', '.', '/');
        string previous;
        do
        {
            previous = title;
            title = Ending.Replace(title, "").Trim(' ', ':', '：', '-', '·', ',', '.', '/');
            title = TrailingLabel.Replace(title, "").Trim(' ', ':', '：', '-', '·', ',', '.', '/');
            title = TrailingParticle.Replace(title, "").Trim();
            title = Regex.Replace(title, @"(?:^|\s)(?:까지|부터|에|에는|로|으로|에서)(?=\s|$)", " ").Trim();
        } while (title != previous);
        return Cap(Regex.Replace(title, @"\s{2,}", " "));
    }

    private static AnnouncementDraft ToDraft(Document doc, Item item)
    {
        string requirements = string.Join("\n", item.Clauses.Select(c => c.Text)).Trim();
        string title = item.Title.Length > 0 ? item.Title : item.Kind == AnnouncementKind.Event ? "일정" : "할 일";
        // "밤 12시" is 00:00 of the following day ("전날 밤 12시까지", "오늘 밤 12시").
        DateOnly? start = item.StartNextDay ? item.Start?.AddDays(1) : item.Start;
        DateOnly? end = item.EndNextDay ? (item.End ?? (item.Kind == AnnouncementKind.Event ? item.Start : null))?.AddDays(1) : item.End;
        return new AnnouncementDraft(doc.Subject, title, ToDateTime(end), Clock(item.EndTime), doc.Format, requirements, doc.Original)
        {
            Kind = item.Kind,
            StartDate = ToDateTime(start),
            StartTime = item.Kind == AnnouncementKind.Event ? Clock(item.StartTime) : null,
            Location = item.Location,
            DateInferred = item.Inferred || item.StartNextDay || item.EndNextDay
        };
    }

    private static AnnouncementDraft ParseSection(Document doc, string heading, List<(int Start, int End)> lines)
    {
        var drafts = ParseItems(doc, lines);
        bool exam = heading.Contains("시험") || heading.Contains("고사");
        var chosen = exam
            ? drafts.FirstOrDefault(d => d.StartDate is not null || d.DueDate is not null)
            : drafts.FirstOrDefault(d => d.Kind == AnnouncementKind.DeadlineTodo && d.DueDate is not null) ?? drafts.FirstOrDefault(d => d.DueDate is not null);
        string[] texts = lines.Select(l => doc.Text[l.Start..l.End]).ToArray();
        string title = heading == "중간과제" && texts.Any(line => line.Contains("워크북")) ? "중간과제 · 워크북 제출" : heading;
        string requirements = string.Join("\n", texts.Where(line => !line.StartsWith("시험날짜") && !line.StartsWith("제출날짜") &&
            !line.StartsWith("제출일") && !line.StartsWith("마감"))).Trim();
        var draft = chosen ?? new AnnouncementDraft(doc.Subject, title, null, null, doc.Format, requirements, doc.Original) { Kind = AnnouncementKind.Todo };
        if (exam && chosen is not null && chosen.Kind != AnnouncementKind.Event)
        {
            // A dated exam line without an event word still describes the exam itself.
            draft = draft with { Kind = AnnouncementKind.Event, StartDate = chosen.StartDate ?? chosen.DueDate,
                StartTime = chosen.DueTime, DueDate = chosen.StartDate is null ? null : chosen.DueDate, DueTime = null };
        }
        return draft with { Title = Cap(title), Requirements = requirements, Format = doc.Format };
    }

    private static List<(int Start, int End)> Spans(string text, Regex separator, int start, int end)
    {
        var spans = new List<(int, int)>();
        int from = start;
        foreach (Match sep in separator.Matches(text[start..end]))
        {
            Add(from, start + sep.Index);
            from = start + sep.Index + sep.Length;
        }
        Add(from, end);
        return spans;

        void Add(int a, int b)
        {
            while (a < b && char.IsWhiteSpace(text[a])) a++;
            while (b > a && char.IsWhiteSpace(text[b - 1])) b--;
            if (b > a) spans.Add((a, b));
        }
    }

    private static string FindLabel(string[] lines, params string[] labels)
    {
        foreach (string line in lines)
            foreach (string label in labels)
                if (Regex.IsMatch(line, "^" + Regex.Escape(label) + @"\s*[:：]"))
                    return Regex.Replace(line, "^" + Regex.Escape(label) + @"\s*[:：]\s*", "").Trim();
        return "";
    }

    private static string Cap(string title) => title.Length > 120 ? title[..120].Trim() : title.Trim();
    private static DateTime? ToDateTime(DateOnly? date) => date?.ToDateTime(TimeOnly.MinValue);
    private static string? Clock(TimeOnly? time) => time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
