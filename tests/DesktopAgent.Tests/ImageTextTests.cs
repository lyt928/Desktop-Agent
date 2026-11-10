using System.IO;
using DesktopAgent.Features.Intake;
using Xunit;

namespace DesktopAgent.Tests;

// "No text" may only come from a successful OCR run; a file that cannot be read is a failure.
public class ImageTextTests
{
    [Fact]
    public void Lines_read_top_to_bottom_then_left_to_right()
    {
        var lines = new[]
        {
            new OcrLineBox("본문: 내일 오후 3시 회의", 400, 32, 300, 30), // right column, slightly lower
            new OcrLineBox("마감 12:IO", 30, 90, 200, 30),
            new OcrLineBox("메뉴", 30, 30, 80, 30),
            new OcrLineBox("   ", 30, 150, 80, 30),
        };
        Assert.Equal(new[] { "메뉴 본문: 내일 오후 3시 회의", "마감 12:10" }, ImageTextExtractor.Order(lines));
    }

    [Theory]
    [InlineData("12:IOPM 마감", "12:10PM 마감")]
    [InlineData("l2/9(수) 19:3O", "12/9(수) 19:30")]
    [InlineData("OCR Info 1:1 문의", "OCR Info 1:1 문의")]
    public void Ocr_digit_confusions_are_fixed_only_inside_digit_groups(string text, string expected) =>
        Assert.Equal(expected, ImageTextExtractor.FixDigits(text));

    [Fact]
    public void Recognised_blank_lines_are_no_text_and_text_is_ready()
    {
        var id = Guid.NewGuid();
        Assert.Equal(ExtractionStatus.NoText, ImageTextExtractor.FromLines(id, "v", Array.Empty<OcrLineBox>()).Status);
        Assert.Equal(ExtractionStatus.NoText, ImageTextExtractor.FromLines(id, "v", new[] { new OcrLineBox(" ", 0, 0, 1, 1) }).Status);
        var ready = ImageTextExtractor.FromLines(id, "v", new[] { new OcrLineBox("공지", 0, 0, 10, 10) });
        Assert.Equal(ExtractionStatus.Ready, ready.Status);
        Assert.Equal("공지", Assert.Single(ready.Segments).Text);
    }

    [Fact]
    public async Task Broken_file_fails_and_oversized_blank_image_is_no_text()
    {
        string dir = Directory.CreateTempSubdirectory("da-ocr-").FullName;
        try
        {
            string broken = Path.Combine(dir, "broken.png");
            File.WriteAllBytes(broken, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
            // Wider than OcrEngine.MaxImageDimension (10000): must be scaled, not rejected.
            string blank = Path.Combine(dir, "blank.bmp");
            File.WriteAllBytes(blank, WhiteBmp(12000, 16));

            var failed = await Extract(broken);
            var empty = await Extract(blank);
            if (!ImageTextExtractor.RecognizerInstalled())
            {
                Assert.Equal(ExtractionStatus.RecognizerMissing, failed.Status);
                Assert.Equal(ExtractionStatus.RecognizerMissing, empty.Status);
                return;
            }
            Assert.Equal(ExtractionStatus.InvalidContent, failed.Status);
            Assert.Equal(ExtractionStatus.NoText, empty.Status);
        }
        finally { Directory.Delete(dir, true); }

        static Task<ExtractedContent> Extract(string path) => new ImageTextExtractor().ExtractAsync(
            new IntakeAsset(Guid.NewGuid(), path, Path.GetFileName(path), AssetKind.Image, IntakeReadiness.ExtractionNotConnected, ""),
            CancellationToken.None);
    }

    private static byte[] WhiteBmp(int width, int height)
    {
        int row = (width * 3 + 3) / 4 * 4, size = 54 + row * height;
        var bytes = new byte[size];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        BitConverter.GetBytes(size).CopyTo(bytes, 2);
        BitConverter.GetBytes(54).CopyTo(bytes, 10);
        BitConverter.GetBytes(40).CopyTo(bytes, 14);
        BitConverter.GetBytes(width).CopyTo(bytes, 18);
        BitConverter.GetBytes(height).CopyTo(bytes, 22);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 26);
        BitConverter.GetBytes((short)24).CopyTo(bytes, 28);
        Array.Fill(bytes, (byte)255, 54, row * height);
        return bytes;
    }
}
