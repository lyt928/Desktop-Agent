using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.DocumentConversion;

internal static class DocumentConverter
{
    public static string DetectFormat(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        int length = input.Read(header);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".pdf" && length >= 5 && header[..5].SequenceEqual("%PDF-"u8)) return "pdf";
        if (extension == ".hwp" && length == 8 && header.SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 })) return "hwp";
        if (extension == ".docx")
        {
            input.Position = 0;
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            if (zip.GetEntry("word/document.xml") is not null && zip.GetEntry("[Content_Types].xml") is not null) return "docx";
        }
        throw new InvalidOperationException("지원하는 PDF·HWP·DOCX 파일인지 확인해 주세요. 확장자만 바꾼 파일과 HWPX는 지원하지 않아요.");
    }

    public static async Task ConvertAsync(string source, string targetFormat, string destination, bool overwrite)
    {
        string input = DetectFormat(source);
        if (!(input == "pdf" && targetFormat is "docx" or "hwp" || input == "hwp" && targetFormat == "docx" || input == "docx" && targetFormat == "hwp"))
            throw new InvalidOperationException("지원하지 않는 변환 형식이에요.");
        if (!Path.GetExtension(destination).Equals("." + targetFormat, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFullPath(source).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("선택한 출력 형식에 맞는 새 파일로 저장해 주세요.");
        if (input == "pdf" && targetFormat == "docx")
        {
            await PdfToWordConverter.ConvertAsync(source, destination, overwrite);
            return;
        }
        if (Type.GetTypeFromProgID("HWPFrame.HwpObject") is null)
            throw new InvalidOperationException("이 변환에는 한컴오피스 한글 설치가 필요해요.");
        if (input != "pdf")
        {
            await ConvertWithHancomAsync(source, targetFormat, destination, overwrite);
            return;
        }
        // PDF -> DOCX (Word PDF reflow) -> HWP (Hancom import/export).
        string intermediate = Path.Combine(Path.GetTempPath(), $"desktop-agent-{Guid.NewGuid():N}.docx");
        try
        {
            await PdfToWordConverter.ConvertAsync(source, intermediate, false);
            await ConvertWithHancomAsync(intermediate, targetFormat, destination, overwrite);
        }
        finally
        {
            try { if (File.Exists(intermediate)) File.Delete(intermediate); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Task ConvertWithHancomAsync(string source, string format, string destination, bool overwrite)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { ConvertWithHancom(source, format, destination, overwrite); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "Hancom document conversion" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    private static void ConvertWithHancom(string source, string format, string destination, bool overwrite)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".desktop-agent-{Guid.NewGuid():N}.{format}");
        object? instance = null;
        object? windows = null;
        object? window = null;
        try
        {
            var type = Type.GetTypeFromProgID("HWPFrame.HwpObject")
                ?? throw new InvalidOperationException("한컴오피스 한글 설치가 필요해요.");
            instance = Activator.CreateInstance(type) ?? throw new InvalidOperationException("한글을 실행하지 못했어요.");
            dynamic hwp = instance;
            windows = hwp.XHwpWindows;
            window = ((dynamic)windows).Item(0);
            ((dynamic)window).Visible = true;
            // Let Hancom detect the source format and show security/password prompts.
            if (!(bool)hwp.Open(source, "", ""))
                throw new InvalidOperationException("한글에서 문서를 열지 못했어요. 접근 허용·암호 확인창을 확인해 주세요.");
            if (!(bool)hwp.SaveAs(temporary, format == "docx" ? "OOXML" : "HWP", ""))
                throw new InvalidOperationException("변환이 완료되지 않았어요. 한글의 형식 확인창과 저장 지원 여부를 확인해 주세요.");
            hwp.Clear(1);
            if (DetectFormat(temporary) != format)
                throw new InvalidOperationException("변환 결과의 파일 형식을 확인하지 못했어요.");
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            Release(window); Release(windows);
            if (instance is not null)
            {
                try { ((dynamic)instance).Clear(1); } catch { }
                try { ((dynamic)instance).Quit(); } catch { }
                Release(instance);
            }
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            try { Marshal.FinalReleaseComObject(value); } catch (InvalidComObjectException) { }
    }
}
