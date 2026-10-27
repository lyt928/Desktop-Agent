using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopAgent.ResourceAnalysis;

internal static class ChronologicalReport
{
    internal static void WriteSelection(string directory, PreparedTrainingData data, FixedTrainingSettings settings,
        FoldResult[] folds, ForecastComparison? scores, ForecastTarget? preferred) =>
        WriteJson(Path.Combine(directory, "selection.json"), new
        {
            formatVersion = 1,
            frozenAtUtc = DateTimeOffset.UtcNow,
            sourceDirectory = data.Directory,
            inputSha256 = data.InputSha256,
            settings,
            featureColumns = ReportWriter.FeatureColumns,
            folds,
            validationScores = scores,
            preferredAi = preferred,
            selectionRule = "Lowest pooled validation MAE; ties use RMSE, then Available. All 3 folds required.",
            oldTestUsed = false,
            newObservationsReadAtSelection = false,
            futureHistoryMustStartAfterUtc = data.SourceSummary.Audit.LastUtc,
            minimumFutureRows = ChronologicalExperiment.MinimumFutureRows,
            availableModelOutput = "Score in GiB; clamp to [0,total_gib].",
            changeModelOutput = "Score is change in GiB; add CURRENT available GiB, then clamp to [0,total_gib]."
        });

