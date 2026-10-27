using Microsoft.ML;

namespace DesktopAgent.ResourceAnalysis;

internal sealed record ChronologicalFold(int Number, DatasetRow[] Train, DatasetRow[] Validation, int Purged);
internal sealed record ForecastComparison(BaselineScore Available, BaselineScore Change, Evaluation Baselines);
internal sealed record ComparedPrediction(
    int Fold, DatasetRow Row, double AvailableRaw, double ChangeRaw, double AvailableGiB, double ChangeGiB);
internal sealed record FoldResult(
    int Number, int TrainRows, int ValidationRows, int PurgedRows,
    DateTimeOffset? TrainingLabelEndUtc, DateTimeOffset? ValidationHistoryStartUtc,
    DateTimeOffset? ValidationOriginEndUtc, string? SkippedReason, ForecastComparison? Scores);
internal sealed record SavedForecast(
    ForecastTarget Target, string FileName, int TrainingRows, double ReloadMaximumDifferenceGiB);
internal sealed record FutureEvaluation(
    string Status, string? DatabasePath, DateTimeOffset HistoryMustStartAfterUtc,
    DataAudit? Audit, int EligibleRows, int ExcludedKnownRows,
    DateTimeOffset? FirstOriginUtc, DateTimeOffset? LastOriginUtc, ForecastComparison? Scores);
internal sealed record ChronologicalResult(
    PreparedTrainingData Data, FixedTrainingSettings Settings, FoldResult[] Folds,
    ForecastComparison? ValidationScores, ForecastTarget? PreferredAi,
    SavedForecast[] Models, ComparedPrediction[] ValidationPredictions,
    FutureEvaluation Future, ComparedPrediction[] FuturePredictions);

internal static class ChronologicalExperiment
{
    internal const int FoldCount = 3;
    internal const int MinimumValidationRows = 20;
    internal const int MinimumFutureRows = 30;

    internal static ChronologicalFold[] Split(DatasetRow[] rows)
    {
        if (rows.Any(r => r.Split != "train") || rows.Zip(rows.Skip(1), (a, b) => a.OriginUtc < b.OriginUtc).Any(v => !v))
            throw new InvalidDataException("시간순 비교에는 정렬된 train 자료만 사용할 수 있습니다.");
        var folds = new List<ChronologicalFold>();
        for (int fold = 0; fold < FoldCount; fold++)
        {
            int start = rows.Length * (fold + 2) / 5;
            int end = rows.Length * (fold + 3) / 5;
            DatasetRow[] validation = rows[start..end];
            DateTimeOffset boundary = validation.Length == 0 ? DateTimeOffset.MinValue : validation.Min(r => r.HistoryStartUtc);
            DatasetRow[] training = rows[..start].Where(r => r.LabelUtc < boundary).ToArray();
            folds.Add(new ChronologicalFold(fold + 1, training, validation, start - training.Length));
        }
        return folds.ToArray();
    }

