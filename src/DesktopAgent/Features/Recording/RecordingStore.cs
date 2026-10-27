using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using NAudio.Wave;

namespace DesktopAgent.Features.Recording;

public sealed record RecordingInfo(string Id, string Device, DateTimeOffset Created, bool Synthetic,
    string State, double DurationSeconds = 0, string? Sha256 = null, DateTimeOffset? DeletedAt = null);
public sealed record TranscriptSegment(string Id, double StartSeconds, double EndSeconds, string Text);
public sealed record SummaryItem(string Text, string[] SegmentIds);
public sealed record RecordingResult(string RecordingId, string SourceHash, TranscriptSegment[] Segments, SummaryItem[] Summary);

// Owns only application-created recordings. No network, original replacement or automatic deletion.
public sealed partial class RecordingStore(string root)
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "Recordings");
    private string Folder(string id) => Guid.TryParseExact(id, "N", out _) ? Path.Combine(root, id) : throw new ArgumentException("Invalid recording ID");
    public string AudioPath(string id) => Path.Combine(Folder(id), "original.wav");
    public RecordingInfo Create(string device, bool synthetic)
    {
        var info = new RecordingInfo(Guid.NewGuid().ToString("N"), device, DateTimeOffset.UtcNow, synthetic, "Recording");
        Directory.CreateDirectory(Folder(info.Id)); Save(info); return info;
    }
    public void Save(RecordingInfo info)
    {
        string path = Path.Combine(Folder(info.Id), "recording.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(info)); File.Move(path + ".tmp", path, true);
    }
    public RecordingInfo Read(string id) => JsonSerializer.Deserialize<RecordingInfo>(File.ReadAllText(Path.Combine(Folder(id), "recording.json"))) ?? throw new InvalidDataException();
    public RecordingInfo Finish(string id, string state)
    {
        var info = Read(id);
        using var audio = new WaveFileReader(AudioPath(id));
        using var stream = File.OpenRead(AudioPath(id));
        info = info with { State = state, DurationSeconds = audio.TotalTime.TotalSeconds, Sha256 = Convert.ToHexString(SHA256.HashData(stream)) };
        Save(info); return info;
    }
    public RecordingInfo[] List()
    {
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateDirectories(root).Select(Path.GetFileName).Where(id => Guid.TryParseExact(id, "N", out _))
            .Select(id => Read(id!)).OrderByDescending(x => x.Created).ToArray();
    }
    // Called only before capture begins, never concurrently with an active writer.
    public void Recover()
    {
        RecoverDiscardedCaptures();
        RecoverOperations();
        foreach (var info in List().Where(x => x.State == "Recording"))
        {
            try { Finish(info.Id, "Interrupted"); }
            catch (Exception e) when (e is IOException or ArgumentException) { Save(info with { State = "RecoveryRequired" }); }
        }
    }
    public RecordingInfo CreateFixture()
    {
        var info = Create("합성 시험음 (실제 발화 아님)", true);
        using (var writer = new WaveFileWriter(AudioPath(info.Id), new WaveFormat(16000, 16, 1)))
        {
            for (int i = 0; i < 16000 * 4; i++) writer.WriteSample((float)(0.08 * Math.Sin(2 * Math.PI * 440 * i / 16000)));
        }
        return Finish(info.Id, "Saved");
    }
    public RecordingResult TranscribeFixture(string id)
    {
        var info = Read(id);
        if (info.DeletedAt != null) throw new InvalidOperationException("휴지통에서 복원한 뒤 사용해 주세요.");
        if (!info.Synthetic || info.State != "Saved" || info.Sha256 == null) throw new InvalidOperationException("실제 녹음의 외부 전사는 연결되지 않았습니다.");
        VerifySource(info);
        return new(id, info.Sha256, [new(id + ":0", 0, 2, "[합성 예문] 다음 회의에서 시안을 검토합니다."), new(id + ":1", 2, 4, "[합성 예문] 담당자와 기한은 미정입니다.")], []);
    }
    public RecordingResult SummarizeFixture(RecordingResult transcript)
    {
        if (!Read(transcript.RecordingId).Synthetic) throw new InvalidOperationException("모형 전용");
        Validate(transcript);
        return transcript with { Summary = [new("[합성 요약] 시안 검토 예정 · 담당자/기한 미정", transcript.Segments.Select(x => x.Id).ToArray())] };
    }
    public void Validate(RecordingResult result)
    {
        var info = Read(result.RecordingId); VerifySource(info);
        if (info.Sha256 != result.SourceHash || result.Segments.Length == 0) throw new InvalidDataException("원본 버전 불일치");
        double end = 0;
        var ids = new System.Collections.Generic.HashSet<string>();
        foreach (var segment in result.Segments)
        {
            if (!ids.Add(segment.Id) || !segment.Id.StartsWith(info.Id + ":", StringComparison.Ordinal) ||
                !double.IsFinite(segment.StartSeconds) || !double.IsFinite(segment.EndSeconds) || segment.StartSeconds < end ||
                segment.EndSeconds <= segment.StartSeconds || segment.EndSeconds > info.DurationSeconds || string.IsNullOrWhiteSpace(segment.Text))
                throw new InvalidDataException("근거 시간/구간 오류");
            end = segment.EndSeconds;
        }
        if (result.Summary.Any(x => x.SegmentIds.Length == 0 || x.SegmentIds.Any(id => !ids.Contains(id)))) throw new InvalidDataException("없는 근거 구간");
    }
    public double EvidenceTime(RecordingResult result, string segmentId)
    {
        Validate(result); return result.Segments.Single(x => x.Id == segmentId).StartSeconds;
    }
    private void VerifySource(RecordingInfo info)
    {
        if (info.DeletedAt != null) throw new InvalidOperationException("휴지통에서 복원한 뒤 사용해 주세요.");
        using var stream = File.OpenRead(AudioPath(info.Id));
        if (Convert.ToHexString(SHA256.HashData(stream)) != info.Sha256) throw new InvalidDataException("원본이 변경되었습니다.");
    }
}
