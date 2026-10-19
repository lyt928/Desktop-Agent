using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed class ScheduleRegistration
{
    private readonly IWorkItemProvider provider;
    private WorkItem? attempt;

    public EventExtractionResult Extraction { get; }
    public CalendarEventDraft Draft { get; }
    public Guid Id { get; }
    public bool Busy { get; private set; }
    public bool Saved { get; private set; }
    public bool Cancelled { get; private set; }
    public bool Frozen => attempt is not null;
    public string DisplayTitle => attempt?.Title ?? Draft.Summary;
    public DateOnly DisplayDate => attempt is { AllDay: true, StartDate: not null }
        ? attempt.StartDate.Value
        : attempt?.StartAt is DateTimeOffset start
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, FindZone()).DateTime)
            : Draft.Date;
    public TimeOnly? DisplayStartTime => attempt?.AllDay == true
        ? null
        : attempt?.StartAt is DateTimeOffset start
            ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, FindZone()).DateTime)
            : Draft.StartTime;
    public TimeOnly? DisplayEndTime => attempt?.EndAt is DateTimeOffset end
        ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, FindZone()).DateTime)
        : Draft.EndTime;
    public bool DisplayAllDay => attempt?.AllDay ?? Draft.AllDay;
    public string Notice { get; private set; }

    public ScheduleRegistration(EventExtractionResult extraction, IWorkItemProvider provider)
    {
        Extraction = extraction ?? throw new ArgumentNullException(nameof(extraction));
        Draft = extraction.Draft ?? throw new ArgumentException("A registration needs an extracted draft.", nameof(extraction));
        if (!ScheduleInput.AllowedSource(extraction.Source)) throw new ArgumentException("지원하지 않는 입력 출처입니다.");
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        string sourceRef = string.IsNullOrWhiteSpace(Draft.SourceRef)
            ? Guid.NewGuid().ToString("N")
            : Draft.SourceRef;
        Id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(extraction.Source.ToString().ToLowerInvariant() + "-schedule:" + sourceRef)).AsSpan(0, 16));
        Notice = "등록 전입니다.";
    }

    public void Cancel()
    {
        if (Busy || Saved) return;
        Cancelled = true;
        Notice = Frozen
            ? "확인 창을 닫았습니다. 저장 결과가 불확실하면 캘린더에서 확인하세요."
            : "등록하지 않고 취소했습니다.";
    }

    public async Task<bool> SaveAsync(string title, string date, string start, string end, bool allDay)
    {
        if (Busy || Cancelled) return false;
        if (Saved) return true;
        if (attempt is null)
        {
            if (!TryCreateAttempt(title, date, start, end, allDay, out var candidate, out var error))
            {
                Notice = error;
                return false;
            }
            attempt = candidate;
        }

        Busy = true;
        Notice = "로컬에 저장 중입니다.";
        try
        {
            await RevalidateSourceAsync();
            await provider.InitializeAsync();
            var stored = await provider.GetAsync(Id);
            if (stored is null)
            {
                await RevalidateSourceAsync();
                await provider.CreateAsync(attempt);
                stored = await provider.GetAsync(Id);
            }
            if (stored is null || !Matches(stored, attempt))
            {
                Notice = "같은 번호의 다른 기록을 발견했습니다. 덮어쓰지 않았습니다.";
                return false;
            }
            Saved = true;
            Notice = "로컬 캘린더에 등록했습니다." +
                (attempt.AllDay ? " 종일 일정으로 저장했습니다." : " 시작 10분 전 알림이 적용됩니다.");
            return true;
        }
        catch (SourceChangedException)
        {
            Notice = "가져온 전사·요약의 원본/근거 또는 선택을 확인하지 못했습니다. 최신 항목에서 다시 가져와 주세요.";
            return false;
        }
        catch (Exception)
        {
            Notice = "저장 결과를 확인하지 못했습니다. 입력을 유지합니다. 재시도하면 같은 번호로 확인하며 중복 등록하지 않습니다.";
            return false;
        }
        finally { Busy = false; }
    }

    private sealed class SourceChangedException : Exception { }
    private async Task RevalidateSourceAsync()
    {
        if (Extraction.RevalidateSource is null) return;
        try { await Extraction.RevalidateSource(); }
        catch (Exception) { throw new SourceChangedException(); }
    }

    private bool TryCreateAttempt(string title, string dateText, string startText, string endText,
        bool allDay, out WorkItem candidate, out string error)
    {
        candidate = null!;
        if (Draft.TimeZoneId != "Asia/Seoul" ||
            string.IsNullOrWhiteSpace(title) || title.Trim().Length > 300 ||
            !DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
        {
            error = "제목과 서울 날짜(yyyy-MM-dd)를 입력하세요.";
            return false;
        }

        if (!CalendarEventDraft.TryGetTimeZone(Draft.TimeZoneId, out var zone))
        {
            error = "시간대를 확인하지 못했습니다. 캘린더에서 직접 등록해 주세요.";
            return false;
        }

        if (allDay)
        {
            candidate = new WorkItem
            {
                Id = Id, Type = WorkItemType.Event, Title = title.Trim(),
                AllDay = true, StartDate = date, EndDateExclusive = date.AddDays(1),
                TimeZoneId = Draft.TimeZoneId, Source = Extraction.Source,
                Status = WorkItemStatus.Confirmed
            };
            error = string.Empty;
            return true;
        }

        if (!TimeOnly.TryParseExact(startText, "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var start) ||
            !TryResolve(date, start, zone, out var startAt))
        {
            error = "시작 시각을 서울 시간 HH:mm 형식으로 입력하세요.";
            return false;
        }

        DateTimeOffset? endAt = null;
        if (!string.IsNullOrWhiteSpace(endText))
        {
            if (!TimeOnly.TryParseExact(endText, "HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var end) || !TryResolve(date, end, zone, out var resolvedEnd))
            {
                error = "종료 시각을 HH:mm 형식으로 입력하거나 비워 두세요.";
                return false;
            }
            if (resolvedEnd <= startAt)
            {
                error = "종료는 시작 시각보다 뒤여야 합니다.";
                return false;
            }
            endAt = resolvedEnd;
        }

        candidate = new WorkItem
        {
            Id = Id, Type = WorkItemType.Event, Title = title.Trim(),
            StartAt = startAt, EndAt = endAt, TimeZoneId = Draft.TimeZoneId,
            Source = Extraction.Source, Status = WorkItemStatus.Confirmed,
            RemindAt = startAt.AddMinutes(-10)
        };
        error = string.Empty;
        return true;
    }

    private static bool TryResolve(DateOnly date, TimeOnly time, TimeZoneInfo zone,
        out DateTimeOffset instant)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
        {
            instant = default;
            return false;
        }
        try
        {
            instant = new DateTimeOffset(local, zone.GetUtcOffset(local));
            return true;
        }
        catch (ArgumentException)
        {
            instant = default;
            return false;
        }
    }

    private TimeZoneInfo FindZone() => TimeZoneInfo.FindSystemTimeZoneById(Draft.TimeZoneId);

    private static bool Matches(WorkItem actual, WorkItem expected) =>
        actual.Id == expected.Id && actual.Type == expected.Type && actual.Title == expected.Title &&
        actual.StartAt == expected.StartAt && actual.EndAt == expected.EndAt &&
        actual.AllDay == expected.AllDay && actual.StartDate == expected.StartDate &&
        actual.EndDateExclusive == expected.EndDateExclusive && actual.RemindAt == expected.RemindAt &&
        actual.TimeZoneId == expected.TimeZoneId && actual.Source == expected.Source &&
        actual.Status == expected.Status && actual.Body is null && actual.Location is null &&
        actual.RecurrenceRule is null;
}
