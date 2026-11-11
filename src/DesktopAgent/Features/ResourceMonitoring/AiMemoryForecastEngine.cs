using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed record MemoryAiStatus(bool Enabled, bool HasModel, bool IsLoaded, string Message);

internal sealed class AiMemoryForecastEngine : IDisposable
{
    private readonly MemoryAiModelStore store;
    private readonly MemoryForecastEngine trend = new();
    private readonly object gate = new();
    private MemoryAiPredictor? predictor;
    private string? activeModelId;
    private MemoryAiStatus status = new(true, false, false, "설치된 예측 모델을 준비하고 있습니다.");
    private bool disposed;

    internal AiMemoryForecastEngine(MemoryAiModelStore store) => this.store = store;
    internal MemoryAiStatus Status { get { lock (gate) return status; } }

    internal Task ReloadAsync(CancellationToken stop = default) => Task.Run(() =>
    {
        MemoryAiPredictor? loaded = null;
        MemoryAiStatus next;
        bool hasModel = false;
        string? modelId = null;
        try
        {
            MemoryAiSettings settings = store.ReadSettings();
            hasModel = settings.ModelSha256 is not null;
            // Prediction is a built-in capability, not an end-user mode switch.
            // Retain the installed pointer format, but ignore its legacy Enabled flag.
            if (hasModel) loaded = store.Load(settings);
            if (loaded is not null) modelId = settings.ModelSha256;
            next = new MemoryAiStatus(true, hasModel, loaded is not null,
                loaded is not null ? "설치된 로컬 AI 모델로 예측하고 있습니다." :
                "설치된 모델이 없어 기본 예측으로 확인하고 있습니다.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            loaded?.Dispose();
            loaded = null;
            next = new MemoryAiStatus(true, hasModel, false, "예측 모델을 사용할 수 없어 기본 예측으로 확인하고 있습니다.");
        }
        lock (gate)
        {
            if (disposed || stop.IsCancellationRequested)
            {
                loaded?.Dispose();
                stop.ThrowIfCancellationRequested();
                throw new ObjectDisposedException(nameof(AiMemoryForecastEngine));
            }
            predictor?.Dispose();
            predictor = loaded;
            activeModelId = loaded is null ? null : modelId;
            status = next;
        }
    }, stop);

    internal MemoryForecast Evaluate(IReadOnlyList<ResourceSample> samples, DateTimeOffset now)
    {
        MemoryForecast baseline = trend.Evaluate(samples, now);
        lock (gate)
        {
            if (!status.Enabled || disposed) return baseline;
            if (predictor is null)
                return baseline with { Method = MemoryForecastMethod.TrendFallback, MethodDetail = status.Message };
            if (baseline.Status is MemoryForecastStatus.WarmingUp or MemoryForecastStatus.Unavailable)
                return baseline with { Method = MemoryForecastMethod.AiExperimental, MethodDetail = status.Message, ModelId = activeModelId };
            try
            {
                ResourceSample[] history = MemoryForecastEngine.GetRecent(samples, now);
                MemoryFeatures features = MemoryFeatures.Build(history, baseline);
                double change = predictor.PredictChange(features);
                long predicted = (long)Math.Clamp((features.CurrentGiB + change) * MemoryFeatures.GiB,
                    0, history[^1].TotalPhysicalBytes);
                bool currentLow = baseline.CurrentAvailableBytes <= baseline.WarningThresholdBytes;
                bool risk = currentLow || predicted <= baseline.WarningThresholdBytes;
                return baseline with
                {
                    Status = risk ? MemoryForecastStatus.Risk : MemoryForecastStatus.Normal,
                    PredictedAvailableBytes = predicted,
                    Method = MemoryForecastMethod.AiExperimental,
                    ModelId = activeModelId,
                    MethodDetail = status.Message,
                    Message = currentLow ? "현재 사용 가능한 메모리가 경고 기준 이하입니다." :
                        risk ? "AI가 5분 뒤 메모리 여유가 부족할 수 있다고 예측했습니다." :
                        "AI 예측상 5분 뒤 여유 메모리는 경고 기준보다 높습니다."
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                predictor.Dispose();
                predictor = null;
                status = status with { IsLoaded = false, Message = "예측 모델 처리 중 문제가 생겨 기본 예측으로 확인하고 있습니다." };
                return baseline with { Method = MemoryForecastMethod.TrendFallback, MethodDetail = status.Message };
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            predictor?.Dispose();
            predictor = null;
        }
    }
}
