using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.ResourceMonitoring;

public enum CpuForecastMethod { Preparing, Ai, MovingAverage }
public sealed record CpuForecast(CpuForecastMethod Method, double? PredictedMeanPercent, DateTimeOffset AtUtc, string Message)
{
    public string? ModelId { get; init; }
}

internal sealed class AiCpuForecastEngine : IDisposable
{
    private readonly object gate = new();
    private readonly CpuModelStore store = new();
    private CpuPredictor? predictor;
    private bool disposed;
    internal Task ReloadAsync(CancellationToken stop) => Task.Run(() =>
    {
        CpuPredictor? loaded = null;
        try { loaded = store.Load(); }
        catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException) { }
        lock (gate)
        {
            if (disposed || stop.IsCancellationRequested) { loaded?.Dispose(); stop.ThrowIfCancellationRequested(); return; }
            predictor?.Dispose(); predictor = loaded;
        }
    }, stop);
    internal CpuForecast Evaluate(IReadOnlyList<ResourceSample> history, DateTimeOffset now)
    {
        if (!CpuForecastFeatures.TryBuild(history, now, out var features))
            return new(CpuForecastMethod.Preparing, null, now, "CPU 예측에 필요한 최근 약 2분 기록을 모으고 있어요.");
        lock (gate)
        {
            if (predictor is not null && !disposed)
            {
                try { return new(CpuForecastMethod.Ai, predictor.Predict(features!), now, "AI가 예측한 앞으로 1분 평균 사용률 · 초기 모델") { ModelId = predictor.ModelId }; }
                catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException) { predictor.Dispose(); predictor = null; }
            }
        }
        return new(CpuForecastMethod.MovingAverage, features!.Mean60, now, "기본 예측 · CPU 모델을 사용할 수 없어 최근 1분 평균으로 계산했어요.");
    }
    public void Dispose() { lock (gate) { disposed = true; predictor?.Dispose(); predictor = null; } }
}
