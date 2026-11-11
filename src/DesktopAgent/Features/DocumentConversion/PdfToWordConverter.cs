using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.DocumentConversion;

internal static class PdfToWordConverter
{
    // Word automation requires an STA. Do not run it on the WPF UI thread.
    public static Task ConvertAsync(string source, string destination, bool overwrite)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Convert(source, destination, overwrite); completion.SetResult(); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "PDF to DOCX" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static void Convert(string source, string destination, bool overwrite)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (!File.Exists(source) || !Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("변환할 PDF 파일을 다시 선택해 주세요.");
        if (!Path.GetExtension(destination).Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
            source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("원본과 다른 DOCX 파일로 저장해 주세요.");
        var type = Type.GetTypeFromProgID("Word.Application")
            ?? throw new InvalidOperationException("Microsoft Word 데스크톱 앱이 필요해요. 설치 상태를 확인해 주세요.");
        // Convert to a unique sibling first so a failed conversion cannot truncate an existing document.
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".desktop-agent-{Guid.NewGuid():N}.docx");
        object? instance = null;
        object? documents = null;
        object? document = null;
        object? content = null;
        try
        {
            instance = Activator.CreateInstance(type)
                ?? throw new InvalidOperationException("Word를 시작하지 못했어요.");
            dynamic word = instance;
            word.AutomationSecurity = 3; // msoAutomationSecurityForceDisable
            word.Visible = true; // Leave conversion/password/activation prompts accessible.
            documents = word.Documents;
            document = ((dynamic)documents).Open(FileName: source, ConfirmConversions: false,
                ReadOnly: true, AddToRecentFiles: false, Visible: true, NoEncodingDialog: true);
            content = ((dynamic)document).Content;
            string text = (string)((dynamic)content).Text;
            if (!text.Any(character => !char.IsWhiteSpace(character) && !char.IsControl(character)))
                throw new InvalidOperationException("편집할 텍스트를 찾지 못했어요. 스캔·이미지 PDF는 이번 변환에서 지원하지 않아요. 글자를 선택·복사할 수 있는 PDF를 사용해 주세요.");
            Release(content); content = null;
            ((dynamic)document).SaveAs2(FileName: temporary, FileFormat: 12, AddToRecentFiles: false); // wdFormatXMLDocument
            ((dynamic)document).Close(SaveChanges: 0); // wdDoNotSaveChanges
            Release(document); document = null;
            using (var archive = ZipFile.OpenRead(temporary))
            {
                if (archive.GetEntry("[Content_Types].xml") is null || archive.GetEntry("word/document.xml") is null)
                    throw new InvalidOperationException("변환 결과가 올바른 DOCX 파일이 아니에요.");
            }
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            Release(content);
            if (document is not null)
            {
                try { ((dynamic)document).Close(SaveChanges: 0); } catch { }
                Release(document);
            }
            Release(documents);
            if (instance is not null)
            {
                try { ((dynamic)instance).Quit(SaveChanges: 0); } catch { /* Never terminate user processes. */ }
                Release(instance);
            }
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            try { Marshal.FinalReleaseComObject(value); } catch (InvalidComObjectException) { }
    }
}
