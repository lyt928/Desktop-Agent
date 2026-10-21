using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

internal sealed class TestRun(IEnumerable<string> planned, TextWriter output)
{
    private readonly Dictionary<string, string> results = planned.ToDictionary(id => id, _ => "NOT_RUN");
    internal IReadOnlyDictionary<string, string> Results => results;

    internal async Task ExecuteAsync(string id, Func<Task> action)
    {
        if (results[id] != "NOT_RUN") throw new InvalidOperationException("Suite already executed: " + id);
        output.WriteLine("SUITE START " + id);
        try
        {
            await action();
            results[id] = "PASS";
            output.WriteLine("SUITE PASS " + id);
        }
        catch
        {
            results[id] = "FAIL";
            output.WriteLine("SUITE FAIL " + id);
            throw;
        }
    }

    internal void Summary()
    {
        foreach (var row in results.Where(row => row.Value == "NOT_RUN"))
            output.WriteLine("SUITE NOT_RUN " + row.Key);
        output.WriteLine($"SUITE SUMMARY planned={results.Count} passed={results.Count(x => x.Value == "PASS")} failed={results.Count(x => x.Value == "FAIL")} not_run={results.Count(x => x.Value == "NOT_RUN")}");
        output.WriteLine("Suite counts are not assertion counts or coverage percentages. Unselected suites are outside this run.");
    }
}
