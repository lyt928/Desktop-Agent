using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DesktopAgent.Features.Intake;

// Usage: RecommenderParity <reference.jsonl> [data-dir] [bundle-dir]
// reference rows: {id, token_ids, embedding?, score?} (content looked up in data-dir/*.jsonl) or {text, token_ids}.
// Prints counts and worst differences only; content is never printed.
if (args.Length < 1) { Console.Error.WriteLine("reference.jsonl [data-dir] [bundle-dir]"); return 2; }
string dataDir = args.Length > 1 ? args[1] : "";
string bundle = args.Length > 2 ? args[2] : WorkItemModel.DefaultDirectory;
var contents = new Dictionary<string, string>();
if (Directory.Exists(dataDir))
    foreach (var file in new[] { "train.jsonl", "validation.jsonl" }.Select(f => Path.Combine(dataDir, f)).Where(File.Exists))
        foreach (var line in File.ReadLines(file).Where(l => l.Trim().Length > 0))
        {
            var row = JsonDocument.Parse(line).RootElement;
            contents[row.GetProperty("id").GetString()!] = row.GetProperty("content").GetString()!;
        }

using var model = WorkItemModel.Load(bundle);
int rows = 0, tokenMismatch = 0, decisionMismatch = 0, embedded = 0;
double minCos = 1, maxAbs = 0, maxScoreDiff = 0;
var mismatchIds = new List<string>();
foreach (var line in File.ReadLines(args[0]).Where(l => l.Trim().Length > 0))
{
    var row = JsonDocument.Parse(line).RootElement;
    string id = row.GetProperty("id").GetString()!;
    int[] expected = row.GetProperty("token_ids").EnumerateArray().Select(x => x.GetInt32()).ToArray();
    int[] got = row.TryGetProperty("text", out var text)
        ? Tokenize(model, text.GetString()!)
        : model.Tokenize(contents.TryGetValue(id, out var c) ? c : throw new InvalidDataException("No content for " + id));
    rows++;
    if (!got.SequenceEqual(expected)) { tokenMismatch++; mismatchIds.Add(id); continue; }
    if (!row.TryGetProperty("embedding", out var embedding)) continue;
    float[] reference = embedding.EnumerateArray().Select(x => x.GetSingle()).ToArray();
    float[] vector = model.Embed(got);
    double dot = 0, abs = 0;
    for (int i = 0; i < vector.Length; i++) { dot += vector[i] * (double)reference[i]; abs = Math.Max(abs, Math.Abs(vector[i] - reference[i])); }
    double score = model.Score(vector), expectedScore = row.GetProperty("score").GetDouble();
    embedded++;
    minCos = Math.Min(minCos, dot); maxAbs = Math.Max(maxAbs, abs);
    maxScoreDiff = Math.Max(maxScoreDiff, Math.Abs(score - expectedScore));
    if ((score >= model.Threshold) != (expectedScore >= model.Threshold)) decisionMismatch++;
}
Console.WriteLine($"model {model.Version}");
Console.WriteLine($"tokens: {rows - tokenMismatch}/{rows} match" + (mismatchIds.Count > 0 ? " · mismatch: " + string.Join(", ", mismatchIds) : ""));
if (embedded > 0)
    Console.WriteLine($"embedding: {embedded} rows · min cosine {minCos:F7} · max abs diff {maxAbs:E2}\n" +
        $"score: max abs diff {maxScoreDiff:E2} · threshold {model.Threshold} decision mismatch {decisionMismatch}");
return tokenMismatch == 0 && decisionMismatch == 0 ? 0 : 1;

// Raw text rows already contain prompt and template; bypass Tokenize's wrapping.
static int[] Tokenize(WorkItemModel model, string fullText) => model.TokenizeRaw(fullText);
