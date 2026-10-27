using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopAgent.Features.ResourceMonitoring;
using DesktopAgent.ResourceAnalysis;
using Microsoft.ML;

internal static class FastTreeChecks
{
    public static IEnumerable<(string Name, Action Check)> Tests(string root)
    {
        yield return ("prepared CSV roundtrip and baseline comparison", () =>
        {
            string input = Fixture(root);
            PreparedData data = PreparedDataset.Read(input);
            Require(data.Train.Length > 40 && data.Test.Length > 0, "train and test rows read");
            Require(data.InputSha256.Count == 3, "all parsed inputs fingerprinted");
            Require(MemoryDataset.Evaluate(data.Test) == data.SourceSummary.TestOnly, "identical baseline errors");
        });
        yield return ("training rejects future columns and nonfinite numbers", () =>
        {
            string columns = Fixture(root);
            EditCsv(columns, "train.csv", lines => lines[0] += ",future_value");
            Reject(columns, "열 목록");
            foreach (string number in new[] { "NaN", "Infinity", "1e100" })
            {
                string input = Fixture(root);
                EditCsv(input, "train.csv", lines => Cell(lines, 1, 7, number));
                Reject(input, "숫자");
            }
            string features = Fixture(root);
            EditReport(features, document => document["policy"]!["featureColumns"]![0] = "label_available_gib_5m");
            Reject(features, "입력 11개");
        });
        yield return ("training rejects overlap and duplicate prediction timestamps", () =>
        {
            string overlap = Fixture(root);
            EditCsv(overlap, "test.csv", lines =>
            {
                for (int i = 1; i < lines.Length; i++)
                    foreach (int column in new[] { 2, 3, 4 })
                        Cell(lines, i, column, DateTimeOffset.Parse(lines[i].Split(',')[column],
                            CultureInfo.InvariantCulture).AddMinutes(-15).ToString("O"));
            });
            Reject(overlap, "겹칩니다");
            string duplicate = Fixture(root);
            EditCsv(duplicate, "train.csv", lines => lines[2] = lines[1]);
            Reject(duplicate, "중복");
        });
        yield return ("training rejects malformed labels and changed baseline reports", () =>
        {
            string invalidLabel = Fixture(root);
            EditCsv(invalidLabel, "train.csv", lines => Cell(lines, 1, 5, "20"));
            Reject(invalidLabel, "정답 시각");
            string baseline = Fixture(root);
            EditReport(baseline, document => document["summary"]!["testOnly"]!["existingTrend"]!["regression"]!["maeGiB"] = 99);
            Reject(baseline, "기준 성능");
            string counts = Fixture(root);
            EditCsv(counts, "train.csv", lines => lines[^1] = "");
            Reject(counts, "열 수");
        });
        yield return ("empty or insufficient prepared data cannot train", () =>
        {
            foreach (int count in new[] { 10, 100 })
            {
                string input = Fixture(root, count);
                string output = NewPath(root);
                using var error = new StringWriter();
                Require(AnalysisCommand.Run(["--train", input, "--output", output], TextWriter.Null, error) == 1,
                    "insufficient data rejected");
                Require(!Directory.Exists(output), "invalid input produces no model directory");
            }
        });
        yield return ("FastTree trains saves reloads and ignores future data at inference", () => TrainingIntegration(root));
        yield return ("improvement verdict requires both metrics and both baselines", () =>
        {
            var risk = new RiskScore(10, 0, 0, 10, 0, null, null);
            var baseline = new Evaluation(new(new(10, 2, 3, 0), risk), new(new(10, 1, 2, 0), risk));
            Require(FastTreeExperiment.ImprovesBoth(new(10, .8, 1.5, 0), baseline), "both improve");
            Require(!FastTreeExperiment.ImprovesBoth(new(10, 1.5, 2.5, 0), baseline), "only trend improves");
            Require(!FastTreeExperiment.ImprovesBoth(new(10, .8, 2.1, 0), baseline), "RMSE regression");
            Require(!FastTreeExperiment.ImprovesBoth(new(0, null, null, null), baseline), "no result not success");
            Require(!FastTreeExperiment.ImprovesBoth(new(10, 1, 2, 0), baseline), "ties not improvement");
        });
    }

