using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed record ResourceMonitorSnapshot(
    bool IsEnabled,
    ResourceSample? LatestSample,
    IReadOnlyList<ResourceProcessUsage> TopProcesses,
    MemoryForecast Forecast,
    string? Error)
{
    public IReadOnlyList<ResourceProcessUsage> TopCpuProcesses { get; init; } = Array.Empty<ResourceProcessUsage>();
    public CpuLoadAssessment Cpu { get; init; } = new(CpuLoadStatus.WarmingUp, null, TimeSpan.Zero, "두 번의 측정값으로 CPU 사용률을 계산합니다.");
    public string ActionAdvice { get; init; } = "모니터링을 켜면 RAM·CPU 사용량에 맞는 안내를 표시합니다.";
    public CpuForecast CpuPrediction { get; init; } = new(CpuForecastMethod.Preparing, null, DateTimeOffset.UtcNow, "CPU 분석 준비 중");
    public string? LearningDataError { get; init; }
}

internal enum ResourceMonitorPreviewResult
{
    Displayed,
    Deferred,
    Unavailable
}

internal sealed class ResourceMonitorSession : IAsyncDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(5);
    private const int RiskSamplesRequired = 3;
    private const int RecoverySamplesRequired = 6;

    private readonly ResourceSampleStore store;
    private readonly ResourceMonitorSettingsStore settings;
    private readonly WindowsMemoryCollector collector = new();
    private readonly MemoryForecastEngine forecastEngine = new();
    private readonly CpuLoadTracker cpuTracker = new();
    private readonly AiCpuForecastEngine cpuForecastEngine = new();
    private readonly CpuForecastWarningTracker cpuForecastWarnings = new();
    private readonly MemoryAiModelStore aiModelStore;
    private readonly AiMemoryForecastEngine aiForecastEngine;
    private readonly Func<string, bool> tryNotify;
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private CancellationTokenSource? stopSource;
    private Task? loopTask;
    private volatile bool enabled;
    private bool riskLatched;
    private int consecutiveRiskSamples;
    private int consecutiveRecoverySamples;
    private string? pendingNotification;
    private string? pendingCpuNotification;
    private string? pendingCpuForecastNotification;
    private int notificationPresenting;
    private MemoryForecastMethod? lastForecastMethod;
    private bool disposed;
    private string learningSession = Guid.NewGuid().ToString("N");
    private ResourceMonitorSnapshot snapshot = DisabledSnapshot();

    public ResourceMonitorSnapshot Snapshot => Volatile.Read(ref snapshot);
    public event Action<ResourceMonitorSnapshot>? SnapshotChanged;
    public bool IsEnabled => enabled;
    public MemoryAiStatus AiStatus => aiForecastEngine.Status;

    public ResourceMonitorPreviewResult PreviewSyntheticWarning()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        const long gibibyte = 1024L * 1024 * 1024;
        const long mebibyte = 1024L * 1024;
        const long totalBytes = 32 * gibibyte;
        const long firstAvailableBytes = 11 * gibibyte;
        const long decreasePerSampleBytes = 260 * mebibyte;
        var samples = new ResourceSample[27];
        for (int index = 0; index < samples.Length; index++)
        {
            samples[index] = new ResourceSample(
                now.AddSeconds(-260 + index * 10),
                totalBytes,
                firstAvailableBytes - index * decreasePerSampleBytes);
        }

        MemoryForecast forecast = forecastEngine.Evaluate(samples, now);
        if (forecast.Status != MemoryForecastStatus.Risk)
            return ResourceMonitorPreviewResult.Unavailable;

        ResourceProcessUsage[] exampleProcesses =
        [
            new("브라우저 (예시)", 2 * gibibyte),
            new("회의 앱 (예시)", gibibyte + 400 * mebibyte),
            new("개발 도구 (예시)", 900 * mebibyte)
        ];
        string message = $"[메모리 경고 시뮬레이션] {FormatWarning(forecast, exampleProcesses)}";
        try
        {
            return tryNotify(message)
                ? ResourceMonitorPreviewResult.Displayed
                : ResourceMonitorPreviewResult.Deferred;
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
        {
            return ResourceMonitorPreviewResult.Deferred;
        }
    }

    public ResourceMonitorSession(
        ResourceSampleStore store,
        ResourceMonitorSettingsStore settings,
        Func<string, bool> tryNotify,
        MemoryAiModelStore? aiModelStore = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.tryNotify = tryNotify ?? throw new ArgumentNullException(nameof(tryNotify));
        this.aiModelStore = aiModelStore ?? new MemoryAiModelStore();
        aiForecastEngine = new AiMemoryForecastEngine(this.aiModelStore);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await aiForecastEngine.ReloadAsync(cancellationToken).ConfigureAwait(false);
            await cpuForecastEngine.ReloadAsync(cancellationToken).ConfigureAwait(false);
            ResourceMonitorPreferences preferences = await settings.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (preferences.Enabled && !enabled)
            {
                try
                {
                    await StartCoreAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    Trace.TraceError("Resource monitor auto-start failed: {0}", exception);
                    Publish(new ResourceMonitorSnapshot(
                        false, null, Array.Empty<ResourceProcessUsage>(),
                        new MemoryForecast(MemoryForecastStatus.Unavailable, DateTimeOffset.UtcNow,
                            null, null, null, null, 0, "모니터링을 시작하지 못했습니다."),
                        "모니터링을 자동으로 시작하지 못했습니다. 창에서 다시 켜 주세요."));
                }
            }
            else if (!enabled)
            {
                Publish(DisabledSnapshot());
            }
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public async Task SetEnabledAsync(bool value, CancellationToken cancellationToken = default)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (enabled == value) return;
            if (value)
            {
                await StartCoreAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await settings.SaveAsync(new ResourceMonitorPreferences(true), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await StopCoreAsync().ConfigureAwait(false);
                    throw;
                }
            }
            else
            {
                await settings.SaveAsync(new ResourceMonitorPreferences(false), cancellationToken).ConfigureAwait(false);
                await StopCoreAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            lifecycleGate.Release();
        }
    }

    public Task SetAiEnabledAsync(bool value, CancellationToken cancellationToken = default) =>
        ChangeAiAsync(() => aiModelStore.SetEnabledAsync(value, cancellationToken), cancellationToken);

    public Task ImportAiModelAsync(string path, CancellationToken cancellationToken = default) =>
        ChangeAiAsync(async () => { await aiModelStore.ImportAsync(path, cancellationToken).ConfigureAwait(false); }, cancellationToken);

    private async Task ChangeAiAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // Validate/install first. A rejected file does not stop the running monitor.
            await change().ConfigureAwait(false);
            bool restart = enabled;
            if (restart) await StopCoreAsync().ConfigureAwait(false);
            ResetRiskState();
            if (restart) await StartCoreAsync(cancellationToken).ConfigureAwait(false);
            else
            {
                await aiForecastEngine.ReloadAsync(cancellationToken).ConfigureAwait(false);
                Publish(DisabledSnapshot());
            }
        }
        finally { lifecycleGate.Release(); }
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        if (enabled) return;
        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await aiForecastEngine.ReloadAsync(cancellationToken).ConfigureAwait(false);
        await cpuForecastEngine.ReloadAsync(cancellationToken).ConfigureAwait(false);
        stopSource = new CancellationTokenSource();
        learningSession = Guid.NewGuid().ToString("N");
        collector.Reset();
        cpuTracker.Reset();
        cpuForecastWarnings.Reset();
        Volatile.Write(ref pendingCpuForecastNotification, null);
        Volatile.Write(ref pendingCpuNotification, null);
        enabled = true;
        Publish(new ResourceMonitorSnapshot(
            true, null, Array.Empty<ResourceProcessUsage>(),
            new MemoryForecast(MemoryForecastStatus.WarmingUp, DateTimeOffset.UtcNow, null, null, null, null, 0,
                "메모리 사용 흐름을 모으는 중입니다."), null));
        CancellationToken token = stopSource.Token;
        loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    private async Task StopCoreAsync()
    {
        if (!enabled) return;
        enabled = false;
        stopSource?.Cancel();
        if (loopTask is not null)
        {
            try { await loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        stopSource?.Dispose();
        stopSource = null;
        loopTask = null;
        ResetRiskState();
        cpuTracker.Reset();
        cpuForecastWarnings.Reset();
        Volatile.Write(ref pendingCpuForecastNotification, null);
        collector.Reset();
        Volatile.Write(ref pendingCpuNotification, null);
        Publish(DisabledSnapshot());
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(SampleInterval);
        while (!cancellationToken.IsCancellationRequested)
        {
            await CollectOnceAsync(cancellationToken).ConfigureAwait(false);
            if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                break;
        }
    }

    private async Task CollectOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var (sample, processes, cpuProcesses) = await Task.Run(
                () => collector.Capture(DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            await store.AddAsync(sample, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<ResourceSample> samples = await store.ReadRecentAsync(
                sample.CapturedAtUtc - HistoryWindow, cancellationToken).ConfigureAwait(false);
            MemoryForecast forecast = aiForecastEngine.Evaluate(samples, sample.CapturedAtUtc);
            if (lastForecastMethod != forecast.Method)
            {
                ResetRiskState();
                lastForecastMethod = forecast.Method;
            }
            UpdateRiskState(forecast, sample, processes);
            CpuLoadAssessment cpu = cpuTracker.Evaluate(sample);
            CpuForecast cpuPrediction = cpuForecastEngine.Evaluate(samples, sample.CapturedAtUtc);
            string? learningError = null;
            try
            {
                await store.RecordLearningAsync(learningSession, sample, processes, cpuProcesses, samples, forecast, cpuPrediction, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception e) when (e is not OutOfMemoryException and not StackOverflowException)
            {
                learningError = "예측 비교·프로세스 기록 저장을 확인할 수 없어요. 현재 측정과 알림은 계속합니다.";
                Trace.TraceError("Resource learning-data persistence failed ({0}).", e.GetType().Name);
            }
            if (cpuPrediction.Method != CpuForecastMethod.Ai || cpuPrediction.PredictedMeanPercent is null or < 90 || sample.CpuUsagePercent is >= 90)
                Volatile.Write(ref pendingCpuForecastNotification, null);
            if (cpuForecastWarnings.Observe(cpuPrediction, sample.CpuUsagePercent))
                Volatile.Write(ref pendingCpuForecastNotification,
                    $"AI가 앞으로 1분 평균 CPU 사용률을 {cpuPrediction.PredictedMeanPercent:0.0}%로 예상했어요. " +
                    "높은 부하가 이어질 수 있으니 다른 무거운 작업을 함께 시작하지 않는 게 좋아요. " + ResourceActionAdvice.Cpu(cpuProcesses));
            if (cpu.Status != CpuLoadStatus.SustainedHigh) Volatile.Write(ref pendingCpuNotification, null);
            if (cpu.NewWarning) Volatile.Write(ref pendingCpuNotification,
                $"CPU 사용률 {cpu.UsagePercent:0.0}%가 30초 이상 지속되고 있어요. " + ResourceActionAdvice.Cpu(cpuProcesses));
            Publish(new ResourceMonitorSnapshot(true, sample, processes, forecast, null)
            {
                Cpu = cpu, TopCpuProcesses = cpuProcesses, CpuPrediction = cpuPrediction,
                LearningDataError = learningError,
                ActionAdvice = ResourceActionAdvice.Summary(forecast, cpu, processes, cpuProcesses, cpuPrediction)
            });
            TryPresentPendingNotification();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            ResetRiskState();
            cpuTracker.Reset();
            cpuForecastWarnings.Reset();
            Volatile.Write(ref pendingCpuForecastNotification, null);
            Volatile.Write(ref pendingCpuNotification, null);
            MemoryForecast unavailable = new(
                MemoryForecastStatus.Unavailable, DateTimeOffset.UtcNow, null, null, null, null, 0,
                "메모리 측정에 실패했습니다.");
            Publish(new ResourceMonitorSnapshot(true, Snapshot.LatestSample,
                Snapshot.TopProcesses, unavailable, "RAM·CPU 측정값을 읽거나 저장하지 못했습니다.")
            {
                Cpu = new(CpuLoadStatus.Unavailable, null, TimeSpan.Zero, "CPU 측정 상태를 확인할 수 없어요."),
                ActionAdvice = "측정·저장 상태를 확인할 수 없어 조치를 판단하지 않았어요. 작업 관리자에서 현재 사용량을 확인해 주세요."
            });
        }
    }

    private void ResetRiskState()
    {
        Volatile.Write(ref pendingNotification, null);
        riskLatched = false;
        consecutiveRiskSamples = 0;
        consecutiveRecoverySamples = 0;
        lastForecastMethod = null;
    }

    private void UpdateRiskState(
        MemoryForecast forecast,
        ResourceSample sample,
        IReadOnlyList<ResourceProcessUsage> processes)
    {
        if (forecast.Status is MemoryForecastStatus.WarmingUp or MemoryForecastStatus.Unavailable)
        {
            riskLatched = false;
            consecutiveRiskSamples = 0;
            consecutiveRecoverySamples = 0;
            Volatile.Write(ref pendingNotification, null);
            return;
        }

        if (forecast.Status == MemoryForecastStatus.Risk)
        {
            consecutiveRiskSamples++;
            consecutiveRecoverySamples = 0;
            if (!riskLatched && consecutiveRiskSamples >= RiskSamplesRequired)
            {
                riskLatched = true;
                Volatile.Write(ref pendingNotification, FormatWarning(forecast, processes));
            }
            return;
        }

        consecutiveRiskSamples = 0;
        if (!riskLatched || forecast.Status != MemoryForecastStatus.Normal ||
            forecast.WarningThresholdBytes is not { } threshold ||
            forecast.PredictedAvailableBytes is not { } predicted ||
            sample.AvailablePhysicalBytes < threshold * 1.1 || predicted < threshold * 1.1)
        {
            consecutiveRecoverySamples = 0;
            return;
        }

        consecutiveRecoverySamples++;
        if (consecutiveRecoverySamples >= RecoverySamplesRequired)
        {
            riskLatched = false;
            consecutiveRecoverySamples = 0;
            Volatile.Write(ref pendingNotification, null);
        }
    }

    private static string FormatWarning(MemoryForecast forecast, IReadOnlyList<ResourceProcessUsage> processes)
    {
        string current = FormatBytes(forecast.CurrentAvailableBytes ?? 0);
        string predicted = FormatBytes(forecast.PredictedAvailableBytes ?? 0);
        string lead = forecast.CurrentAvailableBytes is { } currentBytes &&
                      forecast.WarningThresholdBytes is { } threshold && currentBytes <= threshold
            ? "현재 사용 가능한 메모리가 낮아요."
            : "5분 안에 메모리 여유가 부족해질 수 있어요.";
        string top = processes.Take(3).Any()
            ? string.Join(", ", processes.Take(3).Select(process =>
                $"{process.Name} {FormatBytes(process.WorkingSetBytes)}"))
            : "프로세스별 사용량을 확인할 수 없습니다";
        string method = forecast.Method switch
        {
            MemoryForecastMethod.AiExperimental => "[AI 예측(실험)] ",
            MemoryForecastMethod.TrendFallback => "[추세 예측(대체)] ",
            _ => ""
        };
        return $"{method}{lead} 현재 {current}, 5분 뒤 예상 {predicted}. RAM 상위 프로세스: {top}. " + ResourceActionAdvice.Memory(processes);
    }

    public void TryPresentPendingNotification()
    {
        if (Interlocked.CompareExchange(ref notificationPresenting, 1, 0) != 0) return;
        try
        {
            string? message = Volatile.Read(ref pendingNotification);
            if (message is not null)
            {
                if (tryNotify(message)) Interlocked.CompareExchange(ref pendingNotification, null, message);
                return;
            }
            message = Volatile.Read(ref pendingCpuNotification);
            if (message is not null && tryNotify(message))
            {
                Interlocked.CompareExchange(ref pendingCpuNotification, null, message);
                return;
            }
            if (message is not null) return;
            message = Volatile.Read(ref pendingCpuForecastNotification);
            if (message is not null && tryNotify(message))
                Interlocked.CompareExchange(ref pendingCpuForecastNotification, null, message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
        {
            // The UI may be shutting down; keep the warning pending for the next sample.
        }
        finally
        {
            Volatile.Write(ref notificationPresenting, 0);
        }
    }

    private static string FormatBytes(long bytes) =>
        $"{bytes / 1024d / 1024d / 1024d:0.0} GiB";

    private void Publish(ResourceMonitorSnapshot snapshot)
    {
        Volatile.Write(ref this.snapshot, snapshot);
        SnapshotChanged?.Invoke(snapshot);
    }

    private static ResourceMonitorSnapshot DisabledSnapshot() => new(
        false, null, Array.Empty<ResourceProcessUsage>(),
        new MemoryForecast(MemoryForecastStatus.Unavailable, DateTimeOffset.UtcNow, null, null, null, null, 0,
            "모니터링이 꺼져 있습니다."), null);

    public async ValueTask DisposeAsync()
    {
        await lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed = true;
            await StopCoreAsync().ConfigureAwait(false);
            aiForecastEngine.Dispose();
            cpuForecastEngine.Dispose();
        }
        finally { lifecycleGate.Release(); }
    }
}

internal sealed record ResourceMonitorPreferences(bool Enabled);

internal sealed class ResourceMonitorSettingsStore
{
    private readonly string path;

    public ResourceMonitorSettingsStore(string? path = null) =>
        this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopAgent", "resource-monitor-settings.json");

    public async Task<ResourceMonitorPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(path)) return new ResourceMonitorPreferences(false);
            string json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<ResourceMonitorPreferences>(json) ?? new ResourceMonitorPreferences(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ResourceMonitorPreferences(false);
        }
    }

    public async Task SaveAsync(ResourceMonitorPreferences preferences, CancellationToken cancellationToken = default)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(preferences), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
