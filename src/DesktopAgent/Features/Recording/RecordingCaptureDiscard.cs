using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DesktopAgent.Features.Recording;

public sealed partial class RecordingStore
{
    private string DiscardFolder => Path.Combine(Path.GetFullPath(root), ".discarded-captures");

    internal void MarkCaptureForDiscard(string id)
    {
        using var gate = ManagementLock();
        var info = Read(id);
        if (info.Id != id || info.State != "Recording" || info.Sha256 is not null || info.DeletedAt is not null || info.Synthetic)
            throw new InvalidOperationException("현재 진행 중인 녹음만 저장하지 않고 중단할 수 있습니다.");
        string path = Path.Combine(Folder(id), "recording.json"), temporary = path + ".tmp";
        CheckLocalPath(Path.GetFullPath(path)); CheckLocalPath(Path.GetFullPath(temporary));
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(output, info with { State = "Discarding" }); output.Flush(true); }
        File.Move(temporary, path, true);
    }

    internal void DiscardCapture(string id)
    {
        using var gate = ManagementLock();
        MoveAndDiscardCapture(id);
    }

    private void MoveAndDiscardCapture(string id)
    {
        string source = Path.GetFullPath(Folder(id)), target = Path.Combine(DiscardFolder, id);
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("녹음 임시 파일의 정리 범위를 확인하지 못했습니다.");
        CheckLocalPath(source); CheckLocalPath(target);
        if (Directory.Exists(source))
        {
            var info = Read(id);
            if (info.Id != id || info.State != "Discarding" || info.Sha256 is not null || info.Synthetic)
                throw new InvalidOperationException("저장된 녹음은 이 방식으로 폐기할 수 없습니다.");
            Directory.CreateDirectory(DiscardFolder);
            // Move only the app-created, explicitly discarded capture. Saved recordings never enter this folder.
            Directory.Move(source, target);
        }
        if (!Directory.Exists(target)) return;
        CheckLocalPath(target);
        string[] entries = Directory.GetFileSystemEntries(target);
        string[] allowed = ["original.wav", "recording.json", "recording.json.tmp"];
        foreach (string entry in entries)
        {
            CheckLocalPath(entry);
            if (Directory.Exists(entry) || !allowed.Contains(Path.GetFileName(entry), StringComparer.OrdinalIgnoreCase))
                throw new IOException("알 수 없는 파일이 있어 녹음 임시 폴더를 보존했습니다.");
        }
        string metadata = Path.Combine(target, "recording.json");
        if (File.Exists(metadata))
        {
            var info = JsonSerializer.Deserialize<RecordingInfo>(File.ReadAllText(metadata));
            if (info is null || info.Id != id || info.State != "Discarding" || info.Sha256 is not null || info.Synthetic)
                throw new IOException("폐기할 녹음의 상태를 확인하지 못했습니다.");
        }
        else if (entries.Length != 0) throw new IOException("정리 상태를 확인할 수 없어 임시 파일을 보존했습니다.");
        File.Delete(Path.Combine(target, "original.wav"));
        File.Delete(Path.Combine(target, "recording.json.tmp"));
        File.Delete(metadata);
        Directory.Delete(target, recursive: false);
    }

    private void RecoverDiscardedCaptures()
    {
        if (!Directory.Exists(root)) return;
        using var gate = ManagementLock();
        CheckLocalPath(DiscardFolder);
        string[] staged = Directory.Exists(DiscardFolder) ? Directory.GetDirectories(DiscardFolder) : [];
        string[] pending = Directory.GetDirectories(root).Where(p => Guid.TryParseExact(Path.GetFileName(p), "N", out _))
            .Where(p => Read(Path.GetFileName(p)).State == "Discarding").ToArray();
        foreach (string path in staged.Concat(pending))
        {
            string id = Path.GetFileName(path);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try { MoveAndDiscardCapture(id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            { /* Keep the discard state/staging folder for a later retry; never finalize it as a saved meeting. */ }
        }
    }
}
