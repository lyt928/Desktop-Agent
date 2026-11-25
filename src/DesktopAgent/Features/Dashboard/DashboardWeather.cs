using System;
using System.Linq;
using DesktopAgent.Features.Weather;

namespace DesktopAgent.Features.Dashboard;

/// <summary>First non-zero PTY slot between now and midnight (KST). Time is the forecast slot start.</summary>
public sealed record RainStart(DateTimeOffset Time, string Kind, int? Pop);

/// <summary>HasData is false when no PTY slot exists for the rest of today, so "no rain" is never claimed without data.</summary>
public sealed record RainOutlook(bool HasData, RainStart? Start);

/// <summary>
/// State: "setup" (no stored forecast and no failure other than a missing key), "unavailable" (no forecast, other failure),
/// "stale" (only the issue time is shown), "fresh".
/// </summary>
public sealed record DashboardWeatherTile(string State, string? Region, string? IssuedAt, string? Message, bool Busy,
    double? Now, string? Sky, double? Minimum, double? Maximum, bool RainData, string? RainAt, string? RainKind, int? RainPop, bool RainNow);

public static class DashboardWeather
{
    public static RainOutlook FindRainStart(WeatherBatch batch, DateTimeOffset now)
    {
        var local = now.ToOffset(WeatherForecast.Korea);
        var midnight = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, WeatherForecast.Korea).AddDays(1);
        // Hourly slots: the slot that started within the last hour still covers "now".
        var slots = batch.Points.Where(p => p.Category == "PTY" && p.Time > now.AddHours(-1) && p.Time < midnight)
            .OrderBy(p => p.Time).ToArray();
        if (slots.Length == 0) return new RainOutlook(false, null);
        var first = slots.FirstOrDefault(p => p.Value != 0);
        if (first is null) return new RainOutlook(true, null);
        var pop = batch.Points.FirstOrDefault(p => p.Category == "POP" && p.Time == first.Time);
        return new RainOutlook(true, new RainStart(first.Time, Kind(first.Value), pop is null ? null : (int)pop.Value));
    }

    private static string Kind(double pty) => pty switch { 1 => "비", 2 => "비/눈", 3 => "눈", 4 => "소나기", _ => "강수" };

    public static DashboardWeatherTile Build(WeatherService? service, DateTimeOffset now)
    {
        if (service is null)
            return new("setup", null, null, null, false, null, null, null, null, false, null, null, null, false);
        var batch = service.Batch;
        if (batch is null)
        {
            bool setup = service.ErrorCode is null or "key_missing" or "cancelled";
            return new(setup ? "setup" : "unavailable", service.Preferences.Region, null, setup ? null : service.Message, service.Busy,
                null, null, null, null, false, null, null, null, false);
        }
        string issued = batch.IssuedAt.ToString("o");
        if (service.Stale)
            return new("stale", batch.Region, issued, null, service.Busy, null, null, null, null, false, null, null, null, false);

        WeatherPoint? Slot(string category) => batch.Points.Where(p => p.Category == category && p.Time > now.AddHours(-1))
            .OrderBy(p => p.Time).FirstOrDefault();
        var today = WeatherForecast.Days(batch, now).FirstOrDefault();
        string? sky = Slot("SKY")?.Value switch { 1 => "맑음", 3 => "구름 많음", 4 => "흐림", _ => null };
        var rain = FindRainStart(batch, now);
        var slotNow = now.AddHours(-1);
        return new("fresh", batch.Region, issued, null, service.Busy, Slot("TMP")?.Value, sky,
            today?.Minimum ?? today?.RangeMinimum, today?.Maximum ?? today?.RangeMaximum,
            rain.HasData, rain.Start?.Time.ToString("o"), rain.Start?.Kind, rain.Start?.Pop,
            rain.Start is { } start && start.Time <= now && start.Time > slotNow);
    }
}
