using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopAgent.Character;

public enum TagPlay { Loop, Once, Hold }
public enum TagDirection { Forward, Reverse, PingPong, PingPongReverse }

/// <summary>One Aseprite tag. Play mode comes from the tag's user data (docs/features/duck-motion.md §3).</summary>
public sealed record SpriteTag(string Name, int From, int To, TagDirection Direction, TagPlay Play, string Next, int Repeat);

/// <summary>
/// duck.json (Aseprite --format json-array --list-tags) read and checked without touching images,
/// so a broken file is reported instead of stopping the app.
/// </summary>
public sealed class SpriteSheetData
{
    public const int Size = 48;
    public const string Idle = "idle";
    private const int MaxFrames = 512;

    public required int[] Durations { get; init; }
    public required Int32Rect[] Rects { get; init; }
    public required IReadOnlyDictionary<string, SpriteTag> Tags { get; init; }
    public required int SheetWidth { get; init; }
    public required int SheetHeight { get; init; }
    /// <summary>Tags that were skipped or look off (bad user data, once longer than 1.2 s).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool Has(string tag) => Tags.ContainsKey(tag);

    /// <summary>Rule 8: a tag that is not drawn yet plays as idle.</summary>
    public SpriteTag Resolve(string tag) => Tags.TryGetValue(tag, out var found) ? found : Tags[Idle];

