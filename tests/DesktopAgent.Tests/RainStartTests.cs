using DesktopAgent.Features.Dashboard;
using DesktopAgent.Features.Weather;
using Xunit;

namespace DesktopAgent.Tests;

// Forecast day 2026-11-11 (KST). Slots are "HH=PTY/POP"; "+00" is 00:00 of the next day.
public class RainStartTests
{
    private static readonly TimeSpan Kst = WeatherForecast.Korea;

    [Theory]
    // The slot that started within the last hour still covers now; the one before it does not.
    [InlineData("14:30", "13=1/90,14=4/60,15=1/70", "14:00 소나기 60")]
    [InlineData("14:00", "13=1/90,14=0/20,15=3/70", "15:00 눈 70")]
    // Only until midnight: 23:00 counts, next day's 00:00 does not.
    [InlineData("22:10", "22=0/10,23=2/40", "23:00 비/눈 40")]
    [InlineData("22:10", "22=0/10,23=0/10,+00=1/80", "없음")]
    // A PTY slot without a matching POP keeps the start and reports no chance value.
    [InlineData("09:00", "09=0,10=1", "10:00 비 -")]
    // No PTY data for the rest of today is not the same as "no rain".
    [InlineData("14:30", "13=1/90,+00=1/80", "자료 없음")]
    public void Rain_start_is_first_nonzero_slot_until_midnight(string now, string slots, string expected)
    {
        var points = new List<WeatherPoint>();
        foreach (var slot in slots.Split(','))
        {
            var (hour, values) = (slot.Split('=')[0], slot.Split('=')[1].Split('/'));
            var time = hour == "+00" ? At(0).AddDays(1) : At(int.Parse(hour));
            points.Add(new WeatherPoint(time, "PTY", double.Parse(values[0])));
            if (values.Length > 1) points.Add(new WeatherPoint(time, "POP", double.Parse(values[1])));
        }
        var batch = new WeatherBatch("서울", At(5), At(5), points.ToArray());
        var parts = now.Split(':');
        var outlook = DashboardWeather.FindRainStart(batch, At(int.Parse(parts[0])).AddMinutes(int.Parse(parts[1])));

        string actual = !outlook.HasData ? "자료 없음" : outlook.Start is not { } start ? "없음"
            : $"{start.Time:HH:mm} {start.Kind} {(start.Pop?.ToString() ?? "-")}";
        Assert.Equal(expected, actual);
    }

    private static DateTimeOffset At(int hour) => new(2026, 11, 11, hour, 0, 0, Kst);
}
