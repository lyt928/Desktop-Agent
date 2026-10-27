using System;
using System.Diagnostics;

namespace DesktopAgent.Appearance;

// Opt-in local measurements. Production does not retain events or start clocks.
internal static class UiPerformanceDiagnostics
{
    internal static Action<string,double>? Observe { get; set; }
    internal static long Start() => Observe is null ? 0 : Stopwatch.GetTimestamp();
    internal static void Record(string operation,long started=0) => Observe?.Invoke(operation,started==0?0:Stopwatch.GetElapsedTime(started).TotalMilliseconds);
}
