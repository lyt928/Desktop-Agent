using DesktopAgent.Features.ResourceMonitoring;

namespace DesktopAgent.ResourceAnalysis;

internal sealed record DatasetRow(
    int Segment, DateTimeOffset OriginUtc, DateTimeOffset HistoryStartUtc, DateTimeOffset LabelUtc,
    MemoryFeatures Features, double LabelAvailableGiB, double LabelMinimumNext5MinutesGiB,
    double ThresholdGiB, double TrendPredictionGiB, bool TrendRisk, bool ObservedFutureRisk,
    string Split = "purged");

internal sealed record DataAudit(
    int RawRows, int InvalidRows, int DuplicateRows, int ValidSamples, int ObservedUtcDays,
    DateTimeOffset? FirstUtc, DateTimeOffset? LastUtc, int Segments, int GapsOver30Seconds,
    int TotalMemoryChanges, double ContinuousHours, double LargestGapSeconds,
    double? MinimumAvailableGiB, double? MaximumAvailableGiB, int LowMemorySamples,
    int InsufficientHistoryRows, int MissingFutureLabelRows);

internal sealed record RegressionScore(int Count, double? MaeGiB, double? RmseGiB, double? BiasGiB);
internal sealed record RiskScore(
    int EligibleOrigins, int TruePositive, int FalsePositive, int TrueNegative, int FalseNegative,
    double? Precision, double? Recall);
internal sealed record BaselineScore(RegressionScore Regression, RiskScore AdvanceRisk);
internal sealed record Evaluation(BaselineScore ExistingTrend, BaselineScore CurrentValue);
internal sealed record AnalysisSummary(
    int FormatVersion, DateTimeOffset GeneratedAtUtc, DataAudit Audit,
    int DatasetRows, int TrainRows, int TestRows, int PurgedRows,
    DateTimeOffset? TestStartsUtc, DateTimeOffset? TestHistoryStartsUtc,
    Evaluation AllRows, Evaluation TestOnly);
internal sealed record AnalysisResult(AnalysisSummary Summary, IReadOnlyList<DatasetRow> Rows);

internal static class MemoryDataset
{
    internal const double GiB = 1024d * 1024 * 1024;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GapLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LabelTolerance = TimeSpan.FromSeconds(15);

