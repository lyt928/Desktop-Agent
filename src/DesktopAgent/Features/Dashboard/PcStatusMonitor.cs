using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using DesktopAgent.Platform;

namespace DesktopAgent.Features.Dashboard;

public sealed record PcDisk(string Name, int UsedPercent, double FreeGb, double TotalGb);
/// <summary>
/// CpuPercent is the group's share of all cores over the last app-list interval.
/// System rows (Windows services) are shown but never offered as the likely cause.
/// </summary>
public sealed record PcApp(string Name, int MemoryMb, double? CpuPercent, bool System);
public sealed record PcSample(DateTimeOffset At, double? Cpu, int? Memory, double? MemoryUsedGb, double? MemoryTotalGb,
    bool BatteryPresent, int? Battery, bool Charging, bool OnAc, IReadOnlyList<PcDisk> Disks,
    bool High, string? HighReason, IReadOnlyList<PcApp> Apps, string? AppsSort);

/// <summary>High load (user decision 2026-11-11): CPU ≥ 80% held for 10 seconds, or memory ≥ 90%.</summary>
public sealed class LoadJudge
{
    public const double CpuLimit = 80, MemoryLimit = 90;
    public static readonly TimeSpan CpuHold = TimeSpan.FromSeconds(10);
    private DateTimeOffset? cpuSince, previous;

    /// <summary>A CPU sample covers the interval since the previous sample, so the hold starts at that previous time.</summary>
    public string? Update(DateTimeOffset at, double? cpu, int? memory)
    {
        if (cpu >= CpuLimit) cpuSince ??= previous ?? at; else cpuSince = null;
        previous = at;
        if (memory >= MemoryLimit) return "memory";
        return cpuSince is { } since && at - since >= CpuHold ? "cpu" : null;
    }
}

/// <summary>
/// Samples only while started (the dashboard window is open). CPU, memory and battery every second,
/// disks every minute, the app list every 5 seconds while the detail view is open or the load is high.
/// </summary>
public sealed class PcStatusMonitor
{
    private static readonly TimeSpan DiskEvery = TimeSpan.FromMinutes(1), AppsEvery = TimeSpan.FromSeconds(5);
    private static readonly HashSet<string> NotApps = new(StringComparer.OrdinalIgnoreCase)
    { "Idle", "System", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "services", "lsass", "dwm" };

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly LoadJudge judge = new();
    private SystemStatus.CpuTimes? lastCpu;
    private IReadOnlyList<PcDisk> disks = Array.Empty<PcDisk>();
    private IReadOnlyList<PcApp> apps = Array.Empty<PcApp>();
    private Dictionary<int, (string Name, TimeSpan Cpu)> lastProcessCpu = new();
    private DateTimeOffset lastDisks = DateTimeOffset.MinValue, lastApps = DateTimeOffset.MinValue, lastAppsCpuAt;
    private string? appsSort;
    private bool diskBusy, appsBusy, wasHigh;

    public bool DetailOpen { get; set; }
    public event Action<PcSample>? Sampled;
    public bool Running => timer.IsEnabled;

    public PcStatusMonitor() => timer.Tick += (_, _) => Tick();

    public void Start() { if (timer.IsEnabled) return; lastCpu = SystemStatus.ReadCpuTimes(); timer.Start(); Tick(); }

    public void Stop()
    {
        timer.Stop(); lastCpu = null; lastProcessCpu = new(); apps = Array.Empty<PcApp>();
        lastApps = DateTimeOffset.MinValue; wasHigh = false;
    }

    private void Tick()
    {
        var now = DateTimeOffset.Now;
        var cpuTimes = SystemStatus.ReadCpuTimes();
        double? cpu = lastCpu is { } a && cpuTimes is { } b ? SystemStatus.CpuPercent(a, b) : null;
        lastCpu = cpuTimes;
        var memory = SystemStatus.ReadMemory();
        var power = SystemStatus.ReadPower();
        string? high = judge.Update(now, cpu, memory?.LoadPercent);

        if (now - lastDisks >= DiskEvery && !diskBusy) _ = RefreshDisksAsync(now);
        // Becoming high refreshes at once; otherwise every 5 seconds, and only when someone can see the list.
        bool wantApps = (DetailOpen || high is not null) && (now - lastApps >= AppsEvery || (high is not null && !wasHigh));
        if (wantApps && !appsBusy) _ = RefreshAppsAsync(now, high == "cpu" ? "cpu" : "memory");
        wasHigh = high is not null;

        const double Gb = 1024d * 1024 * 1024;
        Sampled?.Invoke(new PcSample(now, cpu is null ? null : Math.Round(cpu.Value, 1), memory?.LoadPercent,
            memory is { } m ? Math.Round((m.TotalBytes - m.AvailableBytes) / Gb, 1) : null,
            memory is { } t ? Math.Round(t.TotalBytes / Gb, 1) : null,
            power?.Present == true, power?.Present == true ? power.Value.Percent : null, power?.Charging == true, power?.OnAc == true,
            disks, high is not null, high, apps, appsSort));
    }

