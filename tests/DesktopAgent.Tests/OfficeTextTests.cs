using System.IO;
using System.Text;
using DesktopAgent.Features.Intake;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace DesktopAgent.Tests;

// Reading outcomes must stay apart: text / partial / no text / damaged / password / limit.
public class OfficeTextTests
{
    [Fact]
    public void Word_reads_body_and_tables_in_order_without_header()
    {
        var bytes = Word(body =>
        {
            body.Append(Para("과제 안내"));
            body.Append(new W.Table(new W.TableRow(Cell("제출 기한"), Cell("11월 13일 23:59"))));
            body.Append(Para("보고서를 LMS에 올려 주세요."));
        }, header: "OO대학교 작성일 11월 4일");
        var content = OfficeTextExtractor.Read(Guid.NewGuid(), bytes, presentation: false, CancellationToken.None);
        Assert.Equal(ExtractionStatus.Ready, content.Status);
        Assert.Equal("과제 안내\n제출 기한 | 11월 13일 23:59\n보고서를 LMS에 올려 주세요.", Assert.Single(content.Segments).Text);
    }

    [Fact]
    public void Slides_keep_numbers_skip_hidden_and_notes_and_picture_only_is_partial()
    {
        var bytes = Slides(new[]
        {
            ("발표회 안내\n11월 20일 오후 3시", false, "발표자 메모: 다음 주까지 리허설"),
            ("", false, null),                    // picture-only slide
            ("숨긴 슬라이드 12월 1일", true, null),
            ("참석자는 18일까지 자료 제출", false, null),
        });
        var content = OfficeTextExtractor.Read(Guid.NewGuid(), bytes, presentation: true, CancellationToken.None);
        Assert.Equal(ExtractionStatus.Partial, content.Status);
        Assert.Equal(3, content.TotalPages);       // visible slides
        Assert.Equal(1, content.TextlessPages);
        Assert.Equal(new int?[] { 1, 4 }, content.Segments.Select(s => s.Page));
        Assert.DoesNotContain(content.Segments, s => s.Text.Contains("메모") || s.Text.Contains("숨긴"));
    }

    [Fact]
    public void Empty_damaged_encrypted_and_old_binary_files_are_told_apart()
    {
        var id = Guid.NewGuid();
        Assert.Equal(ExtractionStatus.NoText, OfficeTextExtractor.Read(id, Word(_ => { }), false, CancellationToken.None).Status);
        Assert.Equal(ExtractionStatus.InvalidContent, OfficeTextExtractor.Read(id, "PK\u0003\u0004broken"u8.ToArray(), false, CancellationToken.None).Status);
        // Encrypted OOXML is an OLE compound file with an "EncryptedPackage" stream; an old .doc renamed to .docx has none.
        byte[] header = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
        byte[] encrypted = header.Concat(new byte[64]).Concat(Encoding.Unicode.GetBytes("EncryptedPackage")).ToArray();
        byte[] oldBinary = header.Concat(Encoding.Unicode.GetBytes("WordDocument")).ToArray();
        Assert.Equal(ExtractionStatus.PasswordRequired, OfficeTextExtractor.Read(id, encrypted, false, CancellationToken.None).Status);
        Assert.Equal(ExtractionStatus.InvalidContent, OfficeTextExtractor.Read(id, oldBinary, true, CancellationToken.None).Status);
    }

    private static W.Paragraph Para(string text) => new(new W.Run(new W.Text(text)));
    private static W.TableCell Cell(string text) => new(Para(text));

    private static byte[] Word(Action<W.Body> fill, string? header = null)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new W.Body();
            main.Document = new W.Document(body);
            fill(body);
            if (header is not null)
            {
                var part = main.AddNewPart<HeaderPart>();
                part.Header = new W.Header(Para(header));
                body.Append(new W.SectionProperties(new W.HeaderReference { Id = main.GetIdOfPart(part), Type = W.HeaderFooterValues.Default }));
            }
        }
        return stream.ToArray();
    }

    private static byte[] Slides((string Text, bool Hidden, string? Notes)[] slides)
    {
        using var stream = new MemoryStream();
        using (var document = PresentationDocument.Create(stream, PresentationDocumentType.Presentation))
        {
            var presentation = document.AddPresentationPart();
            var ids = new P.SlideIdList();
            presentation.Presentation = new P.Presentation(ids);
            uint next = 256;
            foreach (var (text, hidden, notes) in slides)
            {
                var part = presentation.AddNewPart<SlidePart>();
                var tree = new P.ShapeTree(new P.NonVisualGroupShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 1, Name = "" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties());
                if (text.Length > 0)
                    tree.Append(new P.Shape(
                        new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = 2, Name = "Text" }, new P.NonVisualShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                        new P.ShapeProperties(),
                        new P.TextBody(new OpenXmlElement[] { new A.BodyProperties() }.Concat(text.Split('\n').Select(l => new A.Paragraph(new A.Run(new A.Text(l))))))));
                part.Slide = new P.Slide(new P.CommonSlideData(tree)) { Show = hidden ? false : null };
                if (notes is not null)
                {
                    var notesPart = part.AddNewPart<NotesSlidePart>();
                    notesPart.NotesSlide = new P.NotesSlide(new P.CommonSlideData(new P.ShapeTree(new P.Shape(
                        new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = 2, Name = "Notes" }, new P.NonVisualShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                        new P.ShapeProperties(), new P.TextBody(new A.BodyProperties(), new A.Paragraph(new A.Run(new A.Text(notes))))))));
                }
                ids.Append(new P.SlideId { Id = next++, RelationshipId = presentation.GetIdOfPart(part) });
            }
        }
        return stream.ToArray();
    }
}