    private static void TrainingIntegration(string root)
    {
        string input = Fixture(root), output = NewPath(root);
        string[] sources = Directory.GetFiles(input);
        var hashes = sources.ToDictionary(path => path, Hash);
        var savedCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var error = new StringWriter();
            Require(AnalysisCommand.Run(["--train", input, "--output", output], TextWriter.Null, error) == 0,
                "training command succeeds: " + error);
            Require(Directory.GetFiles(output).Length == 4 && File.Exists(Path.Combine(output, "model.zip")),
                "complete model and three reports");
            PreparedData data = PreparedDataset.Read(input);
            var ml = new MLContext(seed: 20261020);
            var model = ml.Model.Load(Path.Combine(output, "model.zip"), out _);
            double[] predictions = FastTreeExperiment.Predict(ml, model, data.Test);
            DatasetRow[] alteredFuture = data.Test.Select(r => r with
            {
                LabelAvailableGiB = r.LabelAvailableGiB + 1, LabelMinimumNext5MinutesGiB = 0,
                ObservedFutureRisk = true, TrendPredictionGiB = 0, LabelUtc = r.LabelUtc.AddHours(1)
            }).ToArray();
            Require(predictions.SequenceEqual(FastTreeExperiment.Predict(ml, model, alteredFuture)),
                "future labels, timestamps and baseline predictions are not inputs");
            Require(predictions.Distinct().Count() > 1, "model produces nonconstant finite predictions");
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "experiment.json")));
            JsonElement json = report.RootElement;
            Require(json.GetProperty("reloadMaximumDifferenceGiB").GetDouble() == 0, "saved model unchanged");
            Require(json.GetProperty("model").GetProperty("regression").GetProperty("count").GetInt32() == data.Test.Length,
                "all held-out rows scored");
            Require(json.GetProperty("model").GetProperty("advanceRisk").GetProperty("recall").ValueKind == JsonValueKind.Null,
                "no-risk data has no measured recall");
            Require(!json.GetProperty("appAdopted").GetBoolean(), "experiment does not enable runtime AI");
            Require(json.GetProperty("modelSha256").GetString() == Hash(Path.Combine(output, "model.zip")), "model hash");
            string[] csv = File.ReadAllLines(Path.Combine(output, "predictions.csv"));
            Require(csv.Length == data.Test.Length + 1 && csv.All(line => line.Split(',').Length == 10),
                "prediction CSV invariant and complete");
            double[] errors = csv.Skip(1).Select(line => double.Parse(line.Split(',')[7], CultureInfo.InvariantCulture)).ToArray();
            Require(Math.Abs(errors.Average(Math.Abs) - json.GetProperty("model").GetProperty("regression")
                .GetProperty("maeGiB").GetDouble()) < 1e-9, "reported MAE matches exported predictions");
            string modelHash = Hash(Path.Combine(output, "model.zip"));
            Require(AnalysisCommand.Run(["--train", input, "--output", output], TextWriter.Null, TextWriter.Null) == 1,
                "existing experiment refused");
            Require(modelHash == Hash(Path.Combine(output, "model.zip")), "saved model not overwritten");
            Require(AnalysisCommand.Run(["--train", input, "--database", "unused.db"], TextWriter.Null, TextWriter.Null) == 2,
                "training cannot accidentally read a live DB");
            Require(sources.All(path => Hash(path) == hashes[path]), "every input file unchanged");
        }
        finally { CultureInfo.CurrentCulture = savedCulture; }
    }

    private static string Fixture(string root, int count = 1000)
    {
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var samples = Enumerable.Range(0, count).Select(i =>
            new ResourceSample(start.AddSeconds(i * 10), 16L * 1024 * 1024 * 1024,
                (long)((8 + 2 * Math.Sin(i / 30d)) * MemoryDataset.GiB))).ToArray();
        string directory = NewPath(root);
        ReportWriter.Write(MemoryDataset.Build(new SampleReadResult(count, 0, 0, samples)), directory);
        return directory;
    }

    private static string NewPath(string root) => Path.Combine(root, "fasttree-" + Guid.NewGuid().ToString("N"));
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void EditCsv(string directory, string file, Action<string[]> edit)
    {
        string path = Path.Combine(directory, file);
        string[] lines = File.ReadAllLines(path);
        edit(lines);
        File.WriteAllLines(path, lines);
    }
    private static void Cell(string[] lines, int row, int column, string value)
    {
        string[] cells = lines[row].Split(',');
        cells[column] = value;
        lines[row] = string.Join(",", cells);
    }
    private static void EditReport(string directory, Action<JsonNode> edit)
    {
        string path = Path.Combine(directory, "report.json");
        JsonNode document = JsonNode.Parse(File.ReadAllText(path))!;
        edit(document);
        File.WriteAllText(path, document.ToJsonString());
    }
    private static void Reject(string directory, string expected)
    {
        try { PreparedDataset.Read(directory); }
        catch (InvalidDataException exception)
        {
            Require(exception.Message.Contains(expected, StringComparison.Ordinal), "expected rejection: " + expected + "; actual: " + exception.Message);
            return;
        }
        throw new InvalidOperationException("Invalid prepared data was accepted.");
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
