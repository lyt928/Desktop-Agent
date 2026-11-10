using System;
using System.Collections.Generic;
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

    /// <summary>
    /// Process id → parent id from one Toolhelp snapshot. Used to attribute WebView2 helper processes to the app
    /// that launched them; ids can be reused, so callers also check the process name.
    /// </summary>
    internal static Dictionary<int, int> ReadParents()
    {
        var parents = new Dictionary<int, int>();
        IntPtr snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return parents;
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (bool ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
        }
        finally { CloseHandle(snapshot); }
        return parents;
    }

    /// <summary>
    /// Private working set in bytes — the value Task Manager's memory column shows. Opens the process with
    /// query-limited rights only; null when access is denied or the struct is unsupported (pre-1809 Windows).
    /// </summary>
    internal static long? ReadPrivateWorkingSet(int processId)
    {
        IntPtr handle = OpenProcess(0x1000, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var counters = new MemoryCountersEx2 { Size = (uint)Marshal.SizeOf<MemoryCountersEx2>() };
            return K32GetProcessMemoryInfo(handle, ref counters, counters.Size) ? (long)counters.PrivateWorkingSetSize : null;
        }
        finally { CloseHandle(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCountersEx2
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage, PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref MemoryCountersEx2 counters, uint size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);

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
