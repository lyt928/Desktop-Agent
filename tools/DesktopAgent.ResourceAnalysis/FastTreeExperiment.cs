using System.Diagnostics;
using System.Text.Json.Serialization;
using DesktopAgent.Features.ResourceMonitoring;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Trainers.FastTree;

namespace DesktopAgent.ResourceAnalysis;

[JsonConverter(typeof(JsonStringEnumConverter<ForecastTarget>))]
internal enum ForecastTarget { Available, Change }

// The feature vector is an explicit whitelist. Timestamps, baselines and future labels
// cannot silently become inputs when the CSV gains more columns.
internal sealed class ModelInput
{
    [VectorType(11)]
    public float[] Features { get; set; } = [];
    public float Label { get; set; }

    public static ModelInput From(DatasetRow row, bool training = false, ForecastTarget target = ForecastTarget.Available)
    {
        MemoryFeatures f = row.Features;
        return new ModelInput
        {
            Features = f.ToVector(),
            Label = training ? (float)(row.LabelAvailableGiB -
                (target == ForecastTarget.Change ? f.CurrentGiB : 0)) : 0
        };
    }
}

internal sealed class ModelOutput
{
    public float Score { get; set; }
}

internal sealed record FixedTrainingSettings(
    int Seed = 20261020, int NumberOfTrees = 100, int NumberOfLeaves = 8,
    int MinimumExampleCountPerLeaf = 20, double LearningRate = .05, int NumberOfThreads = 1);
internal sealed record ExperimentResult(
    PreparedData Data, FixedTrainingSettings Settings, double[] RawPredictions,
    double[] Predictions, BaselineScore ModelScore, BaselineScore RawModelScore,
    Evaluation Baselines, bool ImprovedBothBaselines, double TrainingMilliseconds,
    double EvaluationMilliseconds, double ReloadMaximumDifference);

internal static class FastTreeExperiment
{
    public static ExperimentResult Run(PreparedData data, string directory)
    {
        directory = Path.GetFullPath(directory);
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("실험 결과 경로가 이미 있습니다. 새 경로를 지정하세요.");
        var settings = new FixedTrainingSettings();
        var ml = new MLContext(seed: settings.Seed);
        var watch = Stopwatch.StartNew();
        ITransformer model = Fit(ml, data.Train, ForecastTarget.Available, settings, out DataViewSchema schema);
        double trainingMs = watch.Elapsed.TotalMilliseconds;
        Directory.CreateDirectory(directory);
        string modelPath = Path.Combine(directory, "model.zip");
        using (var stream = new FileStream(modelPath, FileMode.CreateNew, FileAccess.Write))
            ml.Model.Save(model, schema, stream);

        double[] beforeSave = Predict(ml, model, data.Test);
        ITransformer loaded = ml.Model.Load(modelPath, out _);
        watch.Restart();
        double[] raw = Predict(ml, loaded, data.Test);
        double evaluationMs = watch.Elapsed.TotalMilliseconds;
        double reloadDifference = raw.Zip(beforeSave, (a, b) => Math.Abs(a - b)).Max();
        if (reloadDifference > 1e-6)
            throw new InvalidOperationException("저장 전후 모델 예측이 달라 실험을 완료할 수 없습니다.");
        double[] predictions = raw.Select((v, i) => Math.Clamp(v, 0, data.Test[i].Features.TotalGiB)).ToArray();
        BaselineScore score = Score(data.Test, predictions);
        Evaluation baselines = MemoryDataset.Evaluate(data.Test);
        var result = new ExperimentResult(data, settings, raw, predictions, score, Score(data.Test, raw),
            baselines, ImprovesBoth(score.Regression, baselines), trainingMs, evaluationMs, reloadDifference);
        ExperimentReport.Write(result, directory);
        return result;
    }

    internal static double[] Predict(MLContext ml, ITransformer model, IReadOnlyList<DatasetRow> rows)
    {
        if (rows.Count == 0) return [];
        IDataView view = ml.Data.LoadFromEnumerable(rows.Select(r => ModelInput.From(r)));
        double[] predictions = ml.Data.CreateEnumerable<ModelOutput>(model.Transform(view), reuseRowObject: false)
            .Select(p => (double)p.Score).ToArray();
        if (predictions.Length != rows.Count || predictions.Any(v => !double.IsFinite(v)))
            throw new InvalidOperationException("모델이 유효한 예측값을 반환하지 않았습니다.");
        return predictions;
    }

    internal static ITransformer Fit(MLContext ml, IReadOnlyList<DatasetRow> rows, ForecastTarget target,
        FixedTrainingSettings settings, out DataViewSchema schema)
    {
        if (rows.Count < settings.MinimumExampleCountPerLeaf * 2)
            throw new InvalidDataException("학습 자료가 잎당 최소 표본 수의 두 배보다 적습니다.");
        IDataView training = ml.Data.LoadFromEnumerable(rows.Select(r => ModelInput.From(r, training: true, target: target)));
        schema = training.Schema;
        return ml.Regression.Trainers.FastTree(new FastTreeRegressionTrainer.Options
        {
            FeatureColumnName = nameof(ModelInput.Features),
            LabelColumnName = nameof(ModelInput.Label),
            Seed = settings.Seed,
            NumberOfTrees = settings.NumberOfTrees,
            NumberOfLeaves = settings.NumberOfLeaves,
            MinimumExampleCountPerLeaf = settings.MinimumExampleCountPerLeaf,
            LearningRate = settings.LearningRate,
            NumberOfThreads = settings.NumberOfThreads
        }).Fit(training);
    }

    internal static double[] RestoreAvailable(IReadOnlyList<DatasetRow> rows, double[] scores, ForecastTarget target)
    {
        if (rows.Count != scores.Length || scores.Any(v => !double.IsFinite(v)))
            throw new InvalidDataException("예측 행 수 또는 예측값이 잘못됐습니다.");
        return scores.Select((value, i) => Math.Clamp(value +
            (target == ForecastTarget.Change ? rows[i].Features.CurrentGiB : 0), 0, rows[i].Features.TotalGiB)).ToArray();
    }

    internal static BaselineScore Score(DatasetRow[] rows, double[] values)
    {
        if (rows.Length != values.Length || values.Any(v => !double.IsFinite(v)))
            throw new InvalidDataException("평가 행 수 또는 예측값이 잘못됐습니다.");
        // Reuse the exact same error and risk accounting as both baselines.
        var indexed = rows.Select((row, i) => row with
        {
            TrendPredictionGiB = values[i],
            TrendRisk = row.Features.CurrentGiB <= row.ThresholdGiB || values[i] <= row.ThresholdGiB
        }).ToArray();
        return MemoryDataset.Score(indexed, r => r.TrendPredictionGiB, r => r.TrendRisk);
    }

    internal static bool ImprovesBoth(RegressionScore model, Evaluation baseline) =>
        model.MaeGiB is double mae && model.RmseGiB is double rmse &&
        mae < baseline.ExistingTrend.Regression.MaeGiB && rmse < baseline.ExistingTrend.Regression.RmseGiB &&
        mae < baseline.CurrentValue.Regression.MaeGiB && rmse < baseline.CurrentValue.Regression.RmseGiB;
}
