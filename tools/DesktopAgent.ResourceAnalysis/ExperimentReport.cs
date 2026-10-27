using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.ML.Trainers.FastTree;

namespace DesktopAgent.ResourceAnalysis;

internal static class ExperimentReport
{
    public static void Write(ExperimentResult result, string directory)
    {
        PreparedData data = result.Data;
        var report = new
        {
            formatVersion = 1,
            generatedAtUtc = DateTimeOffset.UtcNow,
            algorithm = "ML.NET FastTree regression",
            packages = new { microsoftML = "5.0.0", microsoftMLFastTree = "5.0.0" },
            runtime = Environment.Version.ToString(),
            fastTreeAssembly = typeof(FastTreeRegressionTrainer).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            settings = result.Settings,
            sourceDirectory = data.Directory,
            inputSha256 = data.InputSha256,
            sourceSummary = data.SourceSummary,
            featureColumns = ReportWriter.FeatureColumns,
            target = "label_available_gib_5m",
            predictionPostprocessing = "Clamp raw Score to [0, total_gib]. model.zip contains the raw regressor only.",
            evaluationPolicy = "Fixed parameters, train.csv only for fitting; test.csv evaluated without parameter search.",
            modelSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, "model.zip")))),
            trainingRows = data.Train.Length,
            testRows = data.Test.Length,
            trainingOriginStartUtc = data.Train[0].OriginUtc,
            trainingLabelEndUtc = data.Train.Max(r => r.LabelUtc),
            testHistoryStartUtc = data.Test.Min(r => r.HistoryStartUtc),
            testOriginEndUtc = data.Test[^1].OriginUtc,
            trainingMilliseconds = result.TrainingMilliseconds,
            evaluationBatchMilliseconds = result.EvaluationMilliseconds,
            reloadMaximumDifferenceGiB = result.ReloadMaximumDifference,
            clippedPredictions = result.RawPredictions.Zip(result.Predictions, (a, b) => a != b).Count(v => v),
            model = result.ModelScore,
            rawModel = result.RawModelScore,
            baselines = result.Baselines,
            improvedBothBaselines = result.ImprovedBothBaselines,
            appAdopted = false,
            limitations = new[]
            {
                "One chronological holdout; adjacent examples overlap and are not independent.",
                "This test set is now used; future model selection needs new time periods or nested chronological validation.",
                "Predicts memory at +5 minutes, not the minimum anywhere within the next 5 minutes.",
                "Risk metrics are per-origin and exclude already-low memory, not delivered notification metrics.",
                "No positive risk cases means recall is unevaluated; safe-period errors do not validate warning quality.",
                "No app integration, alert lead-time, lifecycle, or long-run resource overhead validation in this experiment."
            }
        };
        WriteNew(Path.Combine(directory, "experiment.json"), JsonSerializer.Serialize(report, PreparedDataset.JsonOptions));
        var csv = new StringBuilder("origin_utc,label_utc,actual_gib,fasttree_raw_gib,fasttree_gib,trend_gib,current_gib,fasttree_error_gib,threshold_gib,observed_risk_next5m\n");
        for (int i = 0; i < data.Test.Length; i++)
        {
            DatasetRow row = data.Test[i];
            csv.AppendLine(string.Join(",", row.OriginUtc.ToString("O"), row.LabelUtc.ToString("O"),
                Raw(row.LabelAvailableGiB), Raw(result.RawPredictions[i]), Raw(result.Predictions[i]),
                Raw(row.TrendPredictionGiB), Raw(row.Features.CurrentGiB),
                Raw(result.Predictions[i] - row.LabelAvailableGiB), Raw(row.ThresholdGiB), row.ObservedFutureRisk ? "1" : "0"));
        }
        WriteNew(Path.Combine(directory, "predictions.csv"), csv.ToString());
        // A readable completion report is written only after all other artifacts succeeded.
        WriteNew(Path.Combine(directory, "report.md"), Markdown(result));
    }

    private static string Markdown(ExperimentResult result)
    {
        PreparedData data = result.Data;
        var text = new StringBuilder();
        text.AppendLine("# 메모리 예측 · FastTree 첫 실험");
        text.AppendLine();
        text.AppendLine("기존 학습 자료로 로컬 AI 모델을 학습하고 저장했습니다. 아래 수치는 저장한 모델을 다시 불러와 계산한 결과입니다.");
        text.AppendLine("앱의 예측기와 캐릭터 알림은 이번 실험으로 바뀌지 않았습니다.");
        text.AppendLine();
        text.AppendLine("## 평가 결과");
        text.AppendLine();
        text.AppendLine($"학습 **{data.Train.Length:N0}행**, 시간순 평가 **{data.Test.Length:N0}행**. 단위 GiB, 오차는 낮을수록 좋습니다.");
        text.AppendLine();
        text.AppendLine("| 방식 | MAE (평균 절대 오차) | RMSE (큰 오차에 더 민감) | 편향 (예측−실제) |");
        text.AppendLine("|---|---:|---:|---:|");
        TableRow(text, "FastTree", result.ModelScore.Regression);
        TableRow(text, "기존 직선 추세", result.Baselines.ExistingTrend.Regression);
        TableRow(text, "현재값 유지", result.Baselines.CurrentValue.Regression);
        text.AppendLine();
        text.AppendLine(result.ImprovedBothBaselines
            ? "**이번 평가에서 FastTree의 MAE·RMSE가 두 기준 방식보다 모두 낮았습니다.** 앱 채택과 위험 알림 품질은 추가 검증이 필요합니다."
            : "**이번 평가에서 FastTree가 두 기준 방식의 MAE·RMSE를 모두 개선하지는 못했습니다.** 이번 모델을 앱에 적용하지 않습니다.");
        text.AppendLine($"현재값 유지 대비 MAE 변화: {PercentReduction(result.ModelScore.Regression.MaeGiB, result.Baselines.CurrentValue.Regression.MaeGiB)} (양수는 오차 감소).");
        text.AppendLine($"기존 추세 대비 MAE 변화: {PercentReduction(result.ModelScore.Regression.MaeGiB, result.Baselines.ExistingTrend.Regression.MaeGiB)}.");
        text.AppendLine();
        text.AppendLine("## 학습 방법과 재현 정보");
        text.AppendLine();
        text.AppendLine("- 목표: 최근 메모리 기록에서 **5분 뒤 사용 가능 메모리**를 예측하는 회귀 모델.");
        text.AppendLine("- 입력 11개: 전체/현재 여유 메모리, 1분·5분 평균, 5분 최소·최대·표준편차, 최근 변화율, 선형 추세, 이력 길이·표본 수.");
        text.AppendLine("- Microsoft.ML / Microsoft.ML.FastTree **5.0.0**. 학습 seed20261020, 나무100, 잎8, 잎당 최소20행, 학습률0.05, 스레드1.");
        text.AppendLine("- 설정을 미리 고정한 단일 실험입니다. 평가 자료로 학습하거나 설정을 탐색하지 않았습니다.");
        text.AppendLine($"- 학습 마지막 정답: {data.Train.Max(r => r.LabelUtc):O}; 평가 최초 입력 이력: {data.Test.Min(r => r.HistoryStartUtc):O}. UTC, 겹침 없음.");
        text.AppendLine($"- 학습 시간 {N(result.TrainingMilliseconds)}ms; 평가 {data.Test.Length}개 일괄 예측 {N(result.EvaluationMilliseconds)}ms. 앱 UI 응답/지속 부하 측정값은 아닙니다.");
        text.AppendLine($"- 모델 저장/재로드의 최대 예측 차이: {Raw(result.ReloadMaximumDifference)}GiB.");
        text.AppendLine("- 예측을 0~전체 메모리로 제한했습니다. `model.zip`은 제한 전 회귀 모델이며 앱 연결 시 같은 제한 처리가 필요합니다.");
        text.AppendLine("- `experiment.json`에 원본 파일 SHA-256, 학습 설정, 원시/제한 후 지표, 모델 SHA-256을 기록했습니다.");
        text.AppendLine();
        text.AppendLine("## 위험 예측의 검증 범위");
        text.AppendLine();
        int positives = data.Test.Count(r => r.ObservedFutureRisk);
        RiskScore risk = result.ModelScore.AdvanceRisk;
        text.AppendLine($"- 평가 구간의 실제 부족 정답: **{positives}건**. 현재 이미 부족한 상태를 제외한 평가 시점: {risk.EligibleOrigins}개.");
        text.AppendLine($"- FastTree: 적중 {risk.TruePositive}, 오경보 {risk.FalsePositive}, 정상 {risk.TrueNegative}, 누락 {risk.FalseNegative}.");
        text.AppendLine($"- 정밀도 {N(risk.Precision)}, 재현율 {N(risk.Recall)}. 분모가 없으면 미평가로 표시합니다.");
        if (positives == 0) text.AppendLine("- **메모리 부족 사례가 없어 실제 부족 감지 능력은 미평가입니다.** 정상 구간의 예측 오차가 작다는 사실만으로 위험 경고 성능을 보장할 수 없습니다.");
        text.AppendLine("- 정답 위험은 다음 5분 안의 관측 최소값 기준이고, 모델은 5분 뒤 값만 예측합니다. 잠깐 떨어졌다 회복하는 상황은 별도 검증이 필요합니다.");
        text.AppendLine("- 위 건수는 서로 겹치는 시점별 판정입니다. 실제 알림 횟수, 연속 3회 규칙, 경고 선행 시간·방해 금지·중복 억제는 평가하지 않았습니다.");
        text.AppendLine();
        text.AppendLine("## 해석과 다음 단계");
        text.AppendLine();
        text.AppendLine($"- 원본 실제 관측은 {N(data.SourceSummary.Audit.ContinuousHours)}시간 / {data.SourceSummary.Audit.Segments}개 구간입니다. 행 수가 독립적인 사용 상황 수를 의미하지 않습니다.");
        text.AppendLine("- 이번 평가 자료는 이제 결과를 확인한 자료입니다. 후속 설정 변경은 새로운 시간대 자료 또는 학습 구간 안의 시간순 검증으로 평가해야 합니다.");
        text.AppendLine("- 다양한 작업과 부족 상황의 자료를 추가 확보해 수치 오차·오경보·누락·선행 시간을 확인한 뒤 앱 연결 여부를 결정합니다.");
        text.AppendLine("- 모델 학습/평가는 로컬에서 수행했습니다. 원본 DB와 준비 자료를 수정하지 않았습니다.");
        text.AppendLine();
        text.AppendLine("## 파일");
        text.AppendLine();
        text.AppendLine("- [학습 모델](model.zip)");
        text.AppendLine("- [평가 시점별 예측](predictions.csv)");
        text.AppendLine("- [설정·지표·해시](experiment.json)");
        return text.ToString();
    }

    private static void TableRow(StringBuilder text, string name, RegressionScore score) =>
        text.AppendLine($"| {name} | {N(score.MaeGiB)} | {N(score.RmseGiB)} | {N(score.BiasGiB)} |");
    private static string N(double? number) => number?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "미평가";
    private static string Raw(double number) => number.ToString("R", CultureInfo.InvariantCulture);
    private static string PercentReduction(double? model, double? baseline) =>
        baseline is > 0 && model is not null ? ((1 - model.Value / baseline.Value) * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "미평가";
    private static void WriteNew(string path, string contents)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(contents);
    }
}
