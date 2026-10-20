using System;

namespace DesktopAgent.Features.ResourceMonitoring;

public sealed record ResourceSample(
    DateTimeOffset CapturedAtUtc,
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes);

public sealed record ResourceProcessUsage(string Name, long WorkingSetBytes);

public enum MemoryForecastStatus
{
    WarmingUp,
    Normal,
    Risk,
    Unavailable
}

public sealed record MemoryForecast(
    MemoryForecastStatus Status,
    DateTimeOffset EvaluatedAtUtc,
    long? CurrentAvailableBytes,
    long? PredictedAvailableBytes,
    long? WarningThresholdBytes,
    double? TrendBytesPerSecond,
    int SampleCount,
    string Message);
