using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed record StorageItem(string Path, bool IsDirectory, string Reason = "")
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
    public string Kind => Reason.Length > 0 ? "제외 / 확인 필요" : IsDirectory ? "폴더" : "파일";
    public bool Accessible => Reason.Length == 0;
}
public sealed record ScanResult(IReadOnlyList<StorageItem> Items, bool Cancelled, bool Limited);

// Only metadata is read. This boundary also makes denied/partial enumeration reproducible in tests.
public interface IStorageReader
{
    FileAttributes Attributes(string path);
    IEnumerable<string> Children(string path);
}
public sealed class LocalStorageReader : IStorageReader
{
    public FileAttributes Attributes(string path) => File.GetAttributes(path);
    public IEnumerable<string> Children(string path) => Directory.EnumerateFileSystemEntries(path);
}
public sealed class StorageScanner
{
    private readonly IStorageReader reader;
    public StorageScanner(IStorageReader? reader = null) => this.reader = reader ?? new LocalStorageReader();
    public Task<ScanResult> ScanAsync(IEnumerable<string> paths, CancellationToken token, int limit = 10000)
    {
        var inputs = paths.ToArray();
        return Task.Run(() => Scan(inputs, token, limit));
    }
    public static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length < 3 || !char.IsAsciiLetter(input[0]) ||
            input[1] != ':' || (input[2] != '\\' && input[2] != '/') || input[2..].Contains(':'))
            throw new ArgumentException("로컬 드라이브의 절대 경로만 지원합니다. 네트워크·장치 경로는 제외합니다.");
        return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(input));
    }
    public void Validate(string path)
    {
        path = Normalize(path);
        // Check every ancestor before accessing children through a junction or cloud placeholder.
        var chain = new Stack<string>();
        for (string? current = path; current is not null; current = System.IO.Path.GetDirectoryName(current))
            chain.Push(current);
        while (chain.TryPop(out var current))
        {
            var a = reader.Attributes(current);
            if ((a & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device |
                (FileAttributes)0x40000 | (FileAttributes)0x400000)) != 0)
                throw new NotSupportedException("링크·정션·클라우드 전용·특수 경로는 지원하지 않습니다.");
        }
    }
    private ScanResult Scan(string[] inputs, CancellationToken token, int limit)
    {
        var found = new Dictionary<string, StorageItem>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(inputs.Reverse());
        bool limited = false;
        while (pending.TryPop(out var raw))
        {
            if (token.IsCancellationRequested) return Result(true);
            if (found.Count >= limit) { limited = true; break; }
            string path = raw;
            try
            {
                path = Normalize(raw);
                if (found.ContainsKey(path)) continue;
                Validate(path);
                bool directory = (reader.Attributes(path) & FileAttributes.Directory) != 0;
                found[path] = new(path, directory);
                if (!directory) continue;
                try
                {
                    // Enumeration is streamed and bounded; never materialize an unbounded directory.
                    foreach (var child in reader.Children(path))
                    {
                        if (token.IsCancellationRequested) return Result(true);
                        if (pending.Count + found.Count >= limit) { limited = true; break; }
                        pending.Push(child);
                    }
                }
                catch (Exception ex) when (Expected(ex)) { found[path] = new(path, true, "일부 내부 항목 미조회: " + Explain(ex)); }
            }
            catch (Exception ex) when (Expected(ex)) { found[path] = new(path, false, Explain(ex)); }
        }
        return Result(false);
        ScanResult Result(bool cancelled) => new(found.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Path, StringComparer.Ordinal).ToArray(), cancelled, limited);
    }
    public static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    private static string Explain(Exception ex) => ex switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => "접근 권한이 없습니다.",
        FileNotFoundException or DirectoryNotFoundException => "원본을 찾을 수 없습니다.",
        IOException => "원본을 읽을 수 없습니다. 연결·사용 상태를 확인하세요.",
        _ => ex.Message
    };
}
public sealed class StorageSession
{
    private readonly Dictionary<string, StorageItem> items = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<StorageItem> Items => items.Values.OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    public void Add(ScanResult result)
    {
        if (result.Cancelled || result.Limited) throw new InvalidOperationException("취소/제한된 조회는 등록하지 않습니다. 더 작은 범위를 선택하세요.");
        foreach (var item in result.Items.Where(x => x.Accessible)) items[item.Path] = item;
    }
}
