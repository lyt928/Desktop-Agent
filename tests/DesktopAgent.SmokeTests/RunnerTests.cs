using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal static class RunnerTests
{
    internal static async Task<int> RunAsync()
    {
        var report = new TestRun(["catalog", "failure-report", "cli-process"], Console.Out);
        try
        {
            await report.ExecuteAsync("catalog", () =>
            {
                Check(TestCatalog.Suites.Select(s => s.Id).Distinct().Count() == TestCatalog.Suites.Length, "unique suite IDs");
                Check(TestCatalog.Options.Select(s => s.Name).Distinct().Count() == TestCatalog.Options.Length, "unique CLI options");
                foreach (var option in TestCatalog.Options)
                {
                    Check(TestCatalog.ValidArguments([option.Name]), "known option " + option.Name);
                    Check(TestCatalog.Select([option.Name]).Select(s => s.Id).SequenceEqual(option.Suites), "resolved selection " + option.Name);
                    Check(option.Suites.Distinct().Count() == option.Suites.Length, "no duplicate execution " + option.Name);
                }
                string[] baseline = ["news", "weather", "character-ready", "local-provider", "ai-service", "ai-relay", "character-assets", "behavior", "motion", "native-window", "menu", "glass-menu", "chat", "chat-tasks", "chat-ai", "schedule-inputs", "schedule-prepared", "schedule-automation", "todo-store", "organizer", "todo-schedule", "calendar-merge", "notifications", "storage", "storage-persistence", "storage-feedback", "storage-refresh", "storage-glass", "timer-ui", "pomodoro", "countdown", "timer-integration", "recording", "recording-processing", "translation-recovery", "note-shutdown-prepare"];
                Check(TestCatalog.Select([]).Select(s => s.Id).SequenceEqual(baseline), "pre-refactor default coverage and order retained");
                Check(!TestCatalog.ValidArguments(["--todo-misspelled", "unused"]), "unknown todo helper rejected");
                Check(!TestCatalog.ValidArguments(["--warehouse-after-theme-typo"]), "unknown theme suffix rejected");
                Check(!TestCatalog.ValidArguments(["--shutdown-probe", "unknown"]), "unknown shutdown scenario rejected");
                foreach (var helper in TestCatalog.Helpers)
                    Check(!TestCatalog.ValidArguments([helper.Key]), "helper arity enforced " + helper.Key);
                return Task.CompletedTask;
            });
            await report.ExecuteAsync("failure-report", async () =>
            {
                using var log = new StringWriter();
                var run = new TestRun(["ok", "broken", "later"], log);
                await run.ExecuteAsync("ok", () => Task.CompletedTask);
                bool propagated = false;
                try { await run.ExecuteAsync("broken", () => Task.FromException(new IOException("injected"))); }
                catch (IOException) { propagated = true; }
                run.Summary();
                Check(propagated && run.Results["broken"] == "FAIL" && run.Results["later"] == "NOT_RUN", "failure propagates and remaining work is not counted as passed");
                Check(log.ToString().Contains("planned=3 passed=1 failed=1 not_run=1"), "summary separates suites and unexecuted work");
            });
            await report.ExecuteAsync("cli-process", async () =>
            {
                var list = await TestChildProcess.RunAsync(TimeSpan.FromSeconds(20), "--list");
                Check(list.ExitCode == 0 && list.Output.Contains("default=False") && list.Output.Contains("--weather-live-check") && !list.Output.Contains("SUITE START"), "listing includes optional checks without executing them");
                foreach (string[] arguments in new[] { new[] { "--typo" }, new[] { "--weather-only", "extra" }, new[] { "--todo-typo", "unused" }, new[] { "--t32-seed" } })
                {
                    var bad = await TestChildProcess.RunAsync(TimeSpan.FromSeconds(20), arguments);
                    Check(bad.ExitCode == 2 && bad.Error.Contains("No tests were started") && !bad.Output.Contains("SUITE START"), "invalid CLI exits without starting app: " + arguments[0]);
                }
            });
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { report.Summary(); }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS runner: " + message);
    }
}
