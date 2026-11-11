using System;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class CpuForecastWarningTracker
{
    private DateTimeOffset? previous;
    private int risks, recovered;
    private bool warned;
    internal void Reset() { previous = null; risks = recovered = 0; warned = false; }
    internal bool Observe(CpuForecast forecast, double? current)
    {
        if (previous is { } before && (forecast.AtUtc <= before || forecast.AtUtc - before > TimeSpan.FromSeconds(30))) Reset();
        previous = forecast.AtUtc;
        if (forecast.Method != CpuForecastMethod.Ai || forecast.PredictedMeanPercent is not { } predicted || current is null)
        { risks = recovered = 0; warned = false; return false; }
        if (predicted >= 90 && current < 90)
        {
            recovered = 0; risks++;
            if (risks >= 3 && !warned) { warned = true; return true; }
            return false;
        }
        risks = 0;
        if (predicted < 75 && current < 75)
        { if (++recovered >= 6) warned = false; }
        else recovered = 0;
        return false;
    }
}
