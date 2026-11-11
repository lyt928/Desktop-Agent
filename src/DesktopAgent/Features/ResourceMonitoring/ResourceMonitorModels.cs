using System;

namespace DesktopAgent.Features.ResourceMonitoring;

public sealed record ResourceSample(
    DateTimeOffset CapturedAtUtc,
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes)
{
    public double? CpuUsagePercent { get; init; }
}

public sealed record ResourceProcessUsage(string Name, long WorkingSetBytes)
{
    public double? CpuUsagePercent { get; init; }
    public int ProcessCount { get; init; } = 1;
    public long? WorkingSetChangeBytes { get; init; }
    public double? CpuChangePercentagePoints { get; init; }
    public int? ProcessCountChange { get; init; }
    public double? ObservationSeconds { get; init; }
}

public enum CpuLoadStatus { WarmingUp, Normal, Elevated, SustainedHigh, Unavailable }

public sealed record CpuLoadAssessment(CpuLoadStatus Status, double? UsagePercent, TimeSpan HighDuration, string Message)
{
    public bool NewWarning { get; init; }
}

public enum MemoryForecastStatus
{
    WarmingUp,
    Normal,
    Risk,
    Unavailable
}

public enum MemoryForecastMethod
{
    Trend,
    AiExperimental,
    TrendFallback
}

public sealed record MemoryForecast(
    MemoryForecastStatus Status,
    DateTimeOffset EvaluatedAtUtc,
    long? CurrentAvailableBytes,
    long? PredictedAvailableBytes,
    long? WarningThresholdBytes,
    double? TrendBytesPerSecond,
    int SampleCount,
    string Message)
{
    public MemoryForecastMethod Method { get; init; } = MemoryForecastMethod.Trend;
    public string? MethodDetail { get; init; }
    public string? ModelId { get; init; }
}
