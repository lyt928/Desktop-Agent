using System;
using System.IO;
using System.Text.Json;

namespace DesktopAgent.Features.Weather;

public sealed class WeatherConfigurationException(string message) : Exception(message);

public static class WeatherApiSettings
{
    public const string EnvironmentVariable = "DESKTOP_AGENT_WEATHER_API_KEY";
    public static string Read() => ReadFrom(
        Path.Combine(AppContext.BaseDirectory, "weather-api.local.json"),
        Environment.GetEnvironmentVariable(EnvironmentVariable));

    // Called inside the weather request's background task. Never return parser/IO details containing secrets.
    public static string ReadFrom(string path, string? environmentKey)
    {
        if (!string.IsNullOrWhiteSpace(environmentKey)) return environmentKey.Trim();
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("ApiKey", out var value) && value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString())) return value.GetString()!.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            throw new WeatherConfigurationException("날씨 API 설정을 읽을 수 없습니다. weather-api.local.json 또는 DESKTOP_AGENT_WEATHER_API_KEY 환경변수를 확인하세요.");
        }
        throw new WeatherConfigurationException("날씨 API 키가 비어 있습니다. weather-api.local.json의 ApiKey 또는 DESKTOP_AGENT_WEATHER_API_KEY 환경변수를 설정하세요.");
    }
}
