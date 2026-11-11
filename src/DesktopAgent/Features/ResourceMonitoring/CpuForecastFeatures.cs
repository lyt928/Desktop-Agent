using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed record CpuForecastFeatures(double Current, double Mean30, double Mean60, double Mean120,
    double Minimum, double Maximum, double StandardDeviation, double TrendPerMinute)
{
    internal static readonly string[] Columns = { "current", "mean_30s", "mean_60s", "mean_120s", "min_120s", "max_120s", "stddev_120s", "trend_per_minute" };
    internal float[] Vector() => new[] { (float)Current, (float)Mean30, (float)Mean60, (float)Mean120,
        (float)Minimum, (float)Maximum, (float)StandardDeviation, (float)TrendPerMinute };

    internal static bool TryBuild(IReadOnlyList<ResourceSample> samples, DateTimeOffset now, out CpuForecastFeatures? features)
    {
        features = null;
        var recent = samples.Where(s => s.CapturedAtUtc <= now && s.CapturedAtUtc >= now.AddSeconds(-120))
            .OrderBy(s => s.CapturedAtUtc).ToArray();
        if (recent.Length < 10 || now - recent[^1].CapturedAtUtc > TimeSpan.FromSeconds(25) ||
            recent[^1].CapturedAtUtc - recent[0].CapturedAtUtc < TimeSpan.FromSeconds(100) ||
            recent.Any(s => s.CpuUsagePercent is not { } c || !double.IsFinite(c) || c is < 0 or > 100)) return false;
        for (int i = 1; i < recent.Length; i++)
            if (recent[i].CapturedAtUtc <= recent[i - 1].CapturedAtUtc || recent[i].CapturedAtUtc - recent[i - 1].CapturedAtUtc > TimeSpan.FromSeconds(25)) return false;
        double mean = recent.Average(s => s.CpuUsagePercent!.Value);
        double span = (recent[^1].CapturedAtUtc - recent[0].CapturedAtUtc).TotalMinutes;
        features = new(recent[^1].CpuUsagePercent!.Value,
            recent.Where(s => s.CapturedAtUtc >= now.AddSeconds(-30)).Average(s => s.CpuUsagePercent!.Value),
            recent.Where(s => s.CapturedAtUtc >= now.AddSeconds(-60)).Average(s => s.CpuUsagePercent!.Value), mean,
            recent.Min(s => s.CpuUsagePercent!.Value), recent.Max(s => s.CpuUsagePercent!.Value),
            Math.Sqrt(recent.Average(s => Math.Pow(s.CpuUsagePercent!.Value - mean, 2))),
            (recent[^1].CpuUsagePercent!.Value - recent[0].CpuUsagePercent!.Value) / span);
        return true;
    }
}
