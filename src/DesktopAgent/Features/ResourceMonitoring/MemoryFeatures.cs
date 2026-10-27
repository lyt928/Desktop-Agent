using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Features.ResourceMonitoring;

// This file is compiled by both the application and offline training tool.
internal sealed record MemoryFeatures(
    double TotalGiB, double CurrentGiB, double Mean1MinuteGiB, double Mean5MinutesGiB,
    double Minimum5MinutesGiB, double Maximum5MinutesGiB, double StdDev5MinutesGiB,
    double RecentChangeGiBPerMinute, double TrendGiBPerMinute, double HistorySeconds, int HistorySamples)
{
    internal const double GiB = 1024d * 1024 * 1024;
    internal static readonly string[] Columns =
    [
        "total_gib", "current_available_gib", "mean_1m_gib", "mean_5m_gib",
        "min_5m_gib", "max_5m_gib", "stddev_5m_gib", "recent_change_gib_per_minute",
        "trend_gib_per_minute", "history_seconds", "history_samples"
    ];

    internal float[] ToVector() =>
    [
        (float)TotalGiB, (float)CurrentGiB, (float)Mean1MinuteGiB, (float)Mean5MinutesGiB,
        (float)Minimum5MinutesGiB, (float)Maximum5MinutesGiB, (float)StdDev5MinutesGiB,
        (float)RecentChangeGiBPerMinute, (float)TrendGiBPerMinute, (float)HistorySeconds, HistorySamples
    ];

    internal static MemoryFeatures Build(IReadOnlyList<ResourceSample> history, MemoryForecast forecast)
    {
        if (history.Count == 0 || forecast.PredictedAvailableBytes is null || forecast.TrendBytesPerSecond is null)
            throw new InvalidOperationException("예측에 필요한 메모리 이력이 부족합니다.");
        ResourceSample current = history[^1];
        double mean = history.Average(s => s.AvailablePhysicalBytes / GiB);
        ResourceSample[] minute = history.Where(s => s.CapturedAtUtc >= current.CapturedAtUtc - TimeSpan.FromMinutes(1)).ToArray();
        double minuteSpan = (current.CapturedAtUtc - minute[0].CapturedAtUtc).TotalMinutes;
        return new MemoryFeatures(current.TotalPhysicalBytes / GiB, current.AvailablePhysicalBytes / GiB,
            minute.Average(s => s.AvailablePhysicalBytes / GiB), mean,
            history.Min(s => s.AvailablePhysicalBytes) / GiB,
            history.Max(s => s.AvailablePhysicalBytes) / GiB,
            Math.Sqrt(history.Average(s => Math.Pow(s.AvailablePhysicalBytes / GiB - mean, 2))),
            minuteSpan > 0 ? (current.AvailablePhysicalBytes - minute[0].AvailablePhysicalBytes) / GiB / minuteSpan : 0,
            forecast.TrendBytesPerSecond.Value * 60 / GiB,
            (current.CapturedAtUtc - history[0].CapturedAtUtc).TotalSeconds, history.Count);
    }
}
