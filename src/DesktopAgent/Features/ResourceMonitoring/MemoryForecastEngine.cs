using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class MemoryForecastEngine
{
    private static readonly TimeSpan Horizon = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinimumHistory = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan MaximumSampleAge = TimeSpan.FromSeconds(30);
    private const int MinimumSamples = 20;
    private const long OneGibibyte = 1024L * 1024 * 1024;
    private const double WarningFraction = 0.10;

    public MemoryForecast Evaluate(IReadOnlyList<ResourceSample> samples, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(samples);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        ResourceSample[] recent = GetRecent(samples, now);

        if (recent.Length == 0 || now - recent[^1].CapturedAtUtc > MaximumSampleAge)
        {
            return new MemoryForecast(
                MemoryForecastStatus.Unavailable, now, null, null, null, null, recent.Length,
                "메모리 정보를 지금 읽을 수 없습니다.");
        }

        ResourceSample latest = recent[^1];
        long threshold = Math.Max(OneGibibyte, (long)(latest.TotalPhysicalBytes * WarningFraction));
        for (int index = 1; index < recent.Length; index++)
        {
            if (recent[index].CapturedAtUtc - recent[index - 1].CapturedAtUtc > MaximumSampleAge ||
                recent[index].CapturedAtUtc <= recent[index - 1].CapturedAtUtc ||
                recent[index].TotalPhysicalBytes != latest.TotalPhysicalBytes ||
                recent[index - 1].TotalPhysicalBytes != latest.TotalPhysicalBytes)
            {
                return new MemoryForecast(
                    MemoryForecastStatus.WarmingUp, now, latest.AvailablePhysicalBytes, null, threshold, null, recent.Length,
                    "메모리 수집이 끊겨 새 사용 흐름을 모으는 중입니다.");
            }
        }

        if (recent.Length < MinimumSamples || recent[^1].CapturedAtUtc - recent[0].CapturedAtUtc < MinimumHistory)
        {
            return new MemoryForecast(
                MemoryForecastStatus.WarmingUp, now, latest.AvailablePhysicalBytes, null, threshold, null, recent.Length,
                "메모리 사용 흐름을 모으는 중입니다.");
        }

        double originSeconds = recent[0].CapturedAtUtc.ToUnixTimeMilliseconds() / 1000d;
        double meanX = 0;
        double meanY = 0;
        foreach (ResourceSample sample in recent)
        {
            meanX += sample.CapturedAtUtc.ToUnixTimeMilliseconds() / 1000d - originSeconds;
            meanY += sample.AvailablePhysicalBytes;
        }
        meanX /= recent.Length;
        meanY /= recent.Length;

        double covariance = 0;
        double variance = 0;
        foreach (ResourceSample sample in recent)
        {
            double x = sample.CapturedAtUtc.ToUnixTimeMilliseconds() / 1000d - originSeconds;
            double dx = x - meanX;
            covariance += dx * (sample.AvailablePhysicalBytes - meanY);
            variance += dx * dx;
        }

        if (variance <= 0)
        {
            return new MemoryForecast(
                MemoryForecastStatus.Unavailable, now, latest.AvailablePhysicalBytes, null, threshold, null, recent.Length,
                "메모리 사용 흐름을 계산할 수 없습니다.");
        }

        double slope = covariance / variance;
        double predicted = latest.AvailablePhysicalBytes + slope * Horizon.TotalSeconds;
        long predictedBytes = (long)Math.Clamp(predicted, 0, latest.TotalPhysicalBytes);
        bool currentMemoryLow = latest.AvailablePhysicalBytes <= threshold;
        MemoryForecastStatus forecastStatus = currentMemoryLow || (slope < 0 && predictedBytes <= threshold)
            ? MemoryForecastStatus.Risk
            : MemoryForecastStatus.Normal;
        string message = currentMemoryLow
            ? "현재 사용 가능한 메모리가 경고 기준 이하입니다."
            : forecastStatus == MemoryForecastStatus.Risk
                ? "현재 흐름이 이어지면 5분 안에 메모리 여유가 부족해질 수 있습니다."
                : "5분 안에 메모리 부족 위험이 예상되지 않습니다.";

        return new MemoryForecast(
            forecastStatus, now, latest.AvailablePhysicalBytes, predictedBytes, threshold, slope, recent.Length, message);
    }

    internal static ResourceSample[] GetRecent(IReadOnlyList<ResourceSample> samples, DateTimeOffset now) =>
        samples.Where(sample => sample.TotalPhysicalBytes > 0 &&
                                sample.AvailablePhysicalBytes >= 0 &&
                                sample.AvailablePhysicalBytes <= sample.TotalPhysicalBytes &&
                                sample.CapturedAtUtc <= now &&
                                sample.CapturedAtUtc >= now - HistoryWindow)
            .OrderBy(sample => sample.CapturedAtUtc).ToArray();
}
