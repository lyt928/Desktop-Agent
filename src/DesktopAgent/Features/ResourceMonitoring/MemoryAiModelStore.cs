using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML;
using Microsoft.ML.Data;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed record MemoryAiSettings(int FormatVersion, bool Enabled, string? ModelSha256, DateTimeOffset? TrainedAtUtc);

internal sealed class MemoryAiInput
{
    [VectorType(11)]
    public float[] Features { get; set; } = [];
    public float Label { get; set; }
}

internal sealed class MemoryAiOutput
{
    public float Score { get; set; }
}

internal sealed class MemoryAiPredictor : IDisposable
{
    private readonly PredictionEngine<MemoryAiInput, MemoryAiOutput> engine;

    internal MemoryAiPredictor(byte[] model)
    {
        var ml = new MLContext(seed: 20261020);
        using var stream = new MemoryStream(model, writable: false);
        ITransformer transformer = ml.Model.Load(stream, out DataViewSchema input);
        DataViewSchema.Column? features = input.GetColumnOrNull("Features");
        DataViewSchema.Column? score = transformer.GetOutputSchema(input).GetColumnOrNull("Score");
        if (features?.Type is not VectorDataViewType vector || vector.Size != MemoryFeatures.Columns.Length ||
            vector.ItemType != NumberDataViewType.Single || score?.Type != NumberDataViewType.Single)
            throw new InvalidDataException("이 앱에서 사용할 수 있는 메모리 예측 모델이 아닙니다.");
        engine = ml.Model.CreatePredictionEngine<MemoryAiInput, MemoryAiOutput>(transformer);
    }

    internal double PredictChange(MemoryFeatures features)
    {
        float[] vector = features.ToVector();
        if (vector.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("메모리 예측 입력값이 유효하지 않습니다.");
        double score = engine.Predict(new MemoryAiInput { Features = vector }).Score;
        if (!double.IsFinite(score)) throw new InvalidDataException("AI가 유효한 예측값을 반환하지 않았습니다.");
        return score;
    }

    public void Dispose() => engine.Dispose();
}

internal sealed class MemoryAiModelStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int MaximumModelBytes = 32 * 1024 * 1024;
    private const int MaximumReportBytes = 4 * 1024 * 1024;
    private readonly string root;
    internal string SettingsPath => Path.Combine(root, "active-memory-model.json");
    internal static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "ResourceModels");

    public MemoryAiModelStore(string? root = null) => this.root = Path.GetFullPath(root ?? DefaultRoot);

    internal MemoryAiSettings ReadSettings()
    {
        if (!File.Exists(SettingsPath)) return new MemoryAiSettings(1, false, null, null);
        MemoryAiSettings value = JsonSerializer.Deserialize<MemoryAiSettings>(ReadLimited(SettingsPath, MaximumReportBytes))
            ?? throw new InvalidDataException("AI 모델 설정을 읽을 수 없습니다.");
        if (value.FormatVersion != 1 || (value.ModelSha256 is not null && !IsHash(value.ModelSha256)) ||
            (value.Enabled && value.ModelSha256 is null))
            throw new InvalidDataException("AI 모델 설정이 올바르지 않습니다.");
        return value;
    }

    internal MemoryAiPredictor Load(MemoryAiSettings settings)
    {
        if (settings.ModelSha256 is null || !IsHash(settings.ModelSha256))
            throw new InvalidDataException("AI 모델을 먼저 불러와 주세요.");
        byte[] model = ReadLimited(ModelPath(settings.ModelSha256), MaximumModelBytes);
        RequireHash(model, settings.ModelSha256);
        return new MemoryAiPredictor(model);
    }

    public Task SetEnabledAsync(bool enabled, CancellationToken stop = default) => Task.Run(() =>
    {
        MemoryAiSettings settings;
        try { settings = ReadSettings(); }
        catch (Exception exception) when (!enabled &&
            exception is (IOException or UnauthorizedAccessException or JsonException or InvalidDataException))
        {
            settings = new MemoryAiSettings(1, false, null, null);
        }
        if (enabled)
        {
            using MemoryAiPredictor predictor = Load(settings);
        }
        stop.ThrowIfCancellationRequested();
        WriteSettings(settings with { Enabled = enabled });
    }, stop);

    public Task<MemoryAiSettings> ImportAsync(string sourceModelPath, CancellationToken stop = default) => Task.Run(() =>
    {
        string source = Path.GetFullPath(sourceModelPath);
        if (!string.Equals(Path.GetFileName(source), "change-model.zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("변화량 학습 결과의 change-model.zip을 선택해 주세요.");
        string sourceDirectory = Path.GetDirectoryName(source)!;
        byte[] model = ReadLimited(source, MaximumModelBytes);
        using JsonDocument report = JsonDocument.Parse(ReadLimited(Path.Combine(sourceDirectory, "chronological.json"), MaximumReportBytes));
        JsonElement metadata = report.RootElement;
        if (metadata.GetProperty("formatVersion").GetInt32() != 1 ||
            !metadata.GetProperty("savedModels").EnumerateArray().Any(item =>
                item.GetProperty("target").GetString() == "Change" &&
                item.GetProperty("fileName").GetString() == "change-model.zip"))
            throw new InvalidDataException("변화량 모델의 학습 정보를 확인할 수 없습니다.");
        string expectedHash = metadata.GetProperty("artifactSha256").GetProperty("change-model.zip").GetString()!;
        RequireHash(model, expectedHash);
        byte[] selectionBytes = ReadLimited(Path.Combine(sourceDirectory, "selection.json"), MaximumReportBytes);
        RequireHash(selectionBytes, metadata.GetProperty("artifactSha256").GetProperty("selection.json").GetString()!);
        using JsonDocument selection = JsonDocument.Parse(selectionBytes);
        if (!selection.RootElement.GetProperty("featureColumns").EnumerateArray().Select(item => item.GetString())
            .SequenceEqual(MemoryFeatures.Columns))
            throw new InvalidDataException("학습 모델의 입력 항목이 앱과 다릅니다.");
        // Validate ML.NET deserialization and the input/output schema before replacing settings.
        using (var predictor = new MemoryAiPredictor(model)) { }
        var installed = new MemoryAiSettings(1, true, expectedHash.ToUpperInvariant(),
            metadata.GetProperty("generatedAtUtc").GetDateTimeOffset());
        stop.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        string destination = ModelPath(installed.ModelSha256!);
        if (File.Exists(destination)) RequireHash(ReadLimited(destination, MaximumModelBytes), installed.ModelSha256!);
        else WriteAtomic(destination, model);
        // Commit the pointer last; an interrupted copy cannot activate a partial model.
        WriteSettings(installed);
        return installed;
    }, stop);

    private string ModelPath(string hash) => Path.Combine(root, "memory-change-" + hash.ToUpperInvariant() + ".zip");
    private void WriteSettings(MemoryAiSettings value) => WriteAtomic(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions));
    private static byte[] ReadLimited(string path, int maximum)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length <= 0 || input.Length > maximum) throw new InvalidDataException("모델 또는 보고서 파일 크기가 올바르지 않습니다.");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }
    private static bool IsHash(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);
    private static void RequireHash(byte[] bytes, string expected)
    {
        if (expected is null || !IsHash(expected) ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("모델 또는 학습 보고서가 변경되어 불러올 수 없습니다.");
    }
    private static void WriteAtomic(string path, byte[] contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(contents);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