    public static AnalysisResult Build(SampleReadResult read)
    {
        ResourceSample[] samples = read.Samples;
        var segments = new List<List<ResourceSample>>();
        int gaps = 0, memoryChanges = 0;
        double continuousSeconds = 0, largestGap = 0;
        ResourceSample? previous = null;
        foreach (ResourceSample sample in samples)
        {
            bool split = previous is null;
            if (previous is not null)
            {
                TimeSpan distance = sample.CapturedAtUtc - previous.CapturedAtUtc;
                largestGap = Math.Max(largestGap, distance.TotalSeconds);
                if (distance > GapLimit) { gaps++; split = true; }
                if (sample.TotalPhysicalBytes != previous.TotalPhysicalBytes) { memoryChanges++; split = true; }
                if (!split) continuousSeconds += distance.TotalSeconds;
            }
            if (split) segments.Add([]);
            segments[^1].Add(sample);
            previous = sample;
        }

        var rows = new List<DatasetRow>();
        var engine = new MemoryForecastEngine();
        int insufficientHistory = 0, missingFuture = 0;
        for (int segmentId = 0; segmentId < segments.Count; segmentId++)
        {
            List<ResourceSample> segment = segments[segmentId];
            int start = 0, target = 0;
            for (int i = 0; i < segment.Count; i++)
            {
                ResourceSample current = segment[i];
                while (segment[start].CapturedAtUtc < current.CapturedAtUtc - Window) start++;
                ResourceSample[] history = segment.GetRange(start, i - start + 1).ToArray();
                MemoryForecast forecast = engine.Evaluate(history, current.CapturedAtUtc);
                if (forecast.PredictedAvailableBytes is null)
                {
                    insufficientHistory++;
                    continue;
                }
                if (current.CapturedAtUtc > DateTimeOffset.MaxValue - Window - LabelTolerance)
                {
                    missingFuture++;
                    continue;
                }
                DateTimeOffset deadline = current.CapturedAtUtc + Window;
                target = Math.Max(target, i + 1);
                while (target < segment.Count && segment[target].CapturedAtUtc < deadline) target++;
                if (target == segment.Count || segment[target].CapturedAtUtc - deadline > LabelTolerance)
                {
                    missingFuture++;
                    continue;
                }
                ResourceSample label = segment[target];
                MemoryFeatures features = MemoryFeatures.Build(history, forecast);

                // This is a LABEL only: all observations strictly after the origin and within 5 minutes.
                // The endpoint label may be up to 15s late; do not include those extra seconds here.
                double futureMinimum = segment.GetRange(i + 1, target - i)
                    .Where(s => s.CapturedAtUtc <= deadline).Min(s => s.AvailablePhysicalBytes) / GiB;
                double threshold = forecast.WarningThresholdBytes!.Value / GiB;
                rows.Add(new DatasetRow(segmentId + 1, current.CapturedAtUtc, history[0].CapturedAtUtc,
                    label.CapturedAtUtc, features, label.AvailablePhysicalBytes / GiB, futureMinimum,
                    threshold, forecast.PredictedAvailableBytes.Value / GiB,
                    forecast.Status == MemoryForecastStatus.Risk, futureMinimum <= threshold));
            }
        }

        // Hold out the latest 20% of eligible origins. Purge training rows whose future
        // labels overlap ANY of the held-out history, not just its prediction timestamps.
        int splitIndex = rows.Count < 2 ? 0 : Math.Clamp((int)(rows.Count * .8), 1, rows.Count - 1);
        DatasetRow? firstTest = rows.Count == 0 ? null : rows[splitIndex];
        for (int i = 0; i < rows.Count; i++)
            rows[i] = rows[i] with
            {
                Split = i >= splitIndex ? "test" :
                    rows[i].LabelUtc < firstTest!.HistoryStartUtc ? "train" : "purged"
            };

        var audit = new DataAudit(read.RawRows, read.InvalidRows, read.DuplicateRows, samples.Length,
            samples.Select(s => s.CapturedAtUtc.UtcDateTime.Date).Distinct().Count(),
            samples.Length == 0 ? null : samples[0].CapturedAtUtc,
            samples.Length == 0 ? null : samples[^1].CapturedAtUtc,
            segments.Count, gaps, memoryChanges, continuousSeconds / 3600, largestGap,
            samples.Length == 0 ? null : samples.Min(s => s.AvailablePhysicalBytes) / GiB,
            samples.Length == 0 ? null : samples.Max(s => s.AvailablePhysicalBytes) / GiB,
            samples.Count(s => s.AvailablePhysicalBytes <= Math.Max((long)GiB, (long)(s.TotalPhysicalBytes * .1))),
            insufficientHistory, missingFuture);
        DatasetRow[] test = rows.Where(r => r.Split == "test").ToArray();
        var summary = new AnalysisSummary(1, DateTimeOffset.UtcNow, audit, rows.Count,
            rows.Count(r => r.Split == "train"), test.Length, rows.Count(r => r.Split == "purged"),
            firstTest?.OriginUtc, firstTest?.HistoryStartUtc, Evaluate(rows), Evaluate(test));
        return new AnalysisResult(summary, rows);
    }

    internal static Evaluation Evaluate(IReadOnlyList<DatasetRow> rows) =>
        new(Score(rows, r => r.TrendPredictionGiB, r => r.TrendRisk),
            Score(rows, r => r.Features.CurrentGiB, r => r.Features.CurrentGiB <= r.ThresholdGiB));

    internal static BaselineScore Score(IReadOnlyList<DatasetRow> rows,
        Func<DatasetRow, double> prediction, Func<DatasetRow, bool> predictsRisk)
    {
        double[] errors = rows.Select(r => prediction(r) - r.LabelAvailableGiB).ToArray();
        RegressionScore regression = errors.Length == 0
            ? new(0, null, null, null)
            : new(errors.Length, errors.Average(Math.Abs), Math.Sqrt(errors.Average(e => e * e)), errors.Average());
        // Already-low origins measure detection, not advance warning; report them separately in the audit.
        DatasetRow[] eligible = rows.Where(r => r.Features.CurrentGiB > r.ThresholdGiB).ToArray();
        int tp = 0, fp = 0, tn = 0, fn = 0;
        foreach (DatasetRow row in eligible)
        {
            if (predictsRisk(row)) { if (row.ObservedFutureRisk) tp++; else fp++; }
            else { if (row.ObservedFutureRisk) fn++; else tn++; }
        }
        return new BaselineScore(regression, new RiskScore(eligible.Length, tp, fp, tn, fn,
            tp + fp == 0 ? null : (double)tp / (tp + fp),
            tp + fn == 0 ? null : (double)tp / (tp + fn)));
    }
}
