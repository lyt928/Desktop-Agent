using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.ML;
using Microsoft.ML.Data;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class CpuModelInput
{
    [VectorType(8)] public float[] Features { get; set; } = Array.Empty<float>();
    public float Label { get; set; }
}
internal sealed class CpuModelOutput { public float Score { get; set; } }
internal sealed record CpuModelScore(int Count, double Mae, double Rmse);
internal sealed record CpuModelMetrics(CpuModelScore Ai, CpuModelScore CurrentValue, CpuModelScore MovingAverage);
internal sealed record CpuModelReport(int Version, string Target, string[] Features, string Sha256, DateTimeOffset TrainedAtUtc,
    DateTimeOffset LastTrainingLabelUtc, int TrainRows, CpuModelMetrics Validation, CpuModelMetrics Holdout);

internal sealed class CpuPredictor : IDisposable
{
    private readonly PredictionEngine<CpuModelInput, CpuModelOutput> engine;
    internal string? ModelId { get; }
    internal CpuPredictor(byte[] bytes, string? modelId = null)
    {
        ModelId = modelId;
        var ml = new MLContext(seed: 20261028);
        using var stream = new MemoryStream(bytes, writable: false);
        var model = ml.Model.Load(stream, out var input);
        if (input.GetColumnOrNull("Features")?.Type is not VectorDataViewType vector || vector.Size != 8 || vector.ItemType != NumberDataViewType.Single ||
            model.GetOutputSchema(input).GetColumnOrNull("Score")?.Type != NumberDataViewType.Single) throw new InvalidDataException("CPU 모델 입출력 구성이 다릅니다.");
        engine = ml.Model.CreatePredictionEngine<CpuModelInput, CpuModelOutput>(model);
    }
    internal double Predict(CpuForecastFeatures features)
    {
        double change = engine.Predict(new() { Features = features.Vector() }).Score;
        if (!double.IsFinite(change)) throw new InvalidDataException("CPU 예측값이 유효하지 않습니다.");
        return Math.Clamp(features.Current + change, 0, 100);
    }
    public void Dispose() => engine.Dispose();
}

internal sealed class CpuModelStore
{
    private readonly string root;
    internal CpuModelStore(string? root = null) => this.root = root ?? MemoryAiModelStore.DefaultRoot;
    internal string ReportPath => Path.Combine(root, "active-cpu-model.json");
    internal CpuPredictor? Load()
    {
        if (!File.Exists(ReportPath)) return null;
        var report = ReadReport(ReportPath);
        return new CpuPredictor(ReadModel(Path.Combine(root, "cpu-" + report.Sha256.ToUpperInvariant() + ".zip"), report.Sha256), report.Sha256);
    }
    internal void Install(string modelPath, string reportPath)
    {
        var report = ReadReport(reportPath);
        byte[] bytes = ReadModel(modelPath, report.Sha256);
        using (var predictor = new CpuPredictor(bytes)) { }
        Directory.CreateDirectory(root);
        Atomic(Path.Combine(root, "cpu-" + report.Sha256.ToUpperInvariant() + ".zip"), bytes);
        Atomic(ReportPath, JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static CpuModelReport ReadReport(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException("CPU 모델 보고서가 너무 큽니다.");
        var r = JsonSerializer.Deserialize<CpuModelReport>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("CPU 모델 보고서가 없습니다.");
        if (r.Version != 1 || r.Target != "next_60s_mean_delta" || r.Features is null || !r.Features.SequenceEqual(CpuForecastFeatures.Columns) ||
            r.Sha256 is null || r.Sha256.Length != 64 || !r.Sha256.All(Uri.IsHexDigit) || r.TrainRows < 60 ||
            !ValidMetrics(r.Validation, 10) || !ValidMetrics(r.Holdout, 20)) throw new InvalidDataException("CPU 모델 학습 정보를 확인할 수 없습니다.");
        return r;
    }
    private static bool ValidMetrics(CpuModelMetrics? m, int min) => m is not null &&
        new[] { m.Ai, m.CurrentValue, m.MovingAverage }.All(s => s is not null && s.Count >= min && double.IsFinite(s.Mae) && s.Mae >= 0 && double.IsFinite(s.Rmse) && s.Rmse >= 0);
    private static byte[] ReadModel(string path, string hash)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("CPU 모델 파일이 너무 큽니다.");
        byte[] bytes = File.ReadAllBytes(path);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("CPU 모델 파일이 변경됐습니다.");
        return bytes;
    }
    private static void Atomic(string path, byte[] bytes)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
