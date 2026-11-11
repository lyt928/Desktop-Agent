using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class WindowsMemoryCollector
{
    private (ulong Idle, ulong Kernel, ulong User, long Timestamp)? previousSystem;
    private Dictionary<(int Id, long Started), long> previousProcesses = new();
    private Dictionary<string, ResourceProcessUsage> previousGroups = new(StringComparer.OrdinalIgnoreCase);
    private long? previousCaptureTimestamp;

    public void Reset() { previousSystem = null; previousProcesses.Clear(); previousGroups.Clear(); previousCaptureTimestamp = null; }

    public (ResourceSample Sample, IReadOnlyList<ResourceProcessUsage> TopProcesses, IReadOnlyList<ResourceProcessUsage> TopCpuProcesses) Capture(DateTimeOffset nowUtc)
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 메모리 상태를 읽지 못했습니다.");

        if (status.TotalPhysical > long.MaxValue || status.AvailablePhysical > long.MaxValue || status.TotalPhysical == 0)
            throw new InvalidOperationException("Windows가 유효한 실제 메모리 값을 반환하지 않았습니다.");

        double? cpuUsage = null;
        double? cpuTotalTicks = null;
        long timestamp = Stopwatch.GetTimestamp();
        // GetSystemTimes covers one processor group. Do not present partial-group
        // measurements as whole-PC usage on machines with more than 64 logical CPUs.
        if (GetActiveProcessorCount(0xffff) is > 0 and <= 64 && GetSystemTimes(out var idle, out var kernel, out var user))
        {
            ulong idleTicks = idle.Value, kernelTicks = kernel.Value, userTicks = user.Value;
            if (previousSystem is { } prior && Stopwatch.GetElapsedTime(prior.Timestamp, timestamp).TotalSeconds is >= 1 and <= 30 &&
                idleTicks >= prior.Idle && kernelTicks >= prior.Kernel && userTicks >= prior.User)
            {
                double total = (double)(kernelTicks - prior.Kernel) + (userTicks - prior.User);
                if (total > 0)
                {
                    cpuTotalTicks = total;
                    cpuUsage = Math.Clamp(100 * (1 - (idleTicks - prior.Idle) / total), 0, 100);
                }
            }
            previousSystem = (idleTicks, kernelTicks, userTicks, timestamp);
        }
        else previousSystem = null;

        var sample = new ResourceSample(
            nowUtc.ToUniversalTime(),
            (long)status.TotalPhysical,
            (long)Math.Min(status.AvailablePhysical, status.TotalPhysical)) { CpuUsagePercent = cpuUsage };

        double? observationSeconds = previousCaptureTimestamp is { } last
            ? Stopwatch.GetElapsedTime(last, timestamp).TotalSeconds : null;
        if (observationSeconds is < 1 or > 30) observationSeconds = null;
        previousCaptureTimestamp = timestamp;
        var usages = ReadProcesses(cpuTotalTicks, observationSeconds);
        return (sample, usages.OrderByDescending(p => p.WorkingSetBytes).Take(5).ToArray(),
            usages.Where(p => p.CpuUsagePercent > 0).OrderByDescending(p => p.CpuUsagePercent).Take(5).ToArray());
    }

    private IReadOnlyList<ResourceProcessUsage> ReadProcesses(double? cpuTotalTicks, double? observationSeconds)
    {
        var usages = new List<ResourceProcessUsage>();
        var next = new Dictionary<(int Id, long Started), long>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == 0) continue; // Idle is not an application consuming CPU.
                    string name = process.ProcessName;
                    long bytes = process.WorkingSet64;
                    double? cpu = null;
                    try
                    {
                        var identity = (process.Id, process.StartTime.ToUniversalTime().Ticks);
                        long ticks = process.TotalProcessorTime.Ticks;
                        next[identity] = ticks;
                        if (cpuTotalTicks is > 0 && previousProcesses.TryGetValue(identity, out long before) && ticks >= before)
                            cpu = Math.Clamp(100 * (ticks - before) / cpuTotalTicks.Value, 0, 100);
                    }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or ObjectDisposedException)
                    { /* Keep memory data when process CPU access is denied. */ }
                    if (bytes > 0 || cpu is > 0)
                        usages.Add(new ResourceProcessUsage(name, bytes) { CpuUsagePercent = cpu });
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException or ObjectDisposedException)
                {
                    // Processes can exit or deny access while a sample is being collected.
                }
            }
        }

        previousProcesses = next;
        var grouped = usages.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(group =>
            new ResourceProcessUsage(group.Key, group.Sum(p => p.WorkingSetBytes))
            {
                ProcessCount = group.Count(),
                CpuUsagePercent = group.Any(p => p.CpuUsagePercent is not null)
                    ? Math.Clamp(group.Sum(p => p.CpuUsagePercent ?? 0), 0, 100) : null
            }).ToArray();
        var result = grouped.Select(current => observationSeconds is not null && previousGroups.TryGetValue(current.Name, out var before)
            ? current with
            {
                WorkingSetChangeBytes = current.WorkingSetBytes - before.WorkingSetBytes,
                CpuChangePercentagePoints = current.CpuUsagePercent is { } cpu && before.CpuUsagePercent is { } oldCpu ? cpu - oldCpu : null,
                ProcessCountChange = current.ProcessCount - before.ProcessCount,
                ObservationSeconds = observationSeconds
            } : current).ToArray();
        previousGroups = grouped.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
