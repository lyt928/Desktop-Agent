using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.Features.ScheduleAutomation;

// Ephemeral text transport only. Never serialize this object or a pending action.
public sealed record ScheduleInput(string Text, WorkItemSource Source, string SourceRef,
    DateTimeOffset ReferenceTime, string TimeZoneId = "Asia/Seoul")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<Task>? RevalidateSource { get; init; }
    internal static bool AllowedSource(WorkItemSource source) => source is
        WorkItemSource.Chat or WorkItemSource.Clipboard or WorkItemSource.Voice or WorkItemSource.Meeting;
    internal void Validate()
    {
        if (!AllowedSource(Source) || string.IsNullOrWhiteSpace(SourceRef) || SourceRef.Length > 256 ||
            string.IsNullOrWhiteSpace(Text) || Text.Length > 8000 || TimeZoneId != "Asia/Seoul")
            throw new ArgumentException("일정으로 만들 문장과 입력 출처를 확인하세요. 최대 8,000자입니다.");
        if (Source != WorkItemSource.Chat && Text.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 1)
            throw new ArgumentException("여러 줄을 한꺼번에 등록하지 않습니다. 일정으로 만들 한 문장만 선택하거나 남겨 주세요.");
    }
    internal string Identity => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{Source}\n{SourceRef}\n{ReferenceTime.ToString("O", CultureInfo.InvariantCulture)}\n{TimeZoneId}\n{Text}")));
    public static string SourceLabel(WorkItemSource source) => source switch
    { WorkItemSource.Chat => "채팅", WorkItemSource.Clipboard => "직접 붙여넣기", WorkItemSource.Voice => "선택한 전사 문장", WorkItemSource.Meeting => "선택한 회의록 요약", _ => "지원하지 않는 입력" };
}

internal static class ScheduleInputFlow
{
    public static async Task<EventExtractionResult> ExtractAsync(ScheduleInput input, IEventExtractor extractor, CancellationToken stop = default)
    {
        input.Validate(); stop.ThrowIfCancellationRequested();
        if (input.RevalidateSource is not null) await input.RevalidateSource().WaitAsync(stop);
        var result = await extractor.ExtractAsync(new(input.Text.Trim(), input.ReferenceTime, input.TimeZoneId, input.Identity, input.Source), stop);
        stop.ThrowIfCancellationRequested();
        return result with { Source = input.Source, ReferenceTime = input.ReferenceTime, RevalidateSource = input.RevalidateSource };
    }
}

// Consumes prepared T13 results; it never captures, transcribes, summarizes, or sends audio.
public static class RecordingScheduleAdapter
{
    public static Task<ScheduleInput> FromSegmentAsync(RecordingStore store, RecordingResult result, string segmentId) =>
        CreateAsync(store, result, segmentId, null);
    public static Task<ScheduleInput> FromSummaryAsync(RecordingStore store, RecordingResult result, int index) =>
        CreateAsync(store, result, null, index);

    private static Task<ScheduleInput> CreateAsync(RecordingStore store, RecordingResult result, string? segmentId, int? summaryIndex) => Task.Run(() =>
    {
        store.Validate(result);
        var info = store.Read(result.RecordingId);
        string text, reference; double seconds = 0;
        if (segmentId is not null)
        {
            var segment = result.Segments.Single(x => x.Id == segmentId);
            text = segment.Text; reference = segment.Id; seconds = segment.StartSeconds;
        }
        else
        {
            if (summaryIndex is not int index || index < 0 || index >= result.Summary.Length) throw new ArgumentException("선택한 요약이 없습니다.");
            var summary = result.Summary[index]; text = summary.Text;
            reference = "summary:" + index.ToString(CultureInfo.InvariantCulture);
        }
        string version = Fingerprint(result);
        var input = new ScheduleInput(text, segmentId is null ? WorkItemSource.Meeting : WorkItemSource.Voice,
            result.RecordingId + ":" + result.SourceHash + ":" + reference, info.Created.AddSeconds(seconds))
        {
            RevalidateSource = () => Task.Run(() =>
            {
                store.Validate(result);
                if (Fingerprint(result) != version || store.Read(result.RecordingId).Created != info.Created)
                    throw new InvalidOperationException("전사·요약 또는 기준 시각이 바뀌었습니다. 최신 항목에서 다시 선택해 주세요.");
            })
        };
        // Source IDs may be longer than public input IDs; hash metadata, never persist raw text.
        input = input with { SourceRef = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.SourceRef))) };
        input.Validate(); return input;
    });
    internal static bool SameResult(RecordingResult left, RecordingResult right) => Fingerprint(left) == Fingerprint(right);
    private static string Fingerprint(RecordingResult result) => Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result)));
}