    /// <summary>Throws <see cref="InvalidDataException"/> for files the app cannot use at all.</summary>
    public static SpriteSheetData Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (!root.TryGetProperty("frames", out var framesElement) || framesElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("frames 배열이 없음 (json-array 형식 필요)");
        var meta = Get(root, "meta");
        var size = Get(meta, "size");
        int sheetWidth = Int(size, "w"), sheetHeight = Int(size, "h");
        if (sheetWidth <= 0 || sheetHeight <= 0 || sheetWidth > 16384 || sheetHeight > 16384)
            throw new InvalidDataException("시트 크기 범위 오류");

        int count = framesElement.GetArrayLength();
        if (count == 0 || count > MaxFrames) throw new InvalidDataException($"프레임 수는 1~{MaxFrames}");
        var durations = new int[count];
        var rects = new Int32Rect[count];
        int index = 0;
        foreach (var frame in framesElement.EnumerateArray())
        {
            var rect = Get(frame, "frame");
            var r = new Int32Rect(Int(rect, "x"), Int(rect, "y"), Int(rect, "w"), Int(rect, "h"));
            if (r.Width != Size || r.Height != Size) throw new InvalidDataException($"프레임 {index}: {Size}×{Size}이 아님");
            if (r.X < 0 || r.Y < 0 || r.X + r.Width > sheetWidth || r.Y + r.Height > sheetHeight)
                throw new InvalidDataException($"프레임 {index}: 시트 밖");
            if (frame.TryGetProperty("rotated", out var rotated) && rotated.ValueKind == JsonValueKind.True)
                throw new InvalidDataException("회전된 프레임은 지원하지 않음");
            int duration = Int(frame, "duration");
            if (duration < 10 || duration > 10000) throw new InvalidDataException($"프레임 {index}: 길이 10~10000ms");
            durations[index] = duration;
            rects[index++] = r;
        }

        var tags = new Dictionary<string, SpriteTag>(StringComparer.Ordinal);
        var warnings = new List<string>();
        if (meta.TryGetProperty("frameTags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
            foreach (var tag in tagArray.EnumerateArray())
            {
                string name = tag.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "";
                if (name.Length == 0 || tags.ContainsKey(name)) { warnings.Add($"태그 이름 없음·중복: '{name}'"); continue; }
                int from = Int(tag, "from"), to = Int(tag, "to");
                if (from < 0 || to < from || to >= count) { warnings.Add($"{name}: 프레임 구간 오류"); continue; }
                var direction = (tag.TryGetProperty("direction", out var d) ? d.GetString() : "forward") switch
                {
                    "forward" => TagDirection.Forward,
                    "reverse" => TagDirection.Reverse,
                    "pingpong" => TagDirection.PingPong,
                    "pingpong_reverse" => TagDirection.PingPongReverse,
                    _ => (TagDirection?)null
                };
                if (direction is null) { warnings.Add($"{name}: 재생 방향 오류"); continue; }
                int repeat = 1;
                if (tag.TryGetProperty("repeat", out var rep))
                {
                    // Aseprite writes repeat as a string ("3"); 0 / absent = no limit.
                    string text = rep.ValueKind == JsonValueKind.String ? rep.GetString()! : rep.GetRawText();
                    if (!int.TryParse(text, out repeat) || repeat < 0 || repeat > 100) { warnings.Add($"{name}: repeat 오류"); continue; }
                    if (repeat == 0) repeat = 1;
                }
                string data = tag.TryGetProperty("data", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()! : "";
                if (!TryParsePlay(data, out var play, out var next)) { warnings.Add($"{name}: 사용자 데이터 '{data}' 해석 불가"); continue; }
                var parsed = new SpriteTag(name, from, to, direction.Value, play, next, repeat);
                tags[name] = parsed;
                // Rule 2: a one-off reaction stays within 1.2 s. Reported, never cut.
                if (play != TagPlay.Loop && Animator.Length(parsed, durations) > 1200) warnings.Add($"{name}: 1.2초 초과");
            }
        if (!tags.TryGetValue(Idle, out var idle)) throw new InvalidDataException("idle 태그 없음");
        if (idle.Play == TagPlay.Once) throw new InvalidDataException("idle은 loop 또는 hold여야 함");
        foreach (var tag in tags.Values.Where(t => t.Play == TagPlay.Once && t.Next != Idle && !tags.ContainsKey(t.Next)))
            warnings.Add($"{tag.Name}: next={tag.Next} 없음 → idle");
        return new SpriteSheetData
        {
            Durations = durations, Rects = rects, Tags = tags,
            SheetWidth = sheetWidth, SheetHeight = sheetHeight, Warnings = warnings
        };
    }

    /// <summary>User data grammar: empty → once;next=idle · loop · hold · once[;next=tag].</summary>
    public static bool TryParsePlay(string data, out TagPlay play, out string next)
    {
        play = TagPlay.Once; next = Idle;
        var parts = data.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return true;
        switch (parts[0])
        {
            case "loop" when parts.Length == 1: play = TagPlay.Loop; return true;
            case "hold" when parts.Length == 1: play = TagPlay.Hold; return true;
            case "once" when parts.Length == 1: return true;
            case "once" when parts.Length == 2 && parts[1].StartsWith("next=", StringComparison.Ordinal):
                next = parts[1]["next=".Length..].Trim();
                return next.Length > 0;
            default: return false;
        }
    }

    private static JsonElement Get(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value : throw new InvalidDataException($"{name} 항목 없음");

    private static int Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetInt32(out int number)
            ? number : throw new InvalidDataException($"{name} 숫자 없음");
}

/// <summary>Loaded sheet: checked data plus frozen 48×48 frame images.</summary>
public sealed class SpriteSheet
{
    public SpriteSheetData Data { get; }
    public IReadOnlyList<BitmapSource> Frames { get; }
    public string Status { get; }

    private SpriteSheet(SpriteSheetData data, BitmapSource[] frames, string status) => (Data, Frames, Status) = (data, frames, status);

    public BitmapSource FirstFrame(string tag) => Frames[Animator.FirstFrame(Data.Resolve(tag))];

    /// <summary>
    /// Horizontal centre of the feet in art pixels (0–48, duck facing left as drawn): the middle of the lowest opaque
    /// row of the first <c>idle</c> frame. The tool bar under the duck lines up with it (§12). 24 if the row is empty.
    /// </summary>
    public double FeetCenterX
    {
        get
        {
            var frame = FirstFrame(SpriteSheetData.Idle);
            var pixels = new byte[SpriteSheetData.Size * SpriteSheetData.Size * 4];
            frame.CopyPixels(pixels, SpriteSheetData.Size * 4, 0);
            for (int y = SpriteSheetData.Size - 1; y >= 0; y--)
            {
                int left = -1, right = -1;
                for (int x = 0; x < SpriteSheetData.Size; x++)
                    if (pixels[(y * SpriteSheetData.Size + x) * 4 + 3] > 0) { if (left < 0) left = x; right = x; }
                if (left >= 0) return (left + right + 1) / 2.0;
            }
            return SpriteSheetData.Size / 2.0;
        }
    }

    /// <summary>Decodes off the UI thread. Never throws for a bad file: returns null and a status line.</summary>
    public static Task<(SpriteSheet? Sheet, string Status)> LoadAsync(string directory) => Task.Run(() => Load(directory));

    private static (SpriteSheet?, string) Load(string directory)
    {
        try
        {
            var jsonPath = Path.Combine(directory, "duck.json");
            var imagePath = Path.Combine(directory, "duck.png");
            if (!File.Exists(jsonPath) || !File.Exists(imagePath)) return (null, "오리 도형 · 시트 없음");
            if (new FileInfo(jsonPath).Length > 512 * 1024 || new FileInfo(imagePath).Length > 8 * 1024 * 1024)
                throw new InvalidDataException("파일 크기 초과");
            var data = SpriteSheetData.Parse(File.ReadAllText(jsonPath));
            using var stream = File.OpenRead(imagePath);
            var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            if (decoded.PixelWidth != data.SheetWidth || decoded.PixelHeight != data.SheetHeight)
                throw new InvalidDataException("PNG 크기가 JSON과 다름");
            var sheet = new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
            sheet.Freeze();
            var frames = data.Rects.Select(rect =>
            {
                var frame = new CroppedBitmap(sheet, rect);
                frame.Freeze();
                return (BitmapSource)frame;
            }).ToArray();
            string status = data.Warnings.Count == 0 ? $"픽셀 오리 · 태그 {data.Tags.Count}개"
                : $"픽셀 오리 · 확인 필요: {string.Join(", ", data.Warnings)}";
            return (new SpriteSheet(data, frames, status), status);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
                                   NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            return (null, $"오리 도형 · 시트 오류: {ex.Message}");
        }
    }
}
