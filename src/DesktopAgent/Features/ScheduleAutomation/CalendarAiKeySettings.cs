using System;
using System.IO;
using System.Security;

namespace DesktopAgent.Features.ScheduleAutomation;

internal static class CalendarAiKeySettings
{
    internal static string? Read()
    {
        string? environment = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(environment)) return environment.Trim();

        // Development builds locate the repository without relying on the launch directory.
        string directory = AppContext.BaseDirectory;
        for (var candidate = new DirectoryInfo(directory); candidate is not null; candidate = candidate.Parent)
        {
            if (!File.Exists(Path.Combine(candidate.FullName, "DesktopAgent.slnx"))) continue;
            directory = candidate.FullName;
            break;
        }

        string path = Path.Combine(directory, ".env.local");
        try
        {
            if (!File.Exists(path)) return null;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
                int separator = line.IndexOf('=');
                if (separator < 0 || line[..separator].Trim() != "OPENAI_API_KEY") continue;
                string value = line[(separator + 1)..].Trim();
                if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                    value = value[1..^1].Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Do not expose file contents, paths or parser exceptions containing credentials.
            throw new CalendarAiException(".env.local 파일을 읽지 못했습니다. 파일 접근 권한을 확인해 주세요.");
        }
    }
}
