using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Features.ResourceMonitoring;

internal static class ResourceActionAdvice
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera" };
    private static readonly HashSet<string> BuildTools = new(StringComparer.OrdinalIgnoreCase) { "dotnet", "MSBuild", "VBCSCompiler", "csc", "cl", "link" };

    internal static string Cpu(IReadOnlyList<ResourceProcessUsage> processes)
    {
        var top = processes.FirstOrDefault();
        string heading = top?.CpuUsagePercent is { } usage ? $"CPU 상위: {top.Name} {usage:0.0}%. " : "CPU 상위 프로세스를 확인할 수 없어요. ";
        if (top is not null && BuildTools.Contains(top.Name))
            return heading + "빌드 작업 중이라면 완료될 때까지 기다려 보세요. 다른 무거운 작업을 동시에 시작하지 않는 것도 도움이 됩니다.";
        if (top is not null && Browsers.Contains(top.Name))
            return heading + "사용하지 않는 탭이나 영상 재생을 줄여 보세요. 필요한 작업이라면 완료될 때까지 기다려 주세요.";
        return heading + "필요한 처리 작업이면 완료될 때까지 기다려 주세요. 쓰지 않는 앱은 작업을 저장한 뒤 앱에서 정상 종료해 주세요. 시스템 프로세스는 종료를 권하지 않아요.";
    }

    internal static string Memory(IReadOnlyList<ResourceProcessUsage> processes)
    {
        var browser = processes.FirstOrDefault(p => Browsers.Contains(p.Name));
        return browser is not null
            ? $"{browser.Name}의 RAM 작업 집합은 {browser.WorkingSetBytes / (1024d * 1024 * 1024):0.0} GiB예요. 사용하지 않는 탭부터 닫아 보세요."
            : "사용하지 않는 앱이 있다면 작업을 저장한 뒤 앱에서 정상 종료해 주세요. 필요한 작업과 시스템 프로세스는 유지해 주세요.";
    }

    internal static string Summary(MemoryForecast memory, CpuLoadAssessment cpu, IReadOnlyList<ResourceProcessUsage> memoryProcesses,
        IReadOnlyList<ResourceProcessUsage> cpuProcesses, CpuForecast? cpuPrediction = null)
    {
        var messages = new List<string>();
        if (memory.Status == MemoryForecastStatus.Risk) messages.Add("RAM 여유 부족 위험이 있어요. " + Memory(memoryProcesses));
        if (cpu.Status == CpuLoadStatus.SustainedHigh) messages.Add(Cpu(cpuProcesses));
        else if (cpuPrediction is { Method: CpuForecastMethod.Ai, PredictedMeanPercent: >= 90 })
            messages.Add($"AI가 앞으로 1분 평균 CPU를 {cpuPrediction.PredictedMeanPercent:0.0}%로 예상했어요. " +
                "진행 중인 작업을 먼저 확인하고, 다른 무거운 작업을 함께 시작하지 않는 게 좋아요.");
        else if (cpu.Status == CpuLoadStatus.Elevated) messages.Add("CPU가 일시적으로 높아요. 바로 종료하기보다 진행 중인 작업을 먼저 확인해 주세요.");
        if (messages.Count == 0) messages.Add("현재 RAM 예측과 CPU 측정에서 즉시 조치할 위험은 감지되지 않았어요. 디스크·GPU 상태는 아직 측정하지 않아요.");
        if (memory.Status is MemoryForecastStatus.WarmingUp or MemoryForecastStatus.Unavailable)
            messages.Add("RAM 예측은 준비 중이거나 확인할 수 없어요.");
        if (cpu.UsagePercent is null) messages.Add("CPU는 다음 측정값을 기다리거나 접근 가능한 측정값을 확인해야 해요.");
        return string.Join("\n\n", messages);
    }
}
