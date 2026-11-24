using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.Chat;

namespace DesktopAgent.Features.PcDiagnostics;

internal static class PcDiagnosticAi
{
    internal static string Payload(Incident item, int count)
    {
        // Event data can contain user paths; send only a validated executable basename.
        string target = Path.GetFileName(item.Detail.Replace('\\', '/'));
        if (target.Length > 128 || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            target.IndexOfAny(new[] { '\r', '\n', '\t', '"' }) >= 0) target = "";
        return JsonSerializer.Serialize(new { log = item.Log, provider = item.Provider, id = item.Id,
            target, count, period = "최근 7일" });
    }

    private static ProcessStartInfo StartInfo(bool redirect)
    {
        var executable = ChatAiConnection.RelayExecutable();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = redirect, RedirectStandardOutput = redirect, RedirectStandardError = redirect,
            WorkingDirectory = Path.GetDirectoryName(executable)! };
        // A development checkout can have the required ASP.NET runtime only in .tools.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var localRuntime = Path.Combine(directory.FullName, ".tools", "dotnet");
            if (File.Exists(Path.Combine(directory.FullName, "DesktopAgent.slnx")) && File.Exists(Path.Combine(localRuntime, "dotnet.exe")))
            {
                start.Environment["DOTNET_ROOT"] = localRuntime;
                break;
            }
        }
        return start;
    }

    internal static void ConfigureKey()
    {
        var start = StartInfo(false);
        start.ArgumentList.Add("configure-key");
        Process.Start(start)?.Dispose();
    }

    internal static async Task<string> AnalyzeAsync(string payload, CancellationToken cancellationToken)
    {
        var start = StartInfo(true);
        start.ArgumentList.Add("diagnose-pc-event");
        using var process = Process.Start(start) ?? throw new IOException("AI 실행 파일을 열지 못했습니다.");
        using var registration = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        await process.StandardInput.WriteLineAsync(payload.AsMemory(), cancellationToken);
        process.StandardInput.Close();
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        string output = await outputTask;
        await errorTask;
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output) || output.Length > 12000)
            throw new IOException("AI 응답을 받지 못했습니다. API 키와 네트워크를 확인하세요. 전송 후 실패했을 경우 요금이 발생했을 수 있습니다.");
        return output.Trim();
    }
}
