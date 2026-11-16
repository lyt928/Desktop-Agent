using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Notifications;
using DesktopAgent.Features.Timer;
using DesktopAgent.Features.Weather;
using Xunit;

namespace DesktopAgent.Tests;

// 7-7a: the duck notices keep the services' moments but carry an icon, values and the spoken sentence.
public class DuckNoticeTests
{
    [Fact]
    public void Pomodoro_and_countdown_moments_become_icon_notices()
    {
        long now = 0;
        var notices = new List<DuckNotice>();
        var session = new PomodoroSession(new PomodoroEngine(() => now), new CountdownEngine(() => now), notify: notices.Add);
        Assert.True(session.Engine.Start(new PomodoroOptions(25, 5, 1, true, 30)));
        now += 25 * 60_000; session.Engine.Advance();   // focus 1 ends → break
        now += 5 * 60_000; session.Engine.Advance();    // break ends → focus 2
        now += 25 * 60_000; session.Engine.Advance();   // last focus ends → long break (set done)
        now += 30 * 60_000; session.Engine.Advance();   // long break ends → all done

        Assert.Equal(new[] { "timer", "coffee", "timer", "party-popper", "party-popper" }, notices.Select(n => n.Icon));
        Assert.Equal("25:00", notices[0].Values.Single().Text);
        Assert.Equal("05:00", notices[1].Values.Single().Text);
        Assert.Equal("accent-2-text", notices[1].IconColor);
        Assert.Equal("집중 시작 · 25분", notices[0].Speech);
        Assert.Empty(notices[4].Values);
        Assert.All(notices, n => Assert.Equal(DuckNoticeTarget.Timer, n.Opens));

        notices.Clear();
        Assert.True(session.Countdown.Start(90));
        now += 91_000; session.Countdown.Advance();
        var done = Assert.Single(notices);
        Assert.Equal(("timer", "check", "success"), (done.Icon, done.Badge, done.BadgeColor));
        session.Dispose();
    }

    [Fact]
    public void Clock_text_for_long_phases() => Assert.Equal(("1:30:00", "1시간 30분"), (DuckNotice.Clock(90), DuckNotice.Minutes(90)));

    [Fact]
    public void Morning_weather_notice_uses_the_day_icon_temperatures_and_rain_chance()
    {
        var rainy = new WeatherDay(new DateOnly(2026, 11, 16), "흐림 · 강수 없음 · 강수확률 최대 20%", "흐림 · 비 · 강수확률 최대 60%", 3, 12, null, null);
        var notice = WeatherForecast.MorningNotice(rainy, "서울 오늘 예보");
        Assert.Equal("cloud-rain", notice.Icon);
        Assert.Equal(new[] { "3°/12°", "60%" }, notice.Values.Select(v => v.Text));
        Assert.Equal(DuckNoticeTarget.Weather, notice.Opens);

        var clear = new WeatherDay(new DateOnly(2026, 11, 16), "맑음 · 강수 없음 · 강수확률 최대 0%", "구름 많음 · 강수 없음", null, null, 4.4, 9.6);
        var dry = WeatherForecast.MorningNotice(clear, "서울 오늘 예보");
        Assert.Equal("cloud-sun", dry.Icon);                       // the cloudier half wins
        Assert.Equal(new[] { "4°/10°" }, dry.Values.Select(v => v.Text)); // 0% left out; range used without official min/max
    }

    [Theory]
    [InlineData(10, false, "10분 뒤")]
    [InlineData(90, false, "1시간 30분 뒤")]
    [InlineData(120, false, "2시간 뒤")]
    [InlineData(-5, false, "진행 중")]
    [InlineData(10, true, "마감")]
    public void Reminder_time_text(int minutesAhead, bool due, string expected)
    {
        var now = new DateTimeOffset(2026, 11, 16, 5, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, CharacterNotificationBubbleWindow.WhenText(now.AddMinutes(minutesAhead), due, now));
    }
}
