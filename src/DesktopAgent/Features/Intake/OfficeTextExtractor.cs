using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace DesktopAgent.Features.Intake;

// Reads .docx / .pptx text locally with DocumentFormat.OpenXml. Same limits as PDF: 10 MiB file, 500,000
// characters (and 200 slides). Body order is kept; the source is never modified.
// Word: paragraphs and tables in body order. Headers/footers are left out: they repeat on every page and hold
// document metadata (기관명·작성일·쪽 번호) that would add non-event dates, not the work the notice asks for.
// PowerPoint: one segment per visible slide with Page = slide number. Speaker notes and hidden slides are left
// out: they are not what the audience is shown, and presenter reminders would turn into false work items.
internal sealed class OfficeTextExtractor : IContentExtractor
{
    internal const long MaxBytes = 10L * 1024 * 1024;
    internal const int MaxCharacters = 500_000, MaxSlides = 200;
    private static readonly byte[] CompoundFile = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private static readonly byte[] EncryptedPackage = Encoding.Unicode.GetBytes("EncryptedPackage");

    internal static bool Supports(IntakeAsset asset) => asset.Kind == AssetKind.Document &&
        Path.GetExtension(asset.Path).ToLowerInvariant() is ".docx" or ".pptx";

    // Older binary formats and Hangul documents are not read; the drop window offers storage only.
    internal static bool IsUnsupportedDocument(IntakeAsset asset) => asset.Kind == AssetKind.Document &&
        Path.GetExtension(asset.Path).ToLowerInvariant() is ".doc" or ".ppt" or ".hwp" or ".hwpx" or ".rtf";

