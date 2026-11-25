using DesktopAgent.Features.Weather;
using Xunit;

namespace DesktopAgent.Tests;

// 7-6a: the 날씨 cards pick their icon from the period text WeatherForecast builds (sky = cloudiest, rain kinds).
public class WeatherIconTests
{
    [Theory]
    [InlineData("맑음 · 강수 없음 · 강수확률 최대 10%", "sun")]
    [InlineData("구름 많음 · 강수 없음", "cloud-sun")]
    [InlineData("흐림 · 강수 없음 · 강수확률 최대 30%", "cloud")]
    [InlineData("흐림 · 비 · 강수확률 최대 60%", "cloud-rain")]
    [InlineData("구름 많음 · 소나기 · 강수확률 최대 60%", "cloud-rain")]
    [InlineData("흐림 · 눈 · 강수확률 최대 70%", "cloud-snow")]
    [InlineData("흐림 · 비/눈 · 강수확률 최대 70%", "cloud-snow")]
    [InlineData("흐림 · 비·눈 · 강수확률 최대 70%", "cloud-rain")]
    [InlineData("하늘 정보 없음 · 강수 정보 없음", "cloud-off")]
    [InlineData("맑음 (일부 자료 없음) · 강수 자료 일부 없음", "sun")]
    public void Period_text_maps_to_one_icon(string period, string icon) => Assert.Equal(icon, WeatherWindow.SkyIcon(period));

    [Fact]
    public void No_forecast_has_no_icon() => Assert.Null(WeatherWindow.SkyIcon("예보 없음"));
}
