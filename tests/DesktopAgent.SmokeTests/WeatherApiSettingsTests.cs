using System;
using System.IO;
using DesktopAgent.Features.Weather;

internal static class WeatherApiSettingsTests
{
    public static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), "DesktopAgent-weather-config-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"ApiKey\":\" fixture-only-local \"}");
            Check(WeatherApiSettings.ReadFrom(path, null) == "fixture-only-local", "weather key read from separate config");
            Check(WeatherApiSettings.ReadFrom(path, " fixture-only-env ") == "fixture-only-env", "environment key overrides local config");
            foreach (string input in new[] { "{broken fixture-sensitive-value", "{\"ApiKey\":42}", "{\"ApiKey\":\" \"}", "[]" })
            {
                File.WriteAllText(path, input);
                try { WeatherApiSettings.ReadFrom(path, null); throw new Exception("invalid config accepted"); }
                catch (WeatherConfigurationException ex) { Check(!ex.Message.Contains("fixture-sensitive-value") && ex.InnerException is null, "invalid weather config gives secret-free diagnostic"); }
            }
            File.Delete(path);
            Check(WeatherApiSettings.ReadFrom(path, "fixture-only-env") == "fixture-only-env", "environment setup needs no local file");
            try { WeatherApiSettings.ReadFrom(path, null); throw new Exception("missing config accepted"); }
            catch (WeatherConfigurationException) { Check(true, "missing weather config blocks request with setup guidance"); }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); Console.WriteLine("PASS: " + message); }
}
