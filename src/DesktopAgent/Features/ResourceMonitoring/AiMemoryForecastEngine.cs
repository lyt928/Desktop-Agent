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
    private MemoryAiStatus status = new(false, false, false, "AI 모델을 불러오면 실험용 예측을 사용할 수 있습니다.");
    private bool disposed;

    internal AiMemoryForecastEngine(MemoryAiModelStore store) => this.store = store;
    internal MemoryAiStatus Status { get { lock (gate) return status; } }

    internal Task ReloadAsync(CancellationToken stop = default) => Task.Run(() =>
    {
        MemoryAiPredictor? loaded = null;
        MemoryAiStatus next;
        bool hasModel = false;
        try
        {
            MemoryAiSettings settings = store.ReadSettings();
            hasModel = settings.ModelSha256 is not null;
            if (settings.Enabled) loaded = store.Load(settings);
            next = new MemoryAiStatus(settings.Enabled, hasModel, loaded is not null,
                settings.Enabled ? "AI 예측(실험) · 로컬 변화량 모델" :
                hasModel ? "추세 예측 사용 중 · 저장된 AI 모델을 켤 수 있습니다." : "AI 모델을 먼저 불러와 주세요.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            loaded?.Dispose();
            loaded = null;
            next = new MemoryAiStatus(true, hasModel, false, "AI 모델을 불러오지 못해 추세 예측으로 전환했습니다. 모델을 다시 불러와 주세요.");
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
                return baseline with { Method = MemoryForecastMethod.AiExperimental, MethodDetail = status.Message };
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
                status = status with { IsLoaded = false, Message = "AI 예측에 문제가 생겨 추세 예측으로 전환했습니다. AI를 다시 켜거나 모델을 다시 불러와 주세요." };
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
