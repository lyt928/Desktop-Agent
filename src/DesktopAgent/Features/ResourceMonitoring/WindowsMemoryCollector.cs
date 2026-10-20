using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class WindowsMemoryCollector
{
    public (ResourceSample Sample, IReadOnlyList<ResourceProcessUsage> TopProcesses) Capture(DateTimeOffset nowUtc)
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 메모리 상태를 읽지 못했습니다.");

        if (status.TotalPhysical > long.MaxValue || status.AvailablePhysical > long.MaxValue || status.TotalPhysical == 0)
            throw new InvalidOperationException("Windows가 유효한 실제 메모리 값을 반환하지 않았습니다.");

        var sample = new ResourceSample(
            nowUtc.ToUniversalTime(),
            (long)status.TotalPhysical,
            (long)Math.Min(status.AvailablePhysical, status.TotalPhysical));

        return (sample, ReadTopProcesses(5));
    }

    private static IReadOnlyList<ResourceProcessUsage> ReadTopProcesses(int count)
    {
        var usages = new List<ResourceProcessUsage>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    long bytes = process.WorkingSet64;
                    if (bytes > 0)
                        usages.Add(new ResourceProcessUsage(process.ProcessName, bytes));
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException or ObjectDisposedException)
                {
                    // Processes can exit or deny access while a sample is being collected.
                }
            }
        }

        return usages
            .OrderByDescending(process => process.WorkingSetBytes)
            .Take(count)
            .ToArray();
    }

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
