using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace DesktopAgent.Features.Intake;

internal sealed class PdfTextExtractor : IContentExtractor
{
    internal const int MaxBytes = 10 * 1024 * 1024;
    internal const int MaxPages = 100;
    internal const int MaxCharacters = 500_000;

    internal static bool Supports(IntakeAsset asset) => asset.Kind == AssetKind.Document &&
        Path.GetExtension(asset.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop) =>
        Task.Run(async () =>
        {
            stop.ThrowIfCancellationRequested();
            ExtractedContent Empty(ExtractionStatus state) => new(asset.Id, "", state, Array.Empty<ContentSegment>());
            if (!Supports(asset)) return Empty(ExtractionStatus.Unavailable);
            try
            {
                await using var source = new FileStream(asset.Path, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (source.Length > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                using var snapshot = new MemoryStream();
                var buffer = new byte[81920];
                while (true)
                {
                    int read = await source.ReadAsync(buffer.AsMemory(0,
                        (int)Math.Min(buffer.Length, MaxBytes + 1 - snapshot.Length)), stop);
                    if (read == 0) break;
                    snapshot.Write(buffer, 0, read);
                    if (snapshot.Length > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                }
                stop.ThrowIfCancellationRequested();
                var bytes = snapshot.ToArray();
                if (bytes.Length < 5 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
                    return Empty(ExtractionStatus.InvalidContent);

                // PdfPig is synchronous: cancellation is checked between parser calls, not inside them.
                using var document = PdfDocument.Open(bytes);
                stop.ThrowIfCancellationRequested();
                if (document.NumberOfPages > MaxPages) return Empty(ExtractionStatus.LimitExceeded);
                var segments = new List<ContentSegment>();
                int characters = 0, textlessPages = 0;
                for (int number = 1; number <= document.NumberOfPages; number++)
                {
                    stop.ThrowIfCancellationRequested();
                    var page = document.GetPage(number);
                    stop.ThrowIfCancellationRequested();
                    string text = ContentOrderTextExtractor.GetText(page);
                    stop.ThrowIfCancellationRequested();
                    if (text.Length > MaxCharacters - characters) return Empty(ExtractionStatus.LimitExceeded);
                    characters += text.Length;
                    if (string.IsNullOrWhiteSpace(text)) textlessPages++;
                    else segments.Add(new ContentSegment(text, Page: number));
                }
                string version = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
                var state = segments.Count == 0 ? ExtractionStatus.NoText
                    : textlessPages > 0 ? ExtractionStatus.Partial : ExtractionStatus.Ready;
                return new ExtractedContent(asset.Id, version, state, segments.AsReadOnly(),
                    document.NumberOfPages, textlessPages);
            }
            catch (OperationCanceledException) { throw; }
            catch (UglyToad.PdfPig.Exceptions.PdfDocumentEncryptedException)
            {
                stop.ThrowIfCancellationRequested();
                return Empty(ExtractionStatus.PasswordRequired);
            }
            // Malformed PDFs can raise parser-specific exceptions. Do not stop the rest of a batch.
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                stop.ThrowIfCancellationRequested();
                return Empty(ExtractionStatus.Failed);
            }
        }, stop);
}
