using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DesktopAgent.Features.Intake;

// One recognised line with its box in image pixels.
internal sealed record OcrLineBox(string Text, double X, double Y, double Width, double Height);

// Reads text from an image file with the built-in Windows OCR (Korean recognizer). Local only: no network,
// no saving. Ready = text found, NoText = OCR ran and found nothing, everything else is a failure to read
// (RecognizerMissing, LimitExceeded, InvalidContent for an image that cannot be opened, Failed).
internal sealed class ImageTextExtractor : IContentExtractor
{
    internal const long MaxBytes = 50L * 1024 * 1024;
    internal const string Language = "ko";

    internal static bool Supports(IntakeAsset asset) => asset.Kind == AssetKind.Image &&
        Path.GetExtension(asset.Path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".heic";

    internal static bool RecognizerInstalled()
    {
        try { return OcrEngine.IsLanguageSupported(new Windows.Globalization.Language(Language)); }
        catch (Exception) { return false; }
    }

    public Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop) =>
        Task.Run(async () =>
        {
            stop.ThrowIfCancellationRequested();
            ExtractedContent Empty(ExtractionStatus state, string version = "") => new(asset.Id, version, state, Array.Empty<ContentSegment>());
            if (!Supports(asset)) return Empty(ExtractionStatus.Unavailable);
            if (!RecognizerInstalled()) return Empty(ExtractionStatus.RecognizerMissing);
            byte[] bytes;
            try
            {
                var info = new FileInfo(asset.Path);
                if (info.Length > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                bytes = await File.ReadAllBytesAsync(asset.Path, stop);
                if (bytes.LongLength > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                return Empty(ExtractionStatus.Failed);
            }
            string version = Convert.ToHexString(SHA256.HashData(bytes));

            SoftwareBitmap bitmap;
            try { bitmap = await DecodeAsync(bytes, stop); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return Empty(ExtractionStatus.InvalidContent, version); }

            using (bitmap)
            {
                IReadOnlyList<OcrLineBox> lines;
                try
                {
                    var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(Language));
                    if (engine is null) return Empty(ExtractionStatus.RecognizerMissing, version);
                    var result = await engine.RecognizeAsync(bitmap).AsTask(stop);
                    lines = result.Lines.Select(ToBox).ToList();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { return Empty(ExtractionStatus.Failed, version); }
                return FromLines(asset.Id, version, lines);
            }
        }, stop);

    // Only a successful recognition can say "no text". Lines are put in reading order first.
    internal static ExtractedContent FromLines(Guid assetId, string version, IReadOnlyList<OcrLineBox> lines)
    {
        string text = string.Join("\n", Order(lines)).Trim();
        return text.Length == 0
            ? new ExtractedContent(assetId, version, ExtractionStatus.NoText, Array.Empty<ContentSegment>())
            : new ExtractedContent(assetId, version, ExtractionStatus.Ready, new[] { new ContentSegment(text) });
    }

    // Top to bottom; lines whose boxes share most of their height form one row, read left to right.
    internal static IReadOnlyList<string> Order(IReadOnlyList<OcrLineBox> lines)
    {
        var rows = new List<List<OcrLineBox>>();
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).OrderBy(l => l.Y + l.Height / 2))
        {
            var row = rows.LastOrDefault();
            if (row is not null && SameRow(row, line)) row.Add(line);
            else rows.Add(new List<OcrLineBox> { line });
        }
        return rows.Select(row => FixDigits(string.Join(" ", row.OrderBy(l => l.X).Select(l => l.Text.Trim())))).ToList();

        static bool SameRow(List<OcrLineBox> row, OcrLineBox line)
        {
            double top = row.Min(l => l.Y), bottom = row.Max(l => l.Y + l.Height);
            double overlap = Math.Min(bottom, line.Y + line.Height) - Math.Max(top, line.Y);
            return overlap >= 0.5 * Math.Min(bottom - top, line.Height);
        }
    }

    // OCR often reads 1/0 as I, l, | or O inside clocks and dates ("12:IOPM", "l2/9"). Only groups that already
    // hold a digit and a separator are corrected, so ordinary words are left alone.
    private static readonly Regex DigitGroup = new(@"(?<![A-Za-z])(?=[\dIlO|]*\d)[\dIlO|]{1,4}(?:[:./][\dIlO|]{1,4})+", RegexOptions.CultureInvariant);
    internal static string FixDigits(string text) => DigitGroup.Replace(text, m => m.Value
        .Replace('I', '1').Replace('l', '1').Replace('|', '1').Replace('O', '0'));

    // OcrEngine rejects images larger than MaxImageDimension on either side: scale down keeping the ratio.
    private static async Task<SoftwareBitmap> DecodeAsync(byte[] bytes, CancellationToken stop)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer()).AsTask(stop);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(stop);
        uint limit = OcrEngine.MaxImageDimension;
        uint longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
        if (longest > limit)
        {
            double scale = (double)limit / longest;
            transform.ScaledWidth = Math.Max(1u, (uint)Math.Floor(decoder.PixelWidth * scale));
            transform.ScaledHeight = Math.Max(1u, (uint)Math.Floor(decoder.PixelHeight * scale));
        }
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(stop);
    }

    private static OcrLineBox ToBox(OcrLine line)
    {
        var boxes = line.Words.Select(w => w.BoundingRect).ToList();
        if (boxes.Count == 0) return new OcrLineBox(line.Text, 0, 0, 0, 0);
        double left = boxes.Min(b => b.X), top = boxes.Min(b => b.Y);
        double right = boxes.Max(b => b.X + b.Width), bottom = boxes.Max(b => b.Y + b.Height);
        return new OcrLineBox(line.Text, left, top, right - left, bottom - top);
    }
}
