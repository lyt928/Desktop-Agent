using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopAgent.Character;

public sealed class CharacterManifest
{
    public int Version { get; set; } = 1;
    public double BaseWidthDip { get; set; } = 96;
    public double BaseHeightDip { get; set; } = 96;
    public double Scale { get; set; } = 1.0;
    public string Source { get; set; } = "";
    public string Usage { get; set; } = "";
    public Dictionary<string, CharacterFrame[]> Animations { get; set; } = new();
}

public sealed class CharacterFrame
{
    public string File { get; set; } = "";
    public int DurationMs { get; set; } = 200;
}

public sealed record LoadedCharacterFrame(BitmapSource Image, int DurationMs);

public sealed record CharacterAssetResult(CharacterManifest Manifest, BitmapSource? Idle, string Status)
{
    public IReadOnlyDictionary<string, LoadedCharacterFrame[]> Animations { get; init; } =
        new Dictionary<string, LoadedCharacterFrame[]>();
}

public static class CharacterAssets
{
    // Decode off the UI thread; frozen frames can be reused without per-tick IO.
    public static Task<CharacterAssetResult> LoadAsync(string directory) => Task.Run(() => Load(directory));

    private static CharacterAssetResult Load(string directory)
    {
        var manifest = new CharacterManifest();
        try
        {
            var path = Path.Combine(directory, "character.json");
            if (!File.Exists(path)) return new(manifest, null, "오리 도형 · 에셋 설정 없음");
            if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("설정 파일 크기 초과");
            var candidate = JsonSerializer.Deserialize<CharacterManifest>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (candidate is null || candidate.Version != 1 ||
                !ValidSize(candidate.BaseWidthDip) || !ValidSize(candidate.BaseHeightDip) ||
                !double.IsFinite(candidate.Scale) || candidate.Scale < 0.3 || candidate.Scale > 1.5)
                throw new InvalidDataException("지원하지 않는 버전 또는 크기 설정");
            manifest = candidate;
            if (manifest.Animations is null || manifest.Animations.Count == 0)
                return new(manifest, null, "오리 도형 · 독립 투명 원본 대기");
            if (string.IsNullOrWhiteSpace(manifest.Source) || string.IsNullOrWhiteSpace(manifest.Usage))
                throw new InvalidDataException("에셋 출처·사용 범위 누락");
            if (!manifest.Animations.TryGetValue("idle", out var idle) || idle is null || idle.Length == 0)
                throw new InvalidDataException("idle 프레임 누락");
            if (manifest.Animations.Count > 16 || manifest.Animations.Values.Any(frames => frames is null || frames.Length == 0 || frames.Length > 64))
                throw new InvalidDataException("동작/프레임 개수 범위 초과");
            BitmapSource? first = null;
            var decoded = new Dictionary<CharacterFrame, LoadedCharacterFrame>();
            long decodedBytes = 0;
            int width = 0, height = 0;
            foreach (var frame in manifest.Animations.Values.SelectMany(frames => frames))
            {
                if (frame is null || frame.DurationMs < 50 || frame.DurationMs > 10000 ||
                    string.IsNullOrWhiteSpace(frame.File) || frame.File.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
                    !string.Equals(Path.GetExtension(frame.File), ".png", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("PNG 파일명 또는 프레임 시간 오류");
                var framePath = Path.Combine(directory, frame.File);
                var info = new FileInfo(framePath);
                if (!info.Exists || info.Length > 4 * 1024 * 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("프레임 누락·크기 초과·링크 파일");
                using var stream = File.OpenRead(framePath);
                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var bitmap = decoder.Frames[0];
                if (bitmap.PixelWidth > 512 || bitmap.PixelHeight > 512)
                    throw new InvalidDataException("프레임은 최대 512×512 픽셀");
                if (width != 0 && (width != bitmap.PixelWidth || height != bitmap.PixelHeight))
                    throw new InvalidDataException("프레임 캔버스 크기 불일치");
                width = bitmap.PixelWidth;
                height = bitmap.PixelHeight;
                decodedBytes += (long)width * height * 4;
                if (decodedBytes > 32 * 1024 * 1024)
                    throw new InvalidDataException("전체 프레임 메모리 범위 초과");
                var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[width * height * 4];
                converted.CopyPixels(pixels, width * 4, 0);
                bool transparent = false, visible = false;
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    transparent |= pixels[i] == 0;
                    visible |= pixels[i] > 0;
                }
                if (!transparent || !visible) throw new InvalidDataException("투명 배경과 보이는 캐릭터가 모두 필요");
                converted.Freeze();
                decoded[frame] = new(converted, frame.DurationMs);
                if (ReferenceEquals(frame, idle[0])) first = converted;
            }
            return new(manifest, first, "투명 PNG · 로컬 동작 프레임")
            {
                Animations = manifest.Animations.ToDictionary(pair => pair.Key,
                    pair => pair.Value.Select(frame => decoded[frame]).ToArray())
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                                   NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            return new(manifest, null, $"오리 도형 · 에셋 오류: {ex.Message}");
        }
    }

    private static bool ValidSize(double value) => double.IsFinite(value) && value >= 32 && value <= 512;
}