    public static ChronologicalResult Run(PreparedTrainingData data, string directory, string? futureDatabase, TextWriter progress)
    {
        directory = Path.GetFullPath(directory);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("실험 결과 경로가 이미 있습니다. 새 경로를 지정하세요.");
        if (futureDatabase is not null)
        {
            futureDatabase = Path.GetFullPath(futureDatabase);
            if (!File.Exists(futureDatabase)) throw new FileNotFoundException("새 기간 평가용 DB가 없습니다.", futureDatabase);
        }
        var settings = new FixedTrainingSettings();
        var folds = new List<FoldResult>();
        var predictions = new List<ComparedPrediction>();
        foreach (ChronologicalFold fold in Split(data.Train))
        {
            string? skipped = fold.Train.Length < settings.MinimumExampleCountPerLeaf * 2 ? "학습 자료 40행 미만" :
                fold.Validation.Length < MinimumValidationRows ? "검증 자료 20행 미만" : null;
            ForecastComparison? scores = null;
            if (skipped is null)
            {
                // This executable boundary check is also recorded in each fold's report.
                if (fold.Train.Max(r => r.LabelUtc) >= fold.Validation.Min(r => r.HistoryStartUtc))
                    throw new InvalidDataException("학습 정답과 검증 이력이 겹칩니다.");
                var availableContext = new MLContext(seed: settings.Seed);
                var changeContext = new MLContext(seed: settings.Seed);
                var availableModel = FastTreeExperiment.Fit(availableContext, fold.Train, ForecastTarget.Available, settings, out _);
                var changeModel = FastTreeExperiment.Fit(changeContext, fold.Train, ForecastTarget.Change, settings, out _);
                ComparedPrediction[] current = Predict(fold.Number, fold.Validation,
                    availableContext, availableModel, changeContext, changeModel);
                scores = Evaluate(current);
                predictions.AddRange(current);
            }
            folds.Add(new FoldResult(fold.Number, fold.Train.Length, fold.Validation.Length, fold.Purged,
                fold.Train.Length == 0 ? null : fold.Train.Max(r => r.LabelUtc),
                fold.Validation.Length == 0 ? null : fold.Validation.Min(r => r.HistoryStartUtc),
                fold.Validation.Length == 0 ? null : fold.Validation[^1].OriginUtc, skipped, scores));
            progress.WriteLine($"시간순 비교 {fold.Number}/3: 학습 {fold.Train.Length} / 검증 {fold.Validation.Length} / 경계 제외 {fold.Purged}" +
                (skipped is null ? "" : $" — {skipped}"));
        }
        if (predictions.Select(p => p.Row.OriginUtc).Distinct().Count() != predictions.Count)
            throw new InvalidDataException("검증 시점이 여러 구간에 중복됐습니다.");
        ForecastComparison? validationScores = predictions.Count == 0 ? null : Evaluate(predictions.ToArray());
        ForecastTarget? preferred = folds.All(f => f.Scores is not null) && validationScores is not null
            ? Choose(validationScores) : null;
        // Freeze the selection BEFORE opening any later observations. Even a bad fresh
        // result cannot change this selection or cause parameter search in this command.
        Directory.CreateDirectory(directory);
        ChronologicalReport.WriteSelection(directory, data, settings, folds.ToArray(), validationScores, preferred);
        progress.WriteLine($"학습 구간 안의 비교 완료. 선호 AI: {preferred?.ToString() ?? "자료 부족으로 미선택"}");

        var finalAvailableContext = new MLContext(seed: settings.Seed);
        var finalChangeContext = new MLContext(seed: settings.Seed);
        (ITransformer available, SavedForecast availableSaved) = SaveAndReload(finalAvailableContext, data.Train,
            ForecastTarget.Available, settings, directory, "available-model.zip");
        (ITransformer change, SavedForecast changeSaved) = SaveAndReload(finalChangeContext, data.Train,
            ForecastTarget.Change, settings, directory, "change-model.zip");
        DateTimeOffset cutoff = data.SourceSummary.Audit.LastUtc!.Value;
        var future = new FutureEvaluation("not-requested", null, cutoff, null, 0, 0, null, null, null);
        ComparedPrediction[] futurePredictions = [];
        if (futureDatabase is not null)
        {
            progress.WriteLine("선택을 고정한 뒤 새 기간 자료를 읽기 전용으로 확인합니다.");
            AnalysisResult snapshot = MemoryDataset.Build(SampleReader.Read(futureDatabase));
            DatasetRow[] fresh = snapshot.Rows.Where(r => r.HistoryStartUtc > cutoff)
                .Select(r => r with { Split = "future" }).ToArray();
            ReportWriter.WriteCsv(Path.Combine(directory, "future-evaluation.csv"), fresh);
            bool enough = fresh.Length >= MinimumFutureRows;
            if (enough)
                futurePredictions = Predict(0, fresh, finalAvailableContext, available, finalChangeContext, change);
            future = new FutureEvaluation(enough ? "evaluated" : "insufficient-data", futureDatabase, cutoff,
                snapshot.Summary.Audit, fresh.Length, snapshot.Rows.Count - fresh.Length,
                fresh.Length == 0 ? null : fresh[0].OriginUtc, fresh.Length == 0 ? null : fresh[^1].OriginUtc,
                enough ? Evaluate(futurePredictions) : null);
        }
        var result = new ChronologicalResult(data, settings, folds.ToArray(), validationScores, preferred,
            [availableSaved, changeSaved], predictions.ToArray(), future, futurePredictions);
        ChronologicalReport.Write(result, directory);
        return result;
    }

    private static (ITransformer Model, SavedForecast Saved) SaveAndReload(MLContext ml, DatasetRow[] train,
        ForecastTarget target, FixedTrainingSettings settings, string directory, string fileName)
    {
        ITransformer model = FastTreeExperiment.Fit(ml, train, target, settings, out DataViewSchema schema);
        string path = Path.Combine(directory, fileName);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            ml.Model.Save(model, schema, stream);
        double[] before = FastTreeExperiment.Predict(ml, model, train);
        ITransformer loaded = ml.Model.Load(path, out _);
        double[] after = FastTreeExperiment.Predict(ml, loaded, train);
        double difference = before.Zip(after, (a, b) => Math.Abs(a - b)).Max();
        if (difference > 1e-6) throw new InvalidOperationException("모델 저장 전후 예측이 달라 실험을 중단합니다.");
        return (loaded, new SavedForecast(target, fileName, train.Length, difference));
    }

    private static ComparedPrediction[] Predict(int fold, DatasetRow[] rows, MLContext availableContext,
        ITransformer available, MLContext changeContext, ITransformer change)
    {
        double[] availableRaw = FastTreeExperiment.Predict(availableContext, available, rows);
        double[] changeRaw = FastTreeExperiment.Predict(changeContext, change, rows);
        double[] availableValues = FastTreeExperiment.RestoreAvailable(rows, availableRaw, ForecastTarget.Available);
        double[] changeValues = FastTreeExperiment.RestoreAvailable(rows, changeRaw, ForecastTarget.Change);
        return rows.Select((row, i) => new ComparedPrediction(fold, row, availableRaw[i], changeRaw[i],
            availableValues[i], changeValues[i])).ToArray();
    }

    private static ForecastComparison Evaluate(ComparedPrediction[] predictions)
    {
        DatasetRow[] rows = predictions.Select(p => p.Row).ToArray();
        return new ForecastComparison(FastTreeExperiment.Score(rows, predictions.Select(p => p.AvailableGiB).ToArray()),
            FastTreeExperiment.Score(rows, predictions.Select(p => p.ChangeGiB).ToArray()), MemoryDataset.Evaluate(rows));
    }

    private static ForecastTarget Choose(ForecastComparison scores)
    {
        RegressionScore a = scores.Available.Regression, c = scores.Change.Regression;
        return c.MaeGiB < a.MaeGiB || (c.MaeGiB == a.MaeGiB && c.RmseGiB < a.RmseGiB)
            ? ForecastTarget.Change : ForecastTarget.Available;
    }
}
