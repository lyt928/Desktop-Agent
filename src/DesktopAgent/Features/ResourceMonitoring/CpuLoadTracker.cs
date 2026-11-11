using System;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class CpuLoadTracker
{
    private DateTimeOffset? previous, highSince, recoveredSince;
    private bool warned;

    internal void Reset() { previous = highSince = recoveredSince = null; warned = false; }

    internal CpuLoadAssessment Evaluate(ResourceSample sample)
    {
        DateTimeOffset now = sample.CapturedAtUtc;
        if (previous is { } before && (now <= before || now - before > TimeSpan.FromSeconds(30))) Reset();
        previous = now;
        if (sample.CpuUsagePercent is not { } cpu || !double.IsFinite(cpu) || cpu is < 0 or > 100)
        {
            highSince = recoveredSince = null; warned = false;
            return new(CpuLoadStatus.Unavailable, null, TimeSpan.Zero, "CPU 측정 준비 중이거나 측정값을 읽을 수 없어요. RAM 모니터링은 계속합니다.");
        }
        if (cpu >= 90)
        {
            highSince ??= now;
            recoveredSince = null;
            TimeSpan duration = now - highSince.Value;
            bool sustained = duration >= TimeSpan.FromSeconds(30);
            bool notify = sustained && !warned;
            if (sustained) warned = true;
            return new(sustained ? CpuLoadStatus.SustainedHigh : CpuLoadStatus.Elevated, cpu, duration,
                sustained ? "CPU가 90% 이상인 상태가 30초 이상 이어지고 있어요. 처리 중인 작업을 확인해 보세요."
                    : "CPU 사용량이 높아요. 잠깐의 작업인지 지켜보고 있어요.") { NewWarning = notify };
        }
        highSince = null;
        if (cpu < 75)
        {
            recoveredSince ??= now;
            if (now - recoveredSince.Value >= TimeSpan.FromSeconds(60)) warned = false;
        }
        else recoveredSince = null;
        return new(CpuLoadStatus.Normal, cpu, TimeSpan.Zero, "CPU의 지속적인 높은 부하는 감지되지 않았어요.");
    }
}
