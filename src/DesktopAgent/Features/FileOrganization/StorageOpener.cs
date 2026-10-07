using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public static class StorageOpener
{
    // Explicit document formats only: never execute a dropped program, shortcut or script.
    public static bool CanOpenDocument(string path) => Array.Exists(new[] { ".pdf", ".doc", ".docx", ".txt", ".rtf", ".xlsx", ".pptx", ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" },
        x => x.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));
    public static async Task OpenAsync(StorageItem item, bool location, Action<ProcessStartInfo>? launch = null)
    {
        if (!item.Accessible) throw new InvalidOperationException("접근할 수 없는 항목입니다.");
        await Task.Run(() => new StorageScanner().Validate(item.Path));
        ProcessStartInfo info;
        if (location || item.IsDirectory)
        {
            info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
            info.ArgumentList.Add(item.IsDirectory ? item.Path : Path.GetDirectoryName(item.Path)!);
        }
        else
        {
            if (!CanOpenDocument(item.Path)) throw new InvalidOperationException("이 형식은 원본 위치에서 확인하세요. 프로그램·스크립트는 창고에서 실행하지 않습니다.");
            info = new ProcessStartInfo(item.Path) { UseShellExecute = true, Verb = "open" };
        }
        if (launch is null) Process.Start(info); else launch(info);
    }
}
