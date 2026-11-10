using System;
using System.Runtime.InteropServices;

namespace DesktopAgent.Platform;

/// <summary>Cheap Win32 reads for the dashboard PC tile. No PerformanceCounter (slow first call, needs counter registry).</summary>
internal static class SystemStatus
{
    internal readonly record struct CpuTimes(long Idle, long Kernel, long User);
    internal readonly record struct Memory(int LoadPercent, ulong TotalBytes, ulong AvailableBytes);
    /// <summary>Percent is null when unknown; Present is false on desktops without a battery.</summary>
    internal readonly record struct Power(bool Present, bool Charging, bool OnAc, int? Percent);

    internal static CpuTimes? ReadCpuTimes() =>
        GetSystemTimes(out long idle, out long kernel, out long user) ? new CpuTimes(idle, kernel, user) : null;

    /// <summary>Kernel time includes idle time, so busy = (kernel + user − idle) / (kernel + user).</summary>
    internal static double? CpuPercent(CpuTimes previous, CpuTimes current)
    {
        long idle = current.Idle - previous.Idle;
        long total = current.Kernel - previous.Kernel + current.User - previous.User;
        if (total <= 0 || idle < 0) return null;
        return Math.Clamp(100.0 * (total - idle) / total, 0, 100);
    }

    internal static Memory? ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? new Memory((int)status.MemoryLoad, status.TotalPhys, status.AvailPhys) : null;
    }

    internal static Power? ReadPower()
    {
        if (!GetSystemPowerStatus(out var status)) return null;
        bool present = (status.BatteryFlag & 128) == 0 && status.BatteryFlag != 255;
        return new Power(present, (status.BatteryFlag & 8) != 0, status.ACLineStatus == 1,
            status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
