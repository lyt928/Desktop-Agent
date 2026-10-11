using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("DesktopAgent.SmokeTests")]

namespace DesktopAgent.Features.Recording;

public sealed record RecordingChange(string Id, string Kind, string RecordingId, string SourceHash,
    string SourceState, DateTimeOffset? PreviousDeletedAt, DateTimeOffset Created,
    long Bytes, string? Destination = null, DateTimeOffset RecordingCreated = default, double DurationSeconds = 0);
public sealed record RecordingOperation(RecordingChange Change, string State);

public sealed partial class RecordingStore
{
    internal Action<string>? ManagementCheckpoint { get; init; }
    private string OperationsFolder => Path.Combine(root, ".operations");
    private static string PartialPath(RecordingChange change) => change.Destination + "." + change.Id + ".partial";

    // A local lock serializes management even across multiple app processes.
    private FileStream ManagementLock()
    {
        CheckLocalPath(Path.GetFullPath(root));
        Directory.CreateDirectory(root);
        return new FileStream(Path.Combine(root, ".management.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public RecordingChange PreviewChange(string id, string kind, string? destination = null)
    {
        using var gate = ManagementLock();
        var info = Read(id);
        CheckChangeKind(info, kind);
        using var original = OpenVerifiedOriginal(info);
        if (kind == "Export") destination = ValidateDestination(destination!);
        return new(Guid.NewGuid().ToString("N"), kind, id, info.Sha256!, info.State,
            info.DeletedAt, DateTimeOffset.UtcNow, original.Length, destination, info.Created, info.DurationSeconds);
    }
    public RecordingOperation ApplyChange(RecordingChange change, CancellationToken cancellationToken = default)
    {
        using var gate = ManagementLock();
        if (!Guid.TryParseExact(change.Id, "N", out _)) throw new ArgumentException("Invalid operation ID");
        if (File.Exists(OperationPath(change.Id))) throw new InvalidOperationException("이미 기록된 작업입니다. 작업 기록을 확인해 주세요.");
        var info = Read(change.RecordingId);
        CheckChangeKind(info, change.Kind);
        if (info.Sha256 != change.SourceHash || info.State != change.SourceState || info.DeletedAt != change.PreviousDeletedAt)
            throw new InvalidOperationException("미리보기 이후 녹음 상태가 바뀌었습니다. 다시 선택해 주세요.");
        using var original = OpenVerifiedOriginal(info);
        if (original.Length != change.Bytes) throw new InvalidDataException("원본 크기가 바뀌었습니다.");
        if (change.Kind == "Export") ValidateDestination(change.Destination!);
        cancellationToken.ThrowIfCancellationRequested();
        SaveOperation(new(change, "Pending"));
        bool committed = false;
        bool ownsPartial = false;
        try
        {
            ManagementCheckpoint?.Invoke("Prepared");
            if (change.Kind == "Export")
            {
                string partial = PartialPath(change);
                using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownsPartial = true;
                    original.Position = 0;
                    byte[] buffer = new byte[81920];
                    int count;
                    while ((count = original.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(true); output.Position = 0;
                    if (Convert.ToHexString(SHA256.HashData(output)) != change.SourceHash)
                        throw new IOException("내보낸 사본을 검증하지 못했습니다.");
                }
                ManagementCheckpoint?.Invoke("Copied");
                cancellationToken.ThrowIfCancellationRequested();
                ValidateDestination(change.Destination!);
                File.Move(partial, change.Destination!, overwrite: false);
                ownsPartial = false;
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                Save(info with { DeletedAt = change.Kind == "Trash" ? change.Created : null });
            }
            committed = true;
            ManagementCheckpoint?.Invoke("Committed");
            var result = new RecordingOperation(change, "Completed");
            SaveOperation(result); return result;
        }
        catch
        {
            // Once committed, leave Pending for reconciliation; never undo an uncertain result blindly.
            if (!committed)
            {
                if (ownsPartial)
                {
                    try { CheckLocalPath(PartialPath(change)); File.Delete(PartialPath(change)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
                }
                try { SaveOperation(new(change, change.Kind == "Export" && File.Exists(PartialPath(change)) ? "ReviewRequired" : "NotApplied")); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }
    public RecordingOperation[] Operations()
    {
        if (!Directory.Exists(OperationsFolder)) return [];
        CheckLocalPath(Path.GetFullPath(OperationsFolder));
        return Directory.EnumerateFiles(OperationsFolder, "*.json")
            .Select(path => JsonSerializer.Deserialize<RecordingOperation>(File.ReadAllText(path)) ?? throw new InvalidDataException())
            .OrderByDescending(x => x.Change.Created).ToArray();
    }
    private string OperationPath(string id) => Guid.TryParseExact(id, "N", out _)
        ? Path.Combine(OperationsFolder, id + ".json") : throw new ArgumentException("Invalid operation ID");
    private void SaveOperation(RecordingOperation operation)
    {
        CheckLocalPath(Path.GetFullPath(OperationsFolder));
        Directory.CreateDirectory(OperationsFolder);
        string path = OperationPath(operation.Change.Id);
        CheckLocalPath(Path.GetFullPath(path));
        CheckLocalPath(Path.GetFullPath(path + ".tmp"));
        using (var file = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, operation); file.Flush(true);
        }
        File.Move(path + ".tmp", path, true);
    }
    public void RecoverOperations()
    {
        if (!Directory.Exists(root)) return;
        using var gate = ManagementLock();
        foreach (var operation in Operations().Where(x => x.State == "Pending"))
        {
            var change = operation.Change;
            string state;
            try
            {
                var info = Read(change.RecordingId);
                if (change.Kind == "Export")
                {
                    // Recovery only inspects a previous explicit destination. It never retransmits or overwrites.
                    ValidateDestination(change.Destination!, requireAbsent: false);
                    if (File.Exists(change.Destination))
                    {
                        using var output = File.OpenRead(change.Destination!);
                        state = Convert.ToHexString(SHA256.HashData(output)) == change.SourceHash ? "Completed" : "ReviewRequired";
                    }
                    else state = File.Exists(PartialPath(change)) ? "ReviewRequired" : "NotApplied";
                }
                else
                {
                    DateTimeOffset? expected = change.Kind == "Trash" ? change.Created : null;
                    state = info.Sha256 != change.SourceHash ? "ReviewRequired" : info.DeletedAt == expected ? "Completed"
                        : info.DeletedAt == change.PreviousDeletedAt ? "NotApplied" : "ReviewRequired";
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { state = "ReviewRequired"; }
            SaveOperation(operation with { State = state });
        }
    }
    private static void CheckChangeKind(RecordingInfo info, string kind)
    {
        if (info.State is not ("Saved" or "Interrupted") || info.Sha256 == null)
            throw new InvalidOperationException("녹음 저장·복구를 마친 뒤 사용할 수 있습니다.");
        if (kind is not ("Export" or "Trash" or "Restore")) throw new ArgumentException("Unknown change");
        if ((kind == "Restore") != (info.DeletedAt != null))
            throw new InvalidOperationException("현재 목록 상태와 맞지 않는 작업입니다. 새로고침해 주세요.");
    }
    private FileStream OpenVerifiedOriginal(RecordingInfo info)
    {
        CheckLocalPath(Path.GetFullPath(AudioPath(info.Id)));
        var file = new FileStream(AudioPath(info.Id), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != info.Sha256) throw new InvalidDataException("원본이 변경되었습니다.");
            file.Position = 0; return file;
        }
        catch { file.Dispose(); throw; }
    }
    public string PlaybackPath(string id, double seconds)
    {
        var info = Read(id);
        if (info.DeletedAt != null || info.State is not ("Saved" or "Interrupted"))
            throw new InvalidOperationException("저장된 녹음을 복원한 뒤 재생해 주세요.");
        if (!double.IsFinite(seconds) || seconds < 0 || seconds >= info.DurationSeconds)
            throw new InvalidOperationException("녹음 범위 안의 재생 시점을 선택해 주세요.");
        using var file = OpenVerifiedOriginal(info);
        return AudioPath(id);
    }
    private string ValidateDestination(string destination, bool requireAbsent = true)
    {
        if (string.IsNullOrWhiteSpace(destination) || !Path.IsPathFullyQualified(destination))
            throw new InvalidOperationException("로컬 저장 위치를 선택해 주세요.");
        string full = Path.GetFullPath(destination);
        CheckLocalPath(full);
        string managed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (full.StartsWith(managed, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetExtension(full), ".wav", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("앱 녹음 폴더 밖의 WAV 파일을 선택해 주세요.");
        if (!Directory.Exists(Path.GetDirectoryName(full))) throw new DirectoryNotFoundException();
        if (Directory.Exists(full) || (requireAbsent && File.Exists(full)))
            throw new InvalidOperationException("같은 이름의 항목이 있습니다. 다른 이름을 선택해 주세요.");
        return full;
    }
    private static void CheckLocalPath(string full)
    {
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.IndexOf(':', 2) >= 0)
            throw new InvalidOperationException("네트워크·특수 경로는 지원하지 않습니다.");
        if (new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network)
            throw new InvalidOperationException("네트워크 드라이브는 지원하지 않습니다.");
        for (string? current = full; current != null; current = Path.GetDirectoryName(current))
        {
            string name = Path.GetFileName(current).Split('.')[0].TrimEnd(' ', '.');
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidOperationException("예약된 장치 이름은 지원하지 않습니다.");
            if (!File.Exists(current) && !Directory.Exists(current)) continue;
            var attributes = File.GetAttributes(current);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new InvalidOperationException("링크 또는 클라우드 전용 경로는 지원하지 않습니다.");
        }
    }
}
