using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopAgent.Features.ResourceMonitoring;

namespace DesktopAgent.ResourceAnalysis;

internal sealed record PreparedData(
    string Directory, AnalysisSummary SourceSummary, DatasetRow[] Train, DatasetRow[] Test,
    IReadOnlyDictionary<string, string> InputSha256);

internal sealed record PreparedTrainingData(
    string Directory, AnalysisSummary SourceSummary, DatasetRow[] Train,
    IReadOnlyDictionary<string, string> InputSha256);

internal static class PreparedDataset
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static PreparedData Read(string directory)
    {
        directory = Path.GetFullPath(directory);
        // Read each file once. The hashes identify the exact bytes parsed for this experiment.
        var files = new[] { "report.json", "train.csv", "test.csv" }
            .ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(directory, name)));
        AnalysisSummary summary = ReadSummary(files["report.json"]);
        DatasetRow[] train = ParseCsv(files["train.csv"], "train");
        DatasetRow[] test = ParseCsv(files["test.csv"], "test");
        Require(train.Length >= 40 && test.Length > 0, "학습 자료는 최소 40행, 평가 자료는 1행 이상 필요합니다.");
        Require(train.Length == summary.TrainRows && test.Length == summary.TestRows,
            "CSV 행 수가 원본 분석 보고서와 다릅니다.");
        Require(train.Max(r => r.LabelUtc) < test.Min(r => r.HistoryStartUtc),
            "학습 정답과 평가 입력의 시간 구간이 겹칩니다.");
        Require(test[0].OriginUtc == summary.TestStartsUtc &&
            test.Min(r => r.HistoryStartUtc) == summary.TestHistoryStartsUtc, "평가 시작 경계가 보고서와 다릅니다.");
        Evaluation baseline = MemoryDataset.Evaluate(test);
        Require(baseline == summary.TestOnly, "CSV로 계산한 기준 성능이 원본 분석 보고서와 다릅니다.");
        return new PreparedData(directory, summary, train, test,
            files.ToDictionary(pair => pair.Key, pair => Convert.ToHexString(SHA256.HashData(pair.Value))));
    }

    // The chronological experiment never opens test.csv. Its selection can only see train.csv.
    public static PreparedTrainingData ReadTraining(string directory)
    {
        directory = Path.GetFullPath(directory);
        var files = new[] { "report.json", "train.csv" }
            .ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(directory, name)));
        AnalysisSummary summary = ReadSummary(files["report.json"]);
        DatasetRow[] train = ParseCsv(files["train.csv"], "train");
        Require(train.Length >= 40 && train.Length == summary.TrainRows, "학습 자료의 행 수가 부족하거나 보고서와 다릅니다.");
        Require(summary.TestHistoryStartsUtc is not null && train.Max(r => r.LabelUtc) < summary.TestHistoryStartsUtc,
            "학습 정답이 보관된 평가 자료의 이력과 겹칩니다.");
        Require(summary.Audit.LastUtc is DateTimeOffset last && summary.TestStartsUtc is DateTimeOffset firstTest &&
            last >= firstTest.AddMinutes(5) && last >= train.Max(r => r.LabelUtc),
            "새 기간 평가에 필요한 원본 마지막 관측 시각이 잘못됐습니다.");
        return new PreparedTrainingData(directory, summary, train,
            files.ToDictionary(pair => pair.Key, pair => Convert.ToHexString(SHA256.HashData(pair.Value))));
    }

    private static AnalysisSummary ReadSummary(byte[] bytes)
    {
        using JsonDocument manifest = JsonDocument.Parse(bytes);
        JsonElement policy = manifest.RootElement.GetProperty("policy");
        Require(policy.GetProperty("featureColumns").EnumerateArray().Select(v => v.GetString())
            .SequenceEqual(ReportWriter.FeatureColumns), "학습 입력 11개 목록/순서가 준비 자료와 다릅니다.");
        Require(policy.GetProperty("primaryLabel").GetString() == "label_available_gib_5m" &&
            policy.GetProperty("horizonSeconds").GetInt32() == 300 &&
            policy.GetProperty("maximumLabelDelaySeconds").GetInt32() == 15,
            "지원하지 않는 예측 정답 규칙입니다.");
        AnalysisSummary summary = manifest.RootElement.GetProperty("summary")
            .Deserialize<AnalysisSummary>(JsonOptions) ?? throw new InvalidDataException("분석 요약이 없습니다.");
        Require(summary.FormatVersion == 1, "지원하지 않는 분석 버전입니다.");
        return summary;
    }

    private static DatasetRow[] ParseCsv(byte[] bytes, string split)
    {
        using var reader = new StringReader(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'));
        Require(reader.ReadLine() == ReportWriter.CsvHeader, $"{split}.csv 열 목록이 다릅니다.");
        var rows = new List<DatasetRow>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string[] cells = line.Split(',');
            string context = $"{split}.csv {rows.Count + 2}행";
            Require(cells.Length == 24 && cells[0] == split, $"{context}: 열 수/분할 이름이 다릅니다.");
            double Number(int index)
            {
                Require(double.TryParse(cells[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                    double.IsFinite(value) && float.IsFinite((float)value), $"{context}: 유효하지 않은 숫자(열 {index + 1}).");
                return value;
            }
            int Integer(int index)
            {
                double value = Number(index);
                Require(value == Math.Truncate(value) && value >= 0 && value <= int.MaxValue, $"{context}: 정수가 필요합니다.");
                return (int)value;
            }
            bool Boolean(int index)
            {
                Require(cells[index] is "0" or "1", $"{context}: 논리값은 0/1이어야 합니다.");
                return cells[index] == "1";
            }
            DateTimeOffset Time(int index)
            {
                Require(DateTimeOffset.TryParseExact(cells[index], "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTimeOffset value) && value.Offset == TimeSpan.Zero,
                    $"{context}: UTC 시각이 필요합니다.");
                return value;
            }
            DateTimeOffset origin = Time(2), history = Time(3), label = Time(4);
            double delay = (label - origin).TotalSeconds - 300;
            Require(delay is >= 0 and <= 15 && Math.Abs(delay - Number(5)) < 1e-6,
                $"{context}: 5분 뒤 정답 시각/지연이 잘못됐습니다.");
            var f = new MemoryFeatures(Number(6), Number(7), Number(8), Number(9), Number(10), Number(11),
                Number(12), Number(13), Number(14), Number(15), Integer(16));
            Require(f.TotalGiB > 0 && f.HistorySamples >= 20 && f.HistorySeconds is >= 240 and <= 300 &&
                Math.Abs(f.HistorySeconds - (origin - history).TotalSeconds) < 1e-6,
                $"{context}: 전체 메모리/이력 구간이 잘못됐습니다.");
            Require(new[] { f.CurrentGiB, f.Mean1MinuteGiB, f.Mean5MinutesGiB, f.Minimum5MinutesGiB,
                    f.Maximum5MinutesGiB, f.StdDev5MinutesGiB, Number(17), Number(18), Number(21) }
                .All(v => v >= 0 && v <= f.TotalGiB) &&
                f.Minimum5MinutesGiB <= f.CurrentGiB && f.CurrentGiB <= f.Maximum5MinutesGiB &&
                f.Minimum5MinutesGiB <= f.Mean5MinutesGiB && f.Mean5MinutesGiB <= f.Maximum5MinutesGiB,
                $"{context}: 메모리 값의 범위가 잘못됐습니다.");
            double threshold = Number(20);
            Require(Math.Abs(threshold - Math.Max(1, f.TotalGiB * .1)) < 1e-6 &&
                Number(22) == f.CurrentGiB && Boolean(19) == (Number(18) <= threshold),
                $"{context}: 경고 기준/현재값 기준선/위험 정답이 다릅니다.");
            int segment = Integer(1);
            Require(segment > 0 && (rows.Count == 0 || origin > rows[^1].OriginUtc),
                $"{context}: 중복/역순 시각 또는 잘못된 구간입니다.");
            rows.Add(new DatasetRow(segment, origin, history, label, f, Number(17), Number(18),
                threshold, Number(21), Boolean(23), Boolean(19), split));
        }
        return rows.ToArray();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
