using System;
using System.Runtime.InteropServices;

namespace DesktopAgent.Features.Timer;

internal static class TimerClock
{
    // Includes sleep/hibernation, independent of wall-clock changes.
    public static long Milliseconds() => checked((long)GetTickCount64());
    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();
}