    public Task<ExtractedContent> ExtractAsync(IntakeAsset asset, CancellationToken stop) =>
        Task.Run(async () =>
        {
            stop.ThrowIfCancellationRequested();
            ExtractedContent Empty(ExtractionStatus state, string version = "") => new(asset.Id, version, state, Array.Empty<ContentSegment>());
            if (!Supports(asset)) return Empty(ExtractionStatus.Unavailable);
            byte[] bytes;
            try
            {
                if (new FileInfo(asset.Path).Length > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
                bytes = await File.ReadAllBytesAsync(asset.Path, stop);
                if (bytes.LongLength > MaxBytes) return Empty(ExtractionStatus.LimitExceeded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                return Empty(ExtractionStatus.Failed);
            }
            return Read(asset.Id, bytes, Path.GetExtension(asset.Path).ToLowerInvariant() == ".pptx", stop);
        }, stop);

    internal static ExtractedContent Read(Guid assetId, byte[] bytes, bool presentation, CancellationToken stop)
    {
        string version = Convert.ToHexString(SHA256.HashData(bytes));
        ExtractedContent Empty(ExtractionStatus state) => new(assetId, version, state, Array.Empty<ContentSegment>());
        // A password-protected Office file is an OLE compound file holding an "EncryptedPackage" stream.
        if (bytes.AsSpan().StartsWith(CompoundFile))
            return Empty(bytes.AsSpan().IndexOf(EncryptedPackage) >= 0 ? ExtractionStatus.PasswordRequired : ExtractionStatus.InvalidContent);
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            int slides = 0, textless = 0;
            var segments = presentation ? ReadSlides(stream, stop, out slides, out textless) : ReadWord(stream, stop);
            if (segments is null) return Empty(ExtractionStatus.LimitExceeded);
            if (segments.Count == 0) return Empty(ExtractionStatus.NoText);
            // Like PDF pages: slides without any text (picture-only) make the read partial.
            return presentation
                ? new(assetId, version, textless > 0 ? ExtractionStatus.Partial : ExtractionStatus.Ready, segments, slides, textless)
                : new(assetId, version, ExtractionStatus.Ready, segments);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or FileFormatException or
            InvalidOperationException or ArgumentException or System.Xml.XmlException or IOException or NotSupportedException)
        {
            return Empty(ExtractionStatus.InvalidContent);
        }
    }

    private static IEnumerable<(int Number, SlidePart Part)> VisibleSlides(PresentationDocument document)
    {
        var part = document.PresentationPart ?? throw new InvalidDataException("No presentation part");
        var ids = part.Presentation?.SlideIdList?.Elements<P.SlideId>() ?? Enumerable.Empty<P.SlideId>();
        int number = 0;
        foreach (var id in ids)
        {
            number++;
            if (id.RelationshipId?.Value is not string rel || part.GetPartById(rel) is not SlidePart slide) continue;
            if (slide.Slide?.Show?.Value == false) continue;
            yield return (number, slide);
        }
    }

    // null = over the character limit.
    private static List<ContentSegment>? ReadWord(Stream stream, CancellationToken stop)
    {
        using var document = WordprocessingDocument.Open(stream, false);
        var body = document.MainDocumentPart?.Document?.Body ?? throw new InvalidDataException("No document body");
        var lines = new List<string>();
        int total = 0;
        foreach (var block in body.ChildElements)
        {
            stop.ThrowIfCancellationRequested();
            foreach (string line in WordBlock(block))
            {
                total += line.Length + 1;
                if (total > MaxCharacters) return null;
                lines.Add(line);
            }
        }
        string text = string.Join("\n", lines).Trim();
        return text.Length == 0 ? new() : new() { new ContentSegment(text) };
    }

    // Paragraphs, tables (one line per row, cells joined by " | ") and content controls, in body order.
    private static IEnumerable<string> WordBlock(OpenXmlElement block)
    {
        switch (block)
        {
            case W.Paragraph paragraph:
                string text = ParagraphText(paragraph);
                if (text.Length > 0) yield return text;
                break;
            case W.Table table:
                foreach (var row in table.Elements<W.TableRow>())
                {
                    var cells = row.Elements<W.TableCell>()
                        .Select(cell => string.Join(" ", cell.Elements().SelectMany(WordBlock)).Trim())
                        .Where(cell => cell.Length > 0).ToList();
                    if (cells.Count > 0) yield return string.Join(" | ", cells);
                }
                break;
            case W.SdtBlock sdt when sdt.SdtContentBlock is not null:
                foreach (var child in sdt.SdtContentBlock.ChildElements)
                    foreach (string line in WordBlock(child)) yield return line;
                break;
        }
    }

    // Visible run text. Deleted revisions (w:delText) are not w:t; fallback copies of drawings are skipped
    // so text boxes are not read twice.
    private static string ParagraphText(W.Paragraph paragraph)
    {
        var text = new StringBuilder();
        foreach (var element in paragraph.Descendants())
        {
            if (element.Ancestors<AlternateContentFallback>().Any()) continue;
            switch (element)
            {
                case W.Text t: text.Append(t.Text); break;
                case W.TabChar: text.Append(' '); break;
                case W.Break or W.CarriageReturn: text.Append('\n'); break;
            }
        }
        return text.ToString().Trim();
    }

    private static List<ContentSegment>? ReadSlides(Stream stream, CancellationToken stop, out int slides, out int textless)
    {
        using var document = PresentationDocument.Open(stream, false);
        var segments = new List<ContentSegment>();
        slides = 0; textless = 0;
        int total = 0;
        foreach (var (number, part) in VisibleSlides(document))
        {
            stop.ThrowIfCancellationRequested();
            if (++slides > MaxSlides) return null;
            var tree = part.Slide?.CommonSlideData?.ShapeTree;
            var lines = tree is null ? new List<string>() : SlideLines(tree).ToList();
            string text = string.Join("\n", lines).Trim();
            if (text.Length == 0) { textless++; continue; }
            total += text.Length + 2;
            if (total > MaxCharacters) return null;
            segments.Add(new ContentSegment(text, number));
        }
        return segments;
    }

    // Title placeholders first, then the remaining shapes top-to-bottom, left-to-right when positioned.
    private static IEnumerable<string> SlideLines(OpenXmlCompositeElement tree)
    {
        var items = new List<(int Rank, long Y, long X, int Order, List<string> Lines)>();
        int order = 0;
        foreach (var element in tree.ChildElements)
        {
            var lines = ShapeLines(element).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) continue;
            var offset = element.Descendants<A.Offset>().FirstOrDefault();
            var placeholder = element.Descendants<P.PlaceholderShape>().FirstOrDefault();
            bool title = placeholder?.Type?.Value is { } type && (type == P.PlaceholderValues.Title || type == P.PlaceholderValues.CenteredTitle);
            items.Add((title ? 0 : 1, offset?.Y?.Value ?? long.MaxValue, offset?.X?.Value ?? long.MaxValue, order++, lines));
        }
        return items.OrderBy(i => i.Rank).ThenBy(i => i.Y).ThenBy(i => i.X).ThenBy(i => i.Order).SelectMany(i => i.Lines);
    }

    private static IEnumerable<string> ShapeLines(OpenXmlElement element)
    {
        switch (element)
        {
            case P.GroupShape group:
                foreach (string line in SlideLines(group)) yield return line;
                break;
            case P.GraphicFrame frame:
                foreach (var row in frame.Descendants<A.TableRow>())
                {
                    var cells = row.Elements<A.TableCell>().Select(c => string.Join(" ", c.Descendants<A.Paragraph>().Select(DrawingText))).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
                    if (cells.Count > 0) yield return string.Join(" | ", cells);
                }
                break;
            default:
                foreach (var paragraph in element.Descendants<A.Paragraph>())
                    yield return DrawingText(paragraph);
                break;
        }
    }

    private static string DrawingText(A.Paragraph paragraph)
    {
        var text = new StringBuilder();
        foreach (var element in paragraph.Descendants())
        {
            if (element is A.Text t) text.Append(t.Text);
            else if (element is A.Break) text.Append('\n');
        }
        return text.ToString().Trim();
    }
}
