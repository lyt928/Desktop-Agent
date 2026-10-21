using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

internal sealed record ChildResult(int ExitCode, string Output, string Error);

internal static class TestChildProcess
{
    internal static async Task<ChildResult> RunAsync(TimeSpan timeout, params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start test child.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"Test child timed out: {string.Join(' ', arguments)}\n{await output}\n{await error}");
        }
        return new(process.ExitCode, await output, await error);
    }
}
