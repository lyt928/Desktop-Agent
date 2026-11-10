using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;

namespace DesktopAgent.Features.Intake;

// Local "is there something to register" model: EmbeddingGemma q8 ONNX + logistic head from
// Desktop-Agent-Recommender export/workitem-v1. No WPF dependency so tools can link this file.
// Files live under %LOCALAPPDATA%/DesktopAgent/models/<bundle>/ and are never part of the repository.
internal sealed class WorkItemModel : IDisposable
{
    internal const string Label = "workitem.create";
    private readonly InferenceSession session;
    private readonly GemmaTokenizer tokenizer;
    private readonly float[] weights;
    private readonly double bias;
    private readonly string prompt;
    private readonly string template;
    private readonly string outputName;

    public int MaxTokens { get; }
    // Uncalibrated experimental value from the bundle; not a probability claim.
    public double Threshold { get; }
    public string Version { get; }

    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "models", "workitem-v1");

    internal static bool Exists(string directory) => File.Exists(Path.Combine(directory, "manifest.json"));

    private WorkItemModel(InferenceSession session, GemmaTokenizer tokenizer, float[] weights, double bias,
        string prompt, string template, string outputName, int maxTokens, double threshold, string version)
    {
        this.session = session; this.tokenizer = tokenizer; this.weights = weights; this.bias = bias;
        this.prompt = prompt; this.template = template; this.outputName = outputName;
        MaxTokens = maxTokens; Threshold = threshold; Version = version;
    }

    internal static WorkItemModel Load(string directory, int? intraOpThreads = null)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        var root = manifest.RootElement;
        if (root.GetProperty("label").GetString() != Label) throw new InvalidDataException("Unexpected model label");
        var onnx = root.GetProperty("onnx_model");
        var tok = root.GetProperty("tokenizer");
        var input = root.GetProperty("input");
        string template = input.GetProperty("template").GetString()!;
        if (!template.Contains("{content}", StringComparison.Ordinal)) throw new InvalidDataException("Template has no content slot");
        if (tok.GetProperty("kind").GetString() != "sentencepiece") throw new InvalidDataException("Unsupported tokenizer kind");

        using var head = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, root.GetProperty("head").GetProperty("file").GetString()!)));
        float[] weights = head.RootElement.GetProperty("weights").EnumerateArray().Select(x => x.GetSingle()).ToArray();
        double bias = head.RootElement.GetProperty("bias").GetDouble();
        if (weights.Length != onnx.GetProperty("embedding_dim").GetInt32()) throw new InvalidDataException("Head size mismatch");

        var tokenizer = GemmaTokenizer.Load(Path.Combine(directory, tok.GetProperty("file").GetString()!),
            Path.Combine(directory, tok.GetProperty("added_tokens").GetString()!),
            tok.GetProperty("bos_id").GetInt32(), tok.GetProperty("eos_id").GetInt32());
        var options = new SessionOptions();
        // Recommendation runs in the background; leave cores for the UI and other apps.
        options.IntraOpNumThreads = intraOpThreads ?? Math.Max(1, Environment.ProcessorCount / 2);
        var session = new InferenceSession(Path.Combine(directory, onnx.GetProperty("file").GetString()!), options);
        return new WorkItemModel(session, tokenizer, weights, bias, input.GetProperty("prompt").GetString()!, template,
            onnx.GetProperty("output").GetString()!, tok.GetProperty("max_tokens").GetInt32(),
            root.GetProperty("threshold").GetDouble(),
            $"{root.GetProperty("bundle").GetString()}@{onnx.GetProperty("revision").GetString()![..7]}");
    }

    // Same text the head was trained on: prompt + "자료 내용: {content}".
    internal int[] Tokenize(string content) => tokenizer.Encode(prompt + template.Replace("{content}", content, StringComparison.Ordinal));
    // Already formatted text (parity checks only).
    internal int[] TokenizeRaw(string text) => tokenizer.Encode(text);

    internal float[] Embed(int[] tokenIds)
    {
        if (tokenIds.Length > MaxTokens) throw new ArgumentException("Input exceeds the model token limit");
        long[] ids = Array.ConvertAll(tokenIds, x => (long)x);
        long[] mask = new long[ids.Length];
        Array.Fill(mask, 1L);
        long[] shape = { 1, ids.Length };
        using var idValue = OrtValue.CreateTensorValueFromMemory(ids, shape);
        using var maskValue = OrtValue.CreateTensorValueFromMemory(mask, shape);
        using var run = new RunOptions();
        using var outputs = session.Run(run, new[] { "input_ids", "attention_mask" }, new[] { idValue, maskValue }, new[] { outputName });
        float[] vector = outputs[0].GetTensorDataAsSpan<float>().ToArray();
        double norm = Math.Sqrt(vector.Sum(x => (double)x * x));
        if (norm <= 0 || double.IsNaN(norm)) throw new InvalidDataException("Invalid embedding");
        for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
        return vector;
    }

    internal double Score(float[] embedding)
    {
        double z = bias;
        for (int i = 0; i < weights.Length; i++) z += weights[i] * (double)embedding[i];
        return 1.0 / (1.0 + Math.Exp(-z));
    }

    public void Dispose() => session.Dispose();
}

// Mirrors the HF tokenizer of onnx-community/embeddinggemma-300m-ONNX: added tokens (HTML tags, newline/tab runs,
// control tokens) are split out first by leftmost-longest literal match, the rest goes through SentencePiece,
// then <bos> ... <eos>. Checked against Python token IDs with tools/RecommenderParity.
internal sealed class GemmaTokenizer
{
    private readonly SentencePieceTokenizer pieces;
    private readonly Dictionary<char, (string Text, int Id)[]> added;
    private readonly int bos, eos;

    private GemmaTokenizer(SentencePieceTokenizer pieces, Dictionary<char, (string, int)[]> added, int bos, int eos)
    { this.pieces = pieces; this.added = added; this.bos = bos; this.eos = eos; }

    internal static GemmaTokenizer Load(string modelPath, string addedTokensPath, int bos, int eos)
    {
        SentencePieceTokenizer pieces;
        using (var stream = File.OpenRead(modelPath))
            pieces = SentencePieceTokenizer.Create(stream, addBeginningOfSentence: false, addEndOfSentence: false);
        var map = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(addedTokensPath))
            ?? throw new InvalidDataException("Missing added tokens");
        var added = map.Where(x => x.Key.Length > 0).GroupBy(x => x.Key[0])
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Key.Length).Select(x => (x.Key, x.Value)).ToArray());
        return new GemmaTokenizer(pieces, added, bos, eos);
    }

    internal int[] Encode(string text)
    {
        var ids = new List<int>(text.Length / 2 + 2) { bos };
        int start = 0, i = 0;
        while (i < text.Length)
        {
            int matched = 0, matchedId = 0;
            if (added.TryGetValue(text[i], out var candidates))
                foreach (var (token, id) in candidates)
                    if (token.Length <= text.Length - i && string.CompareOrdinal(text, i, token, 0, token.Length) == 0)
                    { matched = token.Length; matchedId = id; break; }
            if (matched == 0) { i++; continue; }
            AddPieces(ids, text, start, i);
            ids.Add(matchedId);
            i += matched;
            start = i;
        }
        AddPieces(ids, text, start, text.Length);
        ids.Add(eos);
        return ids.ToArray();
    }

    private void AddPieces(List<int> ids, string text, int start, int end)
    {
        if (end > start)
            ids.AddRange(pieces.EncodeToIds(text.Substring(start, end - start), considerPreTokenization: false, considerNormalization: true));
    }
}