    internal static void Write(ChronologicalResult result, string directory)
    {
        WritePredictions(Path.Combine(directory, "validation-predictions.csv"), result.ValidationPredictions);
        WritePredictions(Path.Combine(directory, "future-predictions.csv"), result.FuturePredictions);
        string[] artifacts = Directory.GetFiles(directory);
        var hashes = artifacts.ToDictionary(path => Path.GetFileName(path), path =>
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        BaselineScore? preferredFuture = result.PreferredAi is ForecastTarget choice && result.Future.Scores is ForecastComparison scores
            ? choice == ForecastTarget.Change ? scores.Change : scores.Available : null;
        WriteJson(Path.Combine(directory, "chronological.json"), new
        {
            formatVersion = 1,
            generatedAtUtc = DateTimeOffset.UtcNow,
            packages = new { microsoftML = "5.0.0", microsoftMLFastTree = "5.0.0" },
            settings = result.Settings,
            sourceDirectory = result.Data.Directory,
            inputSha256 = result.Data.InputSha256,
            artifactSha256 = hashes,
            sourceLastObservationUtc = result.Data.SourceSummary.Audit.LastUtc,
            sourceTrainRows = result.Data.Train.Length,
            originalTestReadOrReevaluated = false,
            folds = result.Folds,
            validationScores = result.ValidationScores,
            preferredAi = result.PreferredAi,
            savedModels = result.Models,
            future = result.Future,
            preferredImprovesBothBaselinesOnFuture = preferredFuture is null ? (bool?)null :
                FastTreeExperiment.ImprovesBoth(preferredFuture.Regression, result.Future.Scores!.Baselines),
            appAdopted = false,
            limitations = new[]
            {
                "The original test informed the proposal; internal validation is model development, not new final evidence.",
                "Feature/label time overlap is purged; adjacent rows within a validation period remain correlated.",
                "Future evaluation means newer than the input snapshot; this command is not a global registry of previously evaluated periods.",
                "No automatic parameter search, fresh-result selection changes, runtime integration, or risk alert validation.",
                "The primary target is memory at +5 minutes, not the minimum within the next 5 minutes."
            }
        });
        WriteNew(Path.Combine(directory, "report.md"), Markdown(result));
    }

    private static string Markdown(ChronologicalResult r)
    {
        var text = new StringBuilder();
        text.AppendLine("# 메모리 변화량 모델 · 시간순 비교");
        text.AppendLine();
        text.AppendLine("같은 FastTree 설정으로 **5분 뒤 용량을 직접 예측**하는 모델과 **5분 동안의 변화량을 예측**하는 모델을 비교했습니다.");
        text.AppendLine("변화량 모델의 최종 용량 = 현재 여유 메모리 + 예측 변화량. 두 방식 모두 최종값을 0~전체 메모리로 제한합니다.");
        text.AppendLine();
        text.AppendLine("## 1. 기존 학습 자료 안의 시간순 비교");
        text.AppendLine();
        text.AppendLine($"기존 train **{r.Data.Train.Length:N0}행**만 사용했습니다. 앞40%/60%/80%를 학습 후보로 삼고 바로 다음20%씩 검증했습니다.");
        text.AppendLine("각 경계에서 학습 정답이 검증 입력 이력과 겹치는 행을 제외했습니다. 기존 test.csv는 열거나 재평가하지 않았습니다.");
        text.AppendLine();
        text.AppendLine("| 구간 | 학습 행 | 검증 행 | 경계 제외 | 직접 예측 MAE | 변화량 MAE | 현재값 MAE |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (FoldResult f in r.Folds)
            text.AppendLine($"| {f.Number}{(f.SkippedReason is null ? "" : " 미평가")} | {f.TrainRows} | {f.ValidationRows} | {f.PurgedRows} | {N(f.Scores?.Available.Regression.MaeGiB)} | {N(f.Scores?.Change.Regression.MaeGiB)} | {N(f.Scores?.Baselines.CurrentValue.Regression.MaeGiB)} |");
        text.AppendLine();
        text.AppendLine("### 검증 전체 합산");
        text.AppendLine();
        ComparisonTable(text, r.ValidationScores);
        text.AppendLine();
        text.AppendLine($"**학습 구간 안에서 선택한 AI: {Name(r.PreferredAi)}.** 합산 MAE가 낮은 모델, 동률이면 RMSE가 낮은 모델을 고릅니다. 세 구간을 모두 평가할 수 없으면 미선택입니다.");
        text.AppendLine("이 선택은 `selection.json`으로 먼저 고정한 뒤 새 DB를 읽었습니다. 선호 AI 선택은 앱 채택이나 기준선보다 우수하다는 뜻이 아닙니다.");
        text.AppendLine();
        text.AppendLine("## 2. 기존 스냅샷 이후 자료의 별도 평가");
        text.AppendLine();
        text.AppendLine($"이력 시작이 **{r.Future.HistoryMustStartAfterUtc:O} UTC**보다 나중인 행만 허용합니다. 이전 관측값이 입력 이력에 섞이는 행도 제외합니다.");
        text.AppendLine($"새 평가 후보 {r.Future.EligibleRows:N0}행 / 이전 구간 제외 {r.Future.ExcludedKnownRows:N0}행. 최소30행은 실행 조건이며 통계적 충분성을 뜻하지 않습니다.");
        text.AppendLine();
        if (r.Future.Scores is null)
        {
            text.AppendLine(r.Future.Status == "not-requested"
                ? "**새 기간 평가를 요청하지 않았습니다.** 새 수집 DB를 지정하면 별도 평가를 할 수 있습니다."
                : "**새 기간 자료가 부족하여 최종 성능은 미평가입니다.** 저장한 모델과 내부 비교만 완료했습니다.");
        }
        else
        {
            text.AppendLine($"평가 예측 시점: {r.Future.FirstOriginUtc:O} ~ {r.Future.LastOriginUtc:O} (UTC).");
            text.AppendLine();
            ComparisonTable(text, r.Future.Scores);
            text.AppendLine();
            if (r.PreferredAi is ForecastTarget target)
            {
                BaselineScore chosen = target == ForecastTarget.Change ? r.Future.Scores.Change : r.Future.Scores.Available;
                bool improved = FastTreeExperiment.ImprovesBoth(chosen.Regression, r.Future.Scores.Baselines);
                text.AppendLine(improved
                    ? $"**미리 선택한 {Name(target)}은 이번 새 기간에서 두 기준선의 MAE·RMSE를 모두 개선했습니다.** 기간이 더 바뀌어도 유지되는지는 후속입니다."
                    : $"**미리 선택한 {Name(target)}은 이번 새 기간에서 두 기준선의 MAE·RMSE를 모두 개선하지 못했습니다.** 새 결과에 맞춰 모델을 다시 선택하거나 설정을 바꾸지 않았습니다.");
            }
            text.AppendLine();
            text.AppendLine("### 부족 위험의 시점별 판정");
            text.AppendLine();
            text.AppendLine("| 방식 | 적중 | 오경보 | 정상 | 누락 | 정밀도 | 재현율 |");
            text.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
            RiskRow(text, "직접 예측 AI", r.Future.Scores.Available.AdvanceRisk);
            RiskRow(text, "변화량 AI", r.Future.Scores.Change.AdvanceRisk);
            RiskRow(text, "직선 추세", r.Future.Scores.Baselines.ExistingTrend.AdvanceRisk);
            RiskRow(text, "현재값 유지", r.Future.Scores.Baselines.CurrentValue.AdvanceRisk);
            if (r.FuturePredictions.All(p => !p.Row.ObservedFutureRisk))
                text.AppendLine("\n**이 기간에도 실제 부족 정답이 없어 부족 감지 능력은 미평가입니다.**");
        }
        text.AppendLine();
        text.AppendLine("## 학습·저장 및 해석");
        text.AppendLine();
        text.AppendLine("- 같은11개 특징, ML.NET/FastTree5.0.0, seed20261020·나무100·잎8·잎당20행·학습률0.05·스레드1. 모델 설정을 탐색하지 않았습니다.");
        text.AppendLine("- 최종 두 모델은 기존 train 전체로만 다시 학습해 저장했습니다. 검증 구간을 합친 수치는 구간별 평가 당시 모델의 예측으로 계산했습니다.");
        foreach (SavedForecast model in r.Models)
            text.AppendLine($"- `{model.FileName}`: {model.TrainingRows}행 학습, 저장/재로드 최대 예측차 {N(model.ReloadMaximumDifferenceGiB)}GiB.");
        text.AppendLine("- 변화량 ZIP의 `Score`는 증감량입니다. 현재 여유 GiB를 더하고 0~전체 메모리로 제한해야 합니다. 직접 예측 ZIP의 `Score`는 용량입니다.");
        text.AppendLine("- 인접한 검증 행은 서로 겹치는 이력을 사용하므로 독립적인 사용 상황 수가 아닙니다. 검증 합산 수치를 새로운 기간의 최종 성능으로 간주하지 않습니다.");
        text.AppendLine("- 시간순 비교 제안에는 이전 평가 결과가 참고됐습니다. 새 기간도 한번 결과를 확인했으면 이후 변경의 최종 평가에 반복 사용하지 않습니다.");
        text.AppendLine("- 새 기간 경계는 입력 폴더 기준입니다. 이 도구가 다른 실험에서 이미 평가한 모든 기간을 자동 추적하지는 않습니다.");
        text.AppendLine("- 5분 뒤 여유 용량과 그 사이의 일시적인 부족은 다릅니다. 위험 판정은 현재 이미 부족한 시점을 제외하며 실제 알림 횟수·선행 시간·연속3회 규칙은 평가하지 않았습니다.");
        text.AppendLine("- 원본 CSV/DB와 앱 예측기·수집/알림 설정을 변경하지 않았습니다. 앱 적용은 후속입니다.");
        text.AppendLine();
        text.AppendLine("## 저장 파일");
        text.AppendLine();
        text.AppendLine("- [선택 고정 기록](selection.json) · [전체 설정/지표/해시](chronological.json)");
        text.AppendLine("- [시간순 검증 예측](validation-predictions.csv) · [새 기간 예측](future-predictions.csv)");
        if (r.Future.DatabasePath is not null) text.AppendLine("- [새 기간 평가에 사용한 특징/정답 스냅샷](future-evaluation.csv)");
        text.AppendLine("- [변화량 모델](change-model.zip) · [직접 예측 모델](available-model.zip)");
        return text.ToString();
    }

    private static void ComparisonTable(StringBuilder text, ForecastComparison? scores)
    {
        if (scores is null) { text.AppendLine("평가 자료 부족으로 미평가입니다."); return; }
        text.AppendLine("| 방식 | MAE (GiB) ↓ | RMSE (GiB) ↓ | 편향 (GiB) |");
        text.AppendLine("|---|---:|---:|---:|");
        Row(text, "변화량 AI", scores.Change.Regression);
        Row(text, "직접 예측 AI", scores.Available.Regression);
        Row(text, "직선 추세", scores.Baselines.ExistingTrend.Regression);
        Row(text, "현재값 유지", scores.Baselines.CurrentValue.Regression);
    }
    private static void Row(StringBuilder text, string name, RegressionScore score) =>
        text.AppendLine($"| {name} | {N(score.MaeGiB)} | {N(score.RmseGiB)} | {N(score.BiasGiB)} |");
    private static void RiskRow(StringBuilder text, string name, RiskScore risk) =>
        text.AppendLine($"| {name} | {risk.TruePositive} | {risk.FalsePositive} | {risk.TrueNegative} | {risk.FalseNegative} | {N(risk.Precision)} | {N(risk.Recall)} |");
    private static string Name(ForecastTarget? target) => target switch
    {
        ForecastTarget.Change => "변화량 모델", ForecastTarget.Available => "직접 용량 예측 모델", _ => "자료 부족으로 미선택"
    };
    private static string N(double? value) => value?.ToString("0.0000", CultureInfo.InvariantCulture) ?? "미평가";
    private static string Raw(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static void WritePredictions(string path, ComparedPrediction[] rows)
    {
        var csv = new StringBuilder("fold,origin_utc,label_utc,actual_gib,current_gib,available_raw_gib,change_raw_gib,available_prediction_gib,change_prediction_gib,trend_gib,threshold_gib,observed_risk_next5m\n");
        foreach (ComparedPrediction p in rows)
            csv.AppendLine(string.Join(",", p.Fold.ToString(CultureInfo.InvariantCulture), p.Row.OriginUtc.ToString("O"),
                p.Row.LabelUtc.ToString("O"), Raw(p.Row.LabelAvailableGiB), Raw(p.Row.Features.CurrentGiB),
                Raw(p.AvailableRaw), Raw(p.ChangeRaw), Raw(p.AvailableGiB), Raw(p.ChangeGiB),
                Raw(p.Row.TrendPredictionGiB), Raw(p.Row.ThresholdGiB), p.Row.ObservedFutureRisk ? "1" : "0"));
        WriteNew(path, csv.ToString());
    }
    private static void WriteJson(string path, object contents) =>
        WriteNew(path, JsonSerializer.Serialize(contents, PreparedDataset.JsonOptions));
    private static void WriteNew(string path, string contents)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(contents);
    }
}
