using System;
using System.Windows.Threading;
using DesktopAgent.Features.Dashboard;
using DesktopAgent.Platform;

namespace DesktopAgent.Character;

/// <summary>
/// Light PC-load check for the duck's sweat pose, every 2 s while the duck is visible. Same judgement as the
/// dashboard (<see cref="LoadJudge"/>: CPU ≥ 80% for 10 s, or memory ≥ 90%); only cheap Win32 reads, no app list.
/// </summary>
public sealed class LoadWatch
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private LoadJudge judge = new();
    private SystemStatus.CpuTimes? lastCpu;
    public bool High { get; private set; }
    public event Action<bool>? Changed;

    public LoadWatch() => timer.Tick += (_, _) => Sample();

    public void SetRunning(bool running)
    {
        if (running == timer.IsEnabled) return;
        if (running) { lastCpu = SystemStatus.ReadCpuTimes(); timer.Start(); return; }
        timer.Stop();
        judge = new LoadJudge();
        lastCpu = null;
        Set(false);
    }

    private void Sample()
    {
        var cpuTimes = SystemStatus.ReadCpuTimes();
        double? cpu = lastCpu is { } a && cpuTimes is { } b ? SystemStatus.CpuPercent(a, b) : null;
        lastCpu = cpuTimes;
        Set(judge.Update(DateTimeOffset.Now, cpu, SystemStatus.ReadMemory()?.LoadPercent) is not null);
    }

    private void Set(bool high)
    {
        if (High == high) return;
        High = high;
        Changed?.Invoke(high);
    }
}
