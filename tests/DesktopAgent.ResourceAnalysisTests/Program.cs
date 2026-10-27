using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DesktopAgent.Features.ResourceMonitoring;
using DesktopAgent.ResourceAnalysis;
using Microsoft.Data.Sqlite;

return Checks.Run();

internal static class Checks
{
    private const long GiB = 1024L * 1024 * 1024;
    private const long Step = 8L * 1024 * 1024;
    private static readonly DateTimeOffset Start = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "DesktopAgent-ResourceAnalysis-Checks-" + Guid.NewGuid().ToString("N"));

    public static int Run()
    {
        (string Name, Action Check)[] tests =
        [
            ("known linear forecast and persistence errors", Linear),
            ("time split purges overlapping history and labels", Split),
            ("future changes cannot alter origin features", NoFutureLeakage),
            ("gaps and memory changes split independent segments", Segments),
            ("labels use timestamps and respect the delay limit", LabelAlignment),
            ("known error and advance risk metrics", Metrics),
            ("empty and short histories report unevaluated metrics", EmptyAndShort),
            ("invalid rows and ambiguous timestamps are rejected", InvalidAndDuplicate),
            ("analysis leaves a synthetic source DB unchanged", ReadOnlyIntegration),
            ("WAL reader sees only committed synthetic samples", WalRead),
            ("missing source and existing output do not create or overwrite", FailurePaths),
            ("CSV and JSON remain machine readable across cultures", ExportCulture)
        ];
        tests = tests.Concat(FastTreeChecks.Tests(Root)).ToArray();
        Directory.CreateDirectory(Root);
        int failed = 0;
        try
        {
            foreach ((string name, Action check) in tests)
            {
                try { check(); Console.WriteLine("PASS: " + name); }
                catch (Exception exception) { failed++; Console.WriteLine("FAIL: " + name + ": " + exception); }
            }
        }
        finally
        {
            string resolved = Path.GetFullPath(Root);
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(resolved).StartsWith("DesktopAgent-ResourceAnalysis-Checks-", StringComparison.Ordinal))
                throw new InvalidOperationException("Refusing to remove a directory outside the isolated test workspace.");
            Directory.Delete(resolved, recursive: true);
        }
        Console.WriteLine($"{tests.Length - failed} PASS / {failed} FAIL (synthetic data only)");
        return failed == 0 ? 0 : 1;
    }

    private static ResourceSample[] Samples(int count = 400, int interval = 10) =>
        Enumerable.Range(0, count).Select(i => new ResourceSample(Start.AddSeconds(i * interval), 16 * GiB, 8 * GiB - i * Step)).ToArray();

    private static AnalysisResult Build(ResourceSample[] samples) =>
        MemoryDataset.Build(new SampleReadResult(samples.Length, 0, 0, samples));

    private static void Linear()
    {
        AnalysisResult result = Build(Samples());
        Require(result.Rows.Count == 346, "20+ samples / 4 minute history and 5 minute future boundaries");
        Near(result.Summary.AllRows.ExistingTrend.Regression.MaeGiB!.Value, 0, 2d / GiB);
        Near(result.Summary.AllRows.CurrentValue.Regression.MaeGiB!.Value, 30d * Step / GiB);
        Require(result.Rows[0].OriginUtc == Start.AddMinutes(4), "first eligible origin");
        Require(result.Rows[0].LabelUtc == Start.AddMinutes(9), "first actual future label");
        Require(result.Rows[^1].LabelUtc == Samples()[^1].CapturedAtUtc, "last future label is observed");
    }

    private static void Split()
    {
        AnalysisResult result = Build(Samples());
        Require(result.Summary.TrainRows > 0 && result.Summary.TestRows > 0 && result.Summary.PurgedRows > 0, "all split groups exist");
        Require(result.Rows.Where(r => r.Split == "train").All(r => r.LabelUtc < result.Summary.TestHistoryStartsUtc), "no shared training label / evaluation history");
        Require(result.Rows.Where(r => r.Split == "test").All(r => r.OriginUtc >= result.Summary.TestStartsUtc), "held out origins are later");
        Require(result.Summary.TrainRows + result.Summary.TestRows + result.Summary.PurgedRows == result.Rows.Count, "all rows accounted for");
        Require(result.Summary.TestOnly.ExistingTrend.Regression.Count == result.Summary.TestRows, "test metrics use held-out rows only");
    }

    private static void NoFutureLeakage()
    {
        ResourceSample[] original = Samples();
        DatasetRow before = Build(original).Rows[0];
        ResourceSample[] modified = original.Select(s => s.CapturedAtUtc > before.OriginUtc
            ? s with { AvailablePhysicalBytes = s.AvailablePhysicalBytes + GiB } : s).ToArray();
        DatasetRow after = Build(modified).Rows[0];
        Require(before.Features == after.Features, "features must depend on past samples only");
        Require(before.TrendPredictionGiB == after.TrendPredictionGiB, "baseline must not see future labels");
        Near(after.LabelAvailableGiB - before.LabelAvailableGiB, 1);
    }

    private static void Segments()
    {
        ResourceSample[] first = Samples(200);
        ResourceSample[] second = Samples(200).Select(s => s with { CapturedAtUtc = s.CapturedAtUtc.AddHours(2) }).ToArray();
        AnalysisResult gap = Build(first.Concat(second).ToArray());
        Require(gap.Summary.Audit.GapsOver30Seconds == 1 && gap.Summary.Audit.Segments == 2, "one gap creates two sessions");
        Require(gap.Rows.Count == 292, "no examples bridge the gap");
        Require(gap.Rows.Where(r => r.Segment == 1).All(r => r.LabelUtc <= first[^1].CapturedAtUtc), "future label remains in session");
        ResourceSample[] memory = Samples().Select((s, i) => i >= 200 ? s with { TotalPhysicalBytes = 32 * GiB } : s).ToArray();
        AnalysisResult changed = Build(memory);
        Require(changed.Summary.Audit.TotalMemoryChanges == 1 && changed.Summary.Audit.Segments == 2, "hardware change resets history");
        Require(changed.Rows.Count == 292, "no examples span different total memory sizes");
    }

    private static void LabelAlignment()
    {
        AnalysisResult jitter = Build(Samples(200, interval: 11));
        Require(jitter.Rows.Count > 0 && jitter.Rows.All(r => (r.LabelUtc - r.OriginUtc).TotalSeconds == 308), "target follows wall time, not 30 rows");
        ResourceSample[] missing = Samples(120).Where((s, i) => i is not (54 or 55)).ToArray();
        AnalysisResult result = Build(missing);
        Require(result.Summary.Audit.GapsOver30Seconds == 0, "30 second gaps are allowed");
        Require(result.Rows.All(r => r.OriginUtc != Start.AddMinutes(4)), "20 second late target is rejected");
        Require(result.Rows.Any(r => r.OriginUtc == Start.AddMinutes(4).AddSeconds(10) &&
            r.LabelUtc == Start.AddMinutes(9).AddSeconds(20)), "10 second late target is accepted");
    }

    private static void Metrics()
    {
        DatasetRow seed = Build(Samples(120)).Rows[0];
        DatasetRow a = seed with
        {
            Features = seed.Features with { CurrentGiB = 3 }, LabelAvailableGiB = 2,
            ThresholdGiB = 1.6, TrendPredictionGiB = 1, TrendRisk = true, ObservedFutureRisk = true
        };
        DatasetRow b = a with { Features = a.Features with { CurrentGiB = 5 }, TrendPredictionGiB = 4, ObservedFutureRisk = false };
        Evaluation score = MemoryDataset.Evaluate([a, b]);
        Near(score.ExistingTrend.Regression.MaeGiB!.Value, 1.5);
        Near(score.ExistingTrend.Regression.RmseGiB!.Value, Math.Sqrt(2.5));
        Near(score.ExistingTrend.Regression.BiasGiB!.Value, .5);
        Near(score.CurrentValue.Regression.MaeGiB!.Value, 2);
        Near(score.ExistingTrend.AdvanceRisk.Precision!.Value, .5);
        Near(score.ExistingTrend.AdvanceRisk.Recall!.Value, 1);
        Evaluation low = MemoryDataset.Evaluate([a, b, a with { Features = a.Features with { CurrentGiB = .5 } }]);
        Require(low.ExistingTrend.AdvanceRisk.EligibleOrigins == 2, "already-low sample excluded from advance warning");
        Require(low.ExistingTrend.Regression.Count == 3, "already-low sample still has a numerical forecast error");
        Require(MemoryDataset.Evaluate([b]).ExistingTrend.AdvanceRisk.Recall is null, "no actual risk means unevaluated recall");
    }

    private static void EmptyAndShort()
    {
        foreach (ResourceSample[] samples in new[] { Array.Empty<ResourceSample>(), Samples(10) })
        {
            AnalysisResult result = Build(samples);
            Require(result.Rows.Count == 0 && result.Summary.TestRows == 0, "no fabricated future examples");
            Require(result.Summary.AllRows.ExistingTrend.Regression.MaeGiB is null, "no samples is not zero error");
            string folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
            ReportWriter.Write(result, folder);
            Require(File.ReadAllLines(Path.Combine(folder, "train.csv")).Length == 1, "empty CSV has header");
            using JsonDocument report = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "report.json")));
            Require(report.RootElement.GetProperty("summary").GetProperty("testOnly").GetProperty("existingTrend")
                .GetProperty("regression").GetProperty("maeGiB").ValueKind == JsonValueKind.Null, "JSON null metrics");
        }
    }

    private static void InvalidAndDuplicate()
    {
        string path = NewDatabase("invalid.db", Samples(10));
        using (var connection = Open(path))
        {
            Insert(connection, "bad-time", 16 * GiB, 8 * GiB);
            Insert(connection, Start.AddHours(10).ToString("O"), 16 * GiB, -1L);
            Insert(connection, Start.AddHours(11).ToString("O"), "not-an-integer", 8 * GiB);
            Insert(connection, Start.ToOffset(TimeSpan.FromHours(9)).ToString("O"), 16 * GiB, 8 * GiB);
        }
        SampleReadResult read = SampleReader.Read(path);
        Require(read.RawRows == 14 && read.InvalidRows == 3 && read.DuplicateRows == 2 && read.Samples.Length == 9, "invalid and duplicate audit counts");
        Require(read.Samples.All(s => s.CapturedAtUtc != Start), "all ambiguous copies excluded");
    }

    private static void ReadOnlyIntegration()
    {
        string path = NewDatabase("readonly.db", Samples());
        byte[] before = SHA256.HashData(File.ReadAllBytes(path));
        string directory = Path.Combine(Root, "integration");
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = AnalysisCommand.Run(["--database", path, "--output", directory], output, error);
        Require(exit == 0, "synthetic analysis command succeeds: " + error);
        Require(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "source bytes unchanged including old samples");
        Require(SampleReader.Read(path).RawRows == 400, "no retention cleanup");
        Require(Directory.GetFiles(directory).Length == 5 && File.Exists(Path.Combine(directory, "report.md")), "five complete report files");
        Require(!File.Exists(path + "-wal") && !File.Exists(path + "-shm") && !File.Exists(path + "-journal"), "no leftover sidecars for DELETE journal fixture");
    }

    private static void WalRead()
    {
        string path = NewDatabase("wal.db", Samples(20));
        using var writer = Open(path);
        using (var mode = writer.CreateCommand()) { mode.CommandText = "PRAGMA journal_mode=WAL;"; mode.ExecuteScalar(); }
        using (var transaction = writer.BeginTransaction())
        {
            using var command = writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO resource_samples VALUES($at,$total,$available);";
            command.Parameters.AddWithValue("$at", Start.AddSeconds(200).ToString("O"));
            command.Parameters.AddWithValue("$total", 16 * GiB);
            command.Parameters.AddWithValue("$available", 8 * GiB);
            command.ExecuteNonQuery();
            Require(SampleReader.Read(path).RawRows == 20, "uncommitted writer data excluded");
            transaction.Commit();
        }
        Require(SampleReader.Read(path).RawRows == 21, "committed WAL data is visible on next analysis");
    }

    private static void FailurePaths()
    {
        string missing = Path.Combine(Root, "missing", "source.db");
        string target = Path.Combine(Root, "missing-output");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Require(AnalysisCommand.Run(["--database", missing, "--output", target], output, error) == 1, "missing DB fails");
        Require(!File.Exists(missing) && !Directory.Exists(target), "missing DB/output not created");
        string existing = Path.Combine(Root, "existing-output");
        Directory.CreateDirectory(existing);
        string sentinel = Path.Combine(existing, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        Require(AnalysisCommand.Run(["--database", missing, "--output", existing], output, error) == 1, "existing output rejected");
        Require(File.ReadAllText(sentinel) == "keep" && Directory.GetFiles(existing).Length == 1, "existing files untouched");
        Require(AnalysisCommand.Run(["--database"], output, error) == 2, "missing argument rejected");
        Require(AnalysisCommand.Run(["--unknown"], output, error) == 2, "unknown option rejected");
        Require(AnalysisCommand.Run(["--help"], output, error) == 0, "help does not require a database");
    }

    private static void ExportCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string folder = Path.Combine(Root, "culture");
            ReportWriter.Write(Build(Samples()), folder);
            string[] lines = File.ReadAllLines(Path.Combine(folder, "dataset.csv"));
            int columns = lines[0].Split(',').Length;
            Require(lines.Skip(1).All(line => line.Split(',').Length == columns), "decimal separator does not corrupt CSV columns");
            Require(double.TryParse(lines[1].Split(',')[7], NumberStyles.Float, CultureInfo.InvariantCulture, out _), "invariant numeric data");
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "report.json")));
            string[] featureNames = json.RootElement.GetProperty("policy").GetProperty("featureColumns").EnumerateArray().Select(e => e.GetString()!).ToArray();
            Require(featureNames.Length == 11 && featureNames.All(n => !n.StartsWith("label") && !n.StartsWith("baseline")), "explicit input whitelist excludes targets");
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    private static string NewDatabase(string name, ResourceSample[] samples)
    {
        string path = Path.Combine(Root, name);
        using var connection = Open(path);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TABLE resource_samples(captured_at_utc TEXT PRIMARY KEY,total_physical_bytes INTEGER,available_physical_bytes INTEGER);";
            command.ExecuteNonQuery();
        }
        foreach (ResourceSample sample in samples)
            Insert(connection, sample.CapturedAtUtc.ToString("O"), sample.TotalPhysicalBytes, sample.AvailablePhysicalBytes);
        return path;
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Insert(SqliteConnection connection, string at, object total, object available)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO resource_samples VALUES($at,$total,$available)";
        command.Parameters.AddWithValue("$at", at);
        command.Parameters.AddWithValue("$total", total);
        command.Parameters.AddWithValue("$available", available);
        command.ExecuteNonQuery();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double actual, double expected, double tolerance = 1e-9) =>
        Require(Math.Abs(actual - expected) <= tolerance, $"expected {expected:R}, actual {actual:R}");
}
