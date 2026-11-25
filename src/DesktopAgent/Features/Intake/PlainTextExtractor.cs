using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Intake;

internal sealed class PlainTextExtractor : IContentExtractor
{
    internal const int MaxBytes = 1024 * 1024;

    internal static bool Supports(IntakeAsset asset) => asset.Kind == AssetKind.Document &&
        Path.GetExtension(asset.Path).ToLowerInvariant() is ".txt" or ".md";

    public Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop) =>
        Task.Run(async () =>
        {
            stop.ThrowIfCancellationRequested();
            ExtractedContent Empty(ExtractionStatus state) => new(asset.Id, "", state, Array.Empty<ContentSegment>());
            if (!Supports(asset)) return Empty(ExtractionStatus.Unavailable);
            try
            {
                await using var stream = new FileStream(asset.Path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                // Read at most one byte beyond the limit, even if the source grows after opening.
                var bytes = new byte[MaxBytes + 1];
                int count = 0;
                while (count < bytes.Length)
                {
                    int read = await stream.ReadAsync(bytes.AsMemory(count), stop);
                    if (read == 0) break;
                    count += read;
                }
                stop.ThrowIfCancellationRequested();
                if (count > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                Encoding encoding = new UTF8Encoding(false, true);
                int offset = 0;
                if (count >= 4 && ((bytes[0] == 0xff && bytes[1] == 0xfe && bytes[2] == 0 && bytes[3] == 0) ||
                    (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xfe && bytes[3] == 0xff)))
                    return Empty(ExtractionStatus.UnsupportedEncoding);
                if (count >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf) offset = 3;
                else if (count >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
                { encoding = new UnicodeEncoding(false, false, true); offset = 2; }
                else if (count >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
                { encoding = new UnicodeEncoding(true, false, true); offset = 2; }

                string text = encoding.GetString(bytes, offset, count - offset);
                if (text.Any(c => char.IsControl(c) && c is not '\r' and not '\n' and not '\t'))
                    return Empty(ExtractionStatus.InvalidContent);
                stop.ThrowIfCancellationRequested();
                string version = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count)));
                return string.IsNullOrWhiteSpace(text)
                    ? new ExtractedContent(asset.Id, version, ExtractionStatus.NoText, Array.Empty<ContentSegment>())
                    : new ExtractedContent(asset.Id, version, ExtractionStatus.Ready, new[] { new ContentSegment(text) });
            }
            catch (DecoderFallbackException) { return Empty(ExtractionStatus.UnsupportedEncoding); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            { return Empty(ExtractionStatus.Failed); }
        }, stop);
}
