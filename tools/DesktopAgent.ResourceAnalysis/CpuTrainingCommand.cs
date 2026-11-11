using Microsoft.Data.Sqlite;
using Microsoft.ML;
using Microsoft.ML.Trainers.FastTree;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopAgent.Features.ResourceMonitoring;

namespace DesktopAgent.ResourceAnalysis;

internal static class CpuTrainingCommand
{
    private sealed record Row(DateTimeOffset Origin, DateTimeOffset HistoryStart, DateTimeOffset LabelEnd, CpuForecastFeatures Features, double Label);
    private static string DefaultDb => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "resource-monitor.db");

    internal static int Install(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2) { error.WriteLine("--cpu-install cpu-model.zip"); return 2; }
        try
        {
            string model = Path.GetFullPath(args[1]);
            var store = new CpuModelStore();
            store.Install(model, Path.Combine(Path.GetDirectoryName(model)!, "cpu-report.json"));
            output.WriteLine("CPU 모델을 설치했습니다. 새 앱에서 자동으로 읽습니다. RAM 모델과 수집 설정은 변경하지 않았습니다.");
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException)
        { error.WriteLine("CPU 모델 설치 실패: " + e.GetType().Name); return 1; }
    }

    internal static int Train(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 3) { error.WriteLine("--cpu-train [database] [새결과폴더]"); return 2; }
        string database = args.Length >= 2 ? args[1] : DefaultDb;
        string directory = args.Length == 3 ? args[2] : Path.Combine(Path.GetTempPath(), "DesktopAgent", "CpuAnalysis",
            DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9)).ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (Directory.Exists(directory) || File.Exists(directory)) throw new IOException("결과 경로가 이미 있습니다.");
            var samples = Read(database);
            var rows = Prepare(samples);
            Directory.CreateDirectory(directory);
            int validationStart = rows.Count * 60 / 100, testStart = rows.Count * 80 / 100;
            var train = rows.Take(validationStart).Where(r => r.LabelEnd < rows.ElementAtOrDefault(validationStart)?.HistoryStart).ToArray();
            var validation = rows.Skip(validationStart).Take(testStart - validationStart).Where(r => r.LabelEnd < rows.ElementAtOrDefault(testStart)?.HistoryStart).ToArray();
            var test = rows.Skip(testStart).ToArray();
            output.WriteLine($"CPU 원본 {samples.Count} / 학습용 창 {rows.Count} / 시간순 학습 {train.Length} / 검증 {validation.Length} / 최종평가 {test.Length}");
            if (train.Length < 60 || validation.Length < 10 || test.Length < 20)
            {
                File.WriteAllText(Path.Combine(directory, "report.md"), $"# CPU 학습 자료 부족\n원본 {samples.Count}, 유효 창 {rows.Count}, 학습 {train.Length}, 검증 {validation.Length}, 최종평가 {test.Length}.\n최소 60/10/20행이 필요합니다. 실제 수집을 더 진행해야 하며 모델은 생성하지 않았습니다.\n");
                output.WriteLine("자료 부족: 모델을 만들지 않았습니다. 보고서: " + Path.Combine(directory, "report.md")); return 3;
            }
            var ml = new MLContext(seed: 20261028);
            var view = ml.Data.LoadFromEnumerable(train.Select(r => new CpuModelInput { Features = r.Features.Vector(), Label = (float)(r.Label - r.Features.Current) }));
            var model = ml.Regression.Trainers.FastTree(new FastTreeRegressionTrainer.Options
            {
                FeatureColumnName = "Features", LabelColumnName = "Label", NumberOfTrees = 50, NumberOfLeaves = 4,
                MinimumExampleCountPerLeaf = 10, LearningRate = .05, NumberOfThreads = 1, Seed = 20261028
            }).Fit(view);
            string modelPath = Path.Combine(directory, "cpu-model.zip");
            using (var file = File.Create(modelPath)) ml.Model.Save(model, view.Schema, file);
            using var predictor = new CpuPredictor(File.ReadAllBytes(modelPath));
            CpuModelMetrics val = Metrics(validation, predictor), holdout = Metrics(test, predictor);
            var report = new CpuModelReport(1, "next_60s_mean_delta", CpuForecastFeatures.Columns,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(modelPath))), DateTimeOffset.UtcNow, train[^1].LabelEnd,
                train.Length, val, holdout);
            File.WriteAllText(Path.Combine(directory, "cpu-report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            var markdown = new StringBuilder("# CPU 1분 평균 예측 · 첫 실험\n\n");
            markdown.AppendLine($"원본 {samples.Count}개, 유효 입력 창 {rows.Count}개. 시간순 60/20/20 분할, 경계의 학습 정답과 다음 구간 입력 이력이 겹치는 행을 제외했습니다. 학습 {train.Length}, 검증 {validation.Length}, 최종평가 {test.Length}행.\n");
            var cpuSamples = samples.Where(s => s.CpuUsagePercent is { } c && double.IsFinite(c) && c is >= 0 and <= 100).ToArray();
            markdown.AppendLine($"유효 CPU 기록 {cpuSamples.Length}개: {cpuSamples[0].CapturedAtUtc:O} ~ {cpuSamples[^1].CapturedAtUtc:O} (UTC). 학습 정답 종료 {train[^1].LabelEnd:O}; 검증 이력 시작 {validation[0].HistoryStart:O}; 검증 정답 종료 {validation[^1].LabelEnd:O}; 평가 이력 시작 {test[0].HistoryStart:O}.\n");
            foreach (var (name, scores) in new[] { ("검증", val), ("최종평가", holdout) })
            {
                markdown.AppendLine($"## {name}\n\n| 방식 | 표본 | MAE (%p) | RMSE (%p) |\n|---|---:|---:|---:|");
                foreach (var (label, score) in new[] { ("AI", scores.Ai), ("현재값 유지", scores.CurrentValue), ("최근 1분 평균", scores.MovingAverage) })
                    markdown.AppendLine(FormattableString.Invariant($"| {label} | {score.Count} | {score.Mae:F4} | {score.Rmse:F4} |"));
            }
            markdown.AppendLine("\n## 해석과 한계\n\n- CPU 8개 특징, FastTree 50나무/4잎/최소잎10/학습률0.05/seed20261028/스레드1 고정. 점수는 이후60초 평균 CPU와 현재값의 차이입니다. 최종값은 현재CPU+예측차이로 0~100에 제한합니다.\n- 미래 정답은 다음 60초의 수집 구간 평균을 구간 길이로 가중해 구성했습니다. 최종평가 결과로 모델을 재선택/재학습하지 않았습니다. 앱 설치본은 이 학습 모델과 동일합니다.\n- 작은 단일PC 자료의 첫 실험입니다. 인접 표본은 서로 겹치므로 독립적인 사용 상황 수가 아닙니다. 정확도 %, 다른 날짜/PC 일반화 또는 고부하 사전 알림 품질을 입증하지 않습니다.\n- 앱/UI/연속 경고/절전 복귀 검증이 아닙니다. 모델은 실험용으로 설치하며 지속 부하의 기존 측정 경고를 유지합니다. 자동 재학습은 하지 않습니다.\n");
            File.WriteAllText(Path.Combine(directory, "report.md"), markdown.ToString());
            output.WriteLine(FormattableString.Invariant($"CPU AI 최종평가 MAE {holdout.Ai.Mae:F4}%p / 현재값 {holdout.CurrentValue.Mae:F4}%p / 이동평균 {holdout.MovingAverage.Mae:F4}%p"));
            output.WriteLine("보고서: " + Path.Combine(directory, "report.md")); return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException)
        { error.WriteLine("CPU 학습 실패: " + e.Message); return 1; }
    }

    private static List<ResourceSample> Read(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(path), Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open(); using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT captured_at_utc,total_physical_bytes,available_physical_bytes,cpu_usage_percent FROM resource_samples ORDER BY captured_at_utc";
        using var reader = cmd.ExecuteReader(); var result = new List<ResourceSample>();
        while (reader.Read()) result.Add(new ResourceSample(DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture), reader.GetInt64(1), reader.GetInt64(2))
        { CpuUsagePercent = reader.IsDBNull(3) ? null : reader.GetDouble(3) });
        return result;
    }

    private static List<Row> Prepare(List<ResourceSample> samples)
    {
        var rows = new List<Row>(); int start = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            DateTimeOffset now = samples[i].CapturedAtUtc;
            while (start < i && samples[start].CapturedAtUtc < now.AddSeconds(-120)) start++;
            var history = samples.GetRange(start, i - start + 1);
            if (!CpuForecastFeatures.TryBuild(history, now, out var features)) continue;
            var until = now.AddSeconds(60); var previous = now;
            double weighted = 0;
            for (int j = i + 1; j < samples.Count; j++)
            {
                var sample = samples[j];
                if (sample.CpuUsagePercent is not { } cpu || !double.IsFinite(cpu) || cpu is < 0 or > 100 ||
                    sample.CapturedAtUtc <= previous || sample.CapturedAtUtc - previous > TimeSpan.FromSeconds(25)) break;
                var end = sample.CapturedAtUtc < until ? sample.CapturedAtUtc : until;
                weighted += cpu * (end - previous).TotalSeconds;
                if (sample.CapturedAtUtc >= until)
                {
                    rows.Add(new(now, history[0].CapturedAtUtc, sample.CapturedAtUtc, features!, weighted / 60));
                    break;
                }
                previous = sample.CapturedAtUtc;
            }
        }
        return rows;
    }

    private static CpuModelMetrics Metrics(Row[] rows, CpuPredictor predictor)
    {
        CpuModelScore Score(Func<Row, double> predict)
        {
            double[] errors = rows.Select(r => predict(r) - r.Label).ToArray();
            return new(rows.Length, errors.Average(Math.Abs), Math.Sqrt(errors.Average(e => e * e)));
        }
        return new(Score(r => predictor.Predict(r.Features)), Score(r => r.Features.Current), Score(r => r.Features.Mean60));
    }

    internal static int Audit(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 2) { error.WriteLine("--cpu-audit [database]"); return 2; }
        string path = args.Length == 2 ? args[1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "resource-monitor.db");
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
            connection.Open();
            using var columns = connection.CreateCommand(); columns.CommandText = "PRAGMA table_info(resource_samples)";
            bool hasCpu = false;
            using (var reader = columns.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "cpu_usage_percent") hasCpu = true;
            if (!hasCpu) { output.WriteLine("CPU column: absent; CPU samples: 0. Existing RAM records were not changed."); return 0; }
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*),MIN(captured_at_utc),MAX(captured_at_utc),MAX(cpu_usage_percent) FROM resource_samples WHERE cpu_usage_percent BETWEEN 0 AND 100";
            using var rows = count.ExecuteReader(); rows.Read();
            output.WriteLine($"CPU samples: {rows.GetInt64(0)}; first UTC: {(rows.IsDBNull(1) ? "none" : rows.GetString(1))}; last UTC: {(rows.IsDBNull(2) ? "none" : rows.GetString(2))}");
            output.WriteLine("Maximum recorded CPU: " + (rows.IsDBNull(3) ? "none" : rows.GetDouble(3).ToString("F2", CultureInfo.InvariantCulture) + "%"));
            return 0;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        { error.WriteLine("CPU 기록을 읽기 전용으로 확인하지 못했습니다."); return 1; }
    }
}