    private async Task RefreshDisksAsync(DateTimeOffset now)
    {
        diskBusy = true; lastDisks = now;
        try
        {
            // Fixed drives only: network or removable drives can block or vanish.
            disks = await Task.Run(() => DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .Select(d => new PcDisk(d.Name.TrimEnd('\\'), (int)Math.Round(100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize),
                    Math.Round(d.TotalFreeSpace / 1073741824d, 1), Math.Round(d.TotalSize / 1073741824d, 1)))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { diskBusy = false; }
    }

    private async Task RefreshAppsAsync(DateTimeOffset now, string sort)
    {
        appsBusy = true; lastApps = now;
        try
        {
            var previous = lastProcessCpu; var previousAt = lastAppsCpuAt;
            var (list, cpuTimes) = await Task.Run(() => ReadApps(previous, now - previousAt, sort));
            lastProcessCpu = cpuTimes; lastAppsCpuAt = now; apps = list; appsSort = sort;
        }
        finally { appsBusy = false; }
    }

    private static readonly HashSet<string> WindowsServices = new(StringComparer.OrdinalIgnoreCase)
    { "svchost", "WmiPrvSE", "dllhost", "RuntimeBroker", "taskhostw", "sihost", "fontdrvhost", "conhost", "spoolsv", "audiodg", "WUDFHost", "dasHost", "SearchIndexer", "SearchProtocolHost", "SearchFilterHost" };

    /// <summary>
    /// Display group for a process. Key groups rows; System rows are listed but never named as a likely cause.
    /// This app's WebView2 helpers are found by walking parent ids back to this process (they show apart from it in Task Manager).
    /// </summary>
    internal static (string Key, string Label, bool System) Group(string name, int pid, IReadOnlyDictionary<int, int> parents, int self)
    {
        if (name.StartsWith("DesktopAgent", StringComparison.OrdinalIgnoreCase)) return ("@self", "Desktop Agent (이 앱)", false);
        if (name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
        {
            for (int id = pid, hop = 0; hop < 4 && parents.TryGetValue(id, out int parent) && parent > 0 && parent != id; id = parent, hop++)
                if (parent == self) return ("@self", "Desktop Agent (이 앱)", false);
            return ("@webview", "WebView2 (다른 앱 화면)", false);
        }
        if (WindowsServices.Contains(name)) return ("@windows", "Windows 서비스", true);
        if (name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase)) return ("@vmmem", "Vmmem (WSL·가상 머신)", false);
        return (name.ToLowerInvariant(), name, false);
    }

    /// <summary>
    /// Private working set, as in Task Manager's memory column (the plain working set counts shared pages in every
    /// process and overstates multi-process apps; private bytes count reserved commit). Falls back to the working set
    /// only when a process denies query access. Each Process object is disposed right after its values are read.
    /// </summary>
    private static (IReadOnlyList<PcApp>, Dictionary<int, (string, TimeSpan)>) ReadApps(
        Dictionary<int, (string Name, TimeSpan Cpu)> previous, TimeSpan elapsed, string sort)
    {
        var groups = new Dictionary<string, (string Label, bool System, long Memory, double Cpu)>(StringComparer.Ordinal);
        var times = new Dictionary<int, (string, TimeSpan)>();
        double wall = elapsed.TotalMilliseconds * Environment.ProcessorCount;
        var parents = SystemStatus.ReadParents();
        int self = Environment.ProcessId;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name; long memory; int pid;
                try { name = process.ProcessName; pid = process.Id; memory = SystemStatus.ReadPrivateWorkingSet(pid) ?? process.WorkingSet64; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { continue; }
                if (NotApps.Contains(name)) continue;
                var (key, label, system) = Group(name, pid, parents, self);
                (string Label, bool System, long Memory, double Cpu) row = groups.GetValueOrDefault(key, (label, system, 0L, 0d));
                row.Memory += memory;
                try
                {
                    var used = process.TotalProcessorTime;
                    times[pid] = (name, used);
                    if (wall > 0 && previous.TryGetValue(pid, out var before) && before.Name == name)
                        row.Cpu += (used - before.Cpu).TotalMilliseconds / wall * 100;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                groups[key] = row;
            }
        }
        bool haveCpu = previous.Count > 0 && wall > 0;
        var list = groups.Values.Select(g => new PcApp(g.Label, (int)(g.Memory / 1048576), haveCpu ? Math.Round(Math.Max(0, g.Cpu), 1) : null, g.System));
        list = sort == "cpu" && haveCpu ? list.OrderByDescending(a => a.CpuPercent) : list.OrderByDescending(a => a.MemoryMb);
        return (list.Take(6).ToList(), times);
    }
}
