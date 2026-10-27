using System.Globalization;
using System.Text;
using System.Text.Json;
using DesktopAgent.Features.ResourceMonitoring;

namespace DesktopAgent.ResourceAnalysis;

internal static class ReportWriter
{
    internal static readonly string[] FeatureColumns = MemoryFeatures.Columns;

    internal static string CsvHeader => "split,segment,origin_utc,history_start_utc,label_utc,label_delay_seconds," +
        string.Join(",", FeatureColumns) +
        ",label_available_gib_5m,label_min_next5m_gib,label_risk_next5m,threshold_gib,baseline_trend_gib,baseline_current_gib,baseline_trend_risk";

    public static void Write(AnalysisResult result, string outputDirectory)
    {
        string directory = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("결과 경로가 이미 있습니다. 덮어쓰지 않으므로 새 폴더 경로를 지정하세요.");
        Directory.CreateDirectory(directory);

        WriteCsv(Path.Combine(directory, "dataset.csv"), result.Rows);
        WriteCsv(Path.Combine(directory, "train.csv"), result.Rows.Where(r => r.Split == "train"));
        WriteCsv(Path.Combine(directory, "test.csv"), result.Rows.Where(r => r.Split == "test"));
        var report = new
        {
            policy = new
            {
                historyWindowSeconds = 300,
                minimumHistorySeconds = 240,
                minimumHistorySamples = 20,
                maximumGapSeconds = 30,
                horizonSeconds = 300,
                maximumLabelDelaySeconds = 15,
                labelSelection = "First observation at/after origin+300s, in the same continuous segment.",
                split = "Last 20% of eligible origins for test; train label must precede earliest test history.",
                riskEvaluation = "Per-origin only; excludes already-low memory. Not delivered notifications.",
                sourceAccess = "SQLite ReadOnly / query_only / deferred snapshot transaction",
                featureColumns = FeatureColumns,
                primaryLabel = "label_available_gib_5m",
                futureLabelColumns = new[] { "label_available_gib_5m", "label_min_next5m_gib", "label_risk_next5m" },
                baselineImplementation = "Application MemoryForecastEngine.cs compiled as a shared source file"
            },
            summary = result.Summary
        };
        WriteNew(Path.Combine(directory, "report.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            }));
        // Write the readable report last. A failed export never announces success.
        WriteNew(Path.Combine(directory, "report.md"), Markdown(result.Summary));
    }

    internal static void WriteCsv(string path, IEnumerable<DatasetRow> rows)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.WriteLine(CsvHeader);
        foreach (DatasetRow row in rows)
        {
            MemoryFeatures f = row.Features;
            writer.WriteLine(string.Join(",", new[]
            {
                row.Split, Number(row.Segment), row.OriginUtc.ToString("O"), row.HistoryStartUtc.ToString("O"),
                row.LabelUtc.ToString("O"), Number((row.LabelUtc - row.OriginUtc).TotalSeconds - 300),
                Number(f.TotalGiB), Number(f.CurrentGiB), Number(f.Mean1MinuteGiB), Number(f.Mean5MinutesGiB),
                Number(f.Minimum5MinutesGiB), Number(f.Maximum5MinutesGiB), Number(f.StdDev5MinutesGiB),
                Number(f.RecentChangeGiBPerMinute), Number(f.TrendGiBPerMinute), Number(f.HistorySeconds),
                Number(f.HistorySamples), Number(row.LabelAvailableGiB), Number(row.LabelMinimumNext5MinutesGiB),
                row.ObservedFutureRisk ? "1" : "0", Number(row.ThresholdGiB),
                Number(row.TrendPredictionGiB), Number(f.CurrentGiB), row.TrendRisk ? "1" : "0"
            }));
        }
    }

    private static string Markdown(AnalysisSummary s)
    {
        DataAudit a = s.Audit;
        var text = new StringBuilder();
        text.AppendLine("# 메모리 예측 학습 준비 분석");
        text.AppendLine();
        text.AppendLine($"생성: {Kst(s.GeneratedAtUtc)} KST. 원본 수집 DB는 읽기 전용으로 조회했습니다.");
        text.AppendLine("이번 결과는 학습 자료와 기존 방식의 평가입니다. AI 모델을 학습하거나 앱의 예측 방식을 변경한 결과가 아닙니다.");
        text.AppendLine();
        text.AppendLine("## 수집 기록");
        text.AppendLine();
        text.AppendLine("| 항목 | 결과 |");
        text.AppendLine("|---|---|");
        text.AppendLine($"| 기록 기간 (KST) | {Kst(a.FirstUtc)} ~ {Kst(a.LastUtc)} |");
        text.AppendLine($"| 원본 / 유효 표본 | {a.RawRows:N0} / {a.ValidSamples:N0} |");
        text.AppendLine($"| 잘못된 값 / 중복 시각 제외 행 | {a.InvalidRows:N0} / {a.DuplicateRows:N0} |");
        text.AppendLine($"| 기록이 있는 UTC 날짜 수 | {a.ObservedUtcDays} |");
        text.AppendLine($"| 연속 구간 / 30초 초과 공백 / 전체 메모리 변경 | {a.Segments} / {a.GapsOver30Seconds} / {a.TotalMemoryChanges} |");
        text.AppendLine($"| 공백을 제외한 관측 시간 | {a.ContinuousHours:F2}시간 |");
        text.AppendLine($"| 최대 표본 간격 | {a.LargestGapSeconds:F1}초 |");
        text.AppendLine($"| 여유 메모리 최저 / 최고 | {Value(a.MinimumAvailableGiB)} / {Value(a.MaximumAvailableGiB)} GiB |");
        text.AppendLine($"| 경고 기준 이하 원본 표본 | {a.LowMemorySamples:N0} |");
        text.AppendLine();
        text.AppendLine("## 학습 자료");
        text.AppendLine();
        text.AppendLine($"- 입력 이력 부족으로 제외: {a.InsufficientHistoryRows:N0}행.");
        text.AppendLine($"- 같은 구간의 5분 뒤 정답이 없어 제외: {a.MissingFutureLabelRows:N0}행.");
        text.AppendLine($"- 생성: {s.DatasetRows:N0}행. 학습 {s.TrainRows:N0} / 평가 {s.TestRows:N0} / 경계 겹침 제외 {s.PurgedRows:N0}.");
        text.AppendLine($"- 평가 시작: {Kst(s.TestStartsUtc)} KST. 평가 입력의 가장 이른 시각: {Kst(s.TestHistoryStartsUtc)} KST.");
        text.AppendLine("- 최근 5분(최소 4분·20개)의 현재값·평균·범위·표준편차·변화율을 입력으로 만듭니다.");
        text.AppendLine("- 정답은 5분 이후 첫 측정값이며 최대 15초 지연을 허용합니다. 실제 시각과 지연은 CSV에 있습니다.");
        text.AppendLine("- 마지막 20%를 평가로 보관합니다. 학습 정답 시각이 평가 입력 구간과 겹치는 행은 purged로 제외합니다.");
        text.AppendLine("- 연속된 행은 서로 겹치므로 독립된 사용 사례 수를 의미하지 않습니다. 실제 부족 사례와 다양한 사용 상황을 별도로 확보해야 합니다.");
        text.AppendLine("- dataset.csv는 전체 점검용입니다. 모델에는 train.csv만 학습시키고 test.csv로 최종 평가하세요.");
        text.AppendLine("- report.json의 featureColumns만 모델 입력으로 사용하세요. label_*, label_utc, label_delay_seconds 및 baseline_*는 입력에서 제외합니다.");
        text.AppendLine("- 원본 보존 기간은 현재 7일입니다. 이 결과 파일은 분석 당시 기록을 담으며 앱의 보존 정리를 적용받지 않습니다.");
        text.AppendLine();
        text.AppendLine("## 5분 뒤 여유 메모리 예측 오차");
        text.AppendLine();
        text.AppendLine("MAE는 평균 절대 오차, RMSE는 큰 오차에 더 민감한 값입니다. 둘 다 작을수록 좋습니다. Bias가 양수면 여유량을 실제보다 크게 예측했습니다.");
        text.AppendLine();
        text.AppendLine("| 구간 | 방식 | 평가 행 | MAE (GiB) | RMSE (GiB) | Bias (GiB) |");
        text.AppendLine("|---|---|---:|---:|---:|---:|");
        AddScores(text, "전체", s.AllRows);
        AddScores(text, "평가용", s.TestOnly);
        text.AppendLine();
        text.AppendLine("## 향후 5분 위험 판정");
        text.AppendLine();
        text.AppendLine("기준은 max(전체 메모리의 10%, 1GiB)입니다. 현재 이미 기준 이하인 시점은 사전 경고 평가에서 제외합니다. 정답은 다음 5분 동안 **관측된** 최저 여유량이 기준 이하인지입니다. 이는 '5분 뒤 값' 예측 오차와 다른 평가입니다.");
        text.AppendLine();
        text.AppendLine("| 구간 | 방식 | 대상 시점 | 실제 위험 시점 | 맞힌 위험 | 잘못된 위험 | 놓친 위험 | 정밀도 | 재현율 |");
        text.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
        AddRisks(text, "전체", s.AllRows);
        AddRisks(text, "평가용", s.TestOnly);
        text.AppendLine();
        text.AppendLine("- 정밀도: 위험으로 예측한 시점 중 실제 위험인 비율. 재현율: 실제 위험 시점 중 잡아낸 비율.");
        text.AppendLine("- 분모가 0이면 미평가입니다. 실제 위험 사례가 없으면 위험 감지 성능을 입증할 수 없습니다.");
        text.AppendLine("- 위 횟수는 시점별 판정 수입니다. 3회 연속 조건·알림 중복 억제·방해 금지·실제 발송 횟수·경고 선행 시간은 이번 평가에 포함되지 않습니다.");
        text.AppendLine("- 측정 간격 사이의 순간적인 부족은 관측할 수 없으며, 사용자가 앞으로 새 앱을 실행할지는 메모리 기록만으로 확정할 수 없습니다.");
        text.AppendLine();
        text.AppendLine("## 다음 작업");
        text.AppendLine();
        if (s.DatasetRows == 0)
            text.AppendLine("유효한 입력/정답 쌍이 없습니다. 같은 구간에서 최소 약 9분 이상 이어진 기록을 확보하세요. 학습/평가 분리에는 더 긴 기록이 필요합니다.");
        else if (s.TrainRows == 0 || s.TestRows == 0)
            text.AppendLine("시간 구간 겹침을 제거한 후 학습 또는 평가 자료가 비었습니다. 더 긴 연속 기록을 확보한 뒤 다시 분석하세요.");
        else
            text.AppendLine("학습/평가 파일을 생성했습니다. 다음 단계에서 학습 모델을 만들고 동일 평가 자료로 기존 추세와 현재값 유지 방식에 비교할 수 있습니다. 행 수만으로 충분한 학습량이나 예측 품질을 보장하지는 않습니다.");
        if (s.TestOnly.ExistingTrend.AdvanceRisk.TruePositive + s.TestOnly.ExistingTrend.AdvanceRisk.FalseNegative == 0)
            text.AppendLine("평가 자료에 향후 메모리 부족이 관측된 사전 경고 대상이 없습니다. 위험 감지·누락 성능 평가는 추가 사례가 필요합니다.");
        text.AppendLine();
        text.AppendLine("사용자 직접 검토: 사용자 요청으로 생략. 실제 앱 UI와 수집/알림 수명 검증은 별도입니다.");
        return text.ToString();
    }

    private static void AddScores(StringBuilder text, string subset, Evaluation evaluation)
    {
        foreach ((string name, BaselineScore score) in new[] { ("기존 추세", evaluation.ExistingTrend), ("현재값 유지", evaluation.CurrentValue) })
        {
            RegressionScore r = score.Regression;
            text.AppendLine($"| {subset} | {name} | {r.Count:N0} | {Value(r.MaeGiB)} | {Value(r.RmseGiB)} | {Value(r.BiasGiB)} |");
        }
    }

    private static void AddRisks(StringBuilder text, string subset, Evaluation evaluation)
    {
        foreach ((string name, BaselineScore score) in new[] { ("기존 추세", evaluation.ExistingTrend), ("현재값 유지", evaluation.CurrentValue) })
        {
            RiskScore r = score.AdvanceRisk;
            text.AppendLine($"| {subset} | {name} | {r.EligibleOrigins:N0} | {r.TruePositive + r.FalseNegative:N0} | {r.TruePositive:N0} | {r.FalsePositive:N0} | {r.FalseNegative:N0} | {Percent(r.Precision)} | {Percent(r.Recall)} |");
        }
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Value(double? value) => value?.ToString("F4", CultureInfo.InvariantCulture) ?? "미평가";
    private static string Percent(double? value) => value?.ToString("P1", CultureInfo.InvariantCulture) ?? "미평가";
    private static string Kst(DateTimeOffset? value) => value?.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "없음";
    private static void WriteNew(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
