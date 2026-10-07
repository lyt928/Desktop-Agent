using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed record RefreshResult(bool Cancelled, bool Limited, int Added, int Attention, DateTime CheckedUtc, string Summary);
public sealed class RelinkPreview
{
    internal RelinkPreview(StorageItem original, string target, ScanResult scan, long revision, int conflicts, string categories, string targetCategories)
    { Original = original; Target = target; Scan = scan; Revision = revision; Conflicts = conflicts; Categories = categories; TargetCategories = targetCategories; }
    public StorageItem Original { get; }
    public string Target { get; }
    internal ScanResult Scan { get; }
    internal long Revision { get; }
    public int Conflicts { get; }
    public string Categories { get; }
    public string TargetCategories { get; }
    public string Summary => $"기존 경로: {Original.Path}\n선택한 새 경로: {Target}\n유지할 분류: {Categories}\n대상과 겹친 등록 {Conflicts}개 · 기존 대상 분류: {TargetCategories}\n" +
        (Original.IsDirectory ? "선택 폴더의 상대 경로로 하위 연결·별도 등록·제외 정보를 유지합니다. 없는 하위 항목은 확인 필요로 남깁니다.\n" : "이 자료의 분류 연결을 새 경로로 옮깁니다.\n") +
        "겹친 경로는 한 번만 표시하고 기존 대상의 분류·등록 관계도 유지합니다. 이전 경로는 자동 재등록하지 않습니다. 원본 파일은 변경하지 않습니다.";
}

public sealed partial class StorageSession
{
    public async Task<RefreshResult> RefreshAsync(StorageScanner scanner, CancellationToken token, int limit = 10000)
    {
        DateTime checkedUtc = DateTime.UtcNow;
        RefreshResult result = new(false, false, 0, 0, checkedUtc, "등록 자료가 없습니다.");
        try
        {
            await MutateAsync(async next =>
            {
                if (next.Registrations.Count == 0) { next.LastRefreshUtc = checkedUtc; next.RefreshSummary = result.Summary; return; }
                var scan = await scanner.ScanAsync(next.Registrations.Select(r => r.Root).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), token, limit);
                if (scan.Cancelled) throw new OperationCanceledException(token);
                var known = scan.Items.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
                var before = Items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var r in next.Registrations)
                {
                    var merged = new Dictionary<string, StorageItem>(StringComparer.OrdinalIgnoreCase);
                    foreach (var old in r.Members)
                    {
                        if (known.TryGetValue(old.Path, out var observed))
                        {
                            merged[old.Path] = observed.Accessible ? observed : old with { Reason = "원본 확인 필요 · " + observed.Reason };
                            continue;
                        }
                        var blocked = scan.Items.FirstOrDefault(i => !i.Accessible && Within(old.Path, i.Path));
                        string reason = blocked is not null ? "미조회 범위 · " + blocked.Reason : scan.Limited ? "조회 한도로 미조회 · 마지막 정보를 유지합니다." : "이전 경로에서 원본을 찾지 못했습니다. 이동·삭제·연결 상태를 확인하세요.";
                        merged[old.Path] = old with { Reason = "원본 확인 필요 · " + reason };
                    }
                    foreach (var item in scan.Items.Where(i => Within(i.Path, r.Root)))
                        if (!merged.ContainsKey(item.Path)) merged[item.Path] = item;
                    r.Members = merged.Values.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
                }
                var visible = next.Registrations.SelectMany(r => r.Members.Where(i => !next.Exclusions.Any(e => Within(i.Path, e) && !(!Same(r.Root, e) && Within(r.Root, e))))).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
                int added = visible.Count(i => !before.Contains(i.Path)), attention = visible.Count(i => !i.Accessible);
                string summary = $"갱신 확인 · 새 항목 {added}개 / 원본 확인 필요 {attention}개" + (scan.Limited ? " · 조회 한도 초과, 미조회 범위는 마지막 정보를 유지했습니다." : ". 확인 불가 항목은 삭제하지 않았습니다.");
                next.LastRefreshUtc = checkedUtc; next.RefreshSummary = summary;
                result = new(false, scan.Limited, added, attention, checkedUtc, summary);
            }, token);
            return result;
        }
        catch (OperationCanceledException) { return new(true, false, 0, 0, checkedUtc, "갱신 취소 · 조회 결과를 적용하지 않았습니다. 마지막 등록 정보를 유지합니다."); }
    }
    public async Task<RelinkPreview> PreviewRelinkAsync(StorageItem original, string target, StorageScanner scanner, CancellationToken token)
    {
        target = StorageScanner.Normalize(target);
        if (Within(target, original.Path) || Within(original.Path, target)) throw new InvalidOperationException("기존 경로와 같거나 서로 포함하는 위치는 연결 대상이 될 수 없습니다. 원래 위치가 복원됐다면 새로고침하세요.");
        var current = Items.FirstOrDefault(i => Same(i.Path, original.Path)) ?? throw new InvalidOperationException("등록된 자료를 선택하세요.");
        long expectedRevision = revision;
        var scan = await scanner.ScanAsync(new[] { target }, token);
        ValidateTarget(current, target, scan, token);
        if (revision != expectedRevision) throw new InvalidOperationException("등록 정보가 변경되었습니다. 새 위치를 다시 확인하세요.");
        var conflicts = data.Registrations.Where(r => Within(r.Root, target) || Within(target, r.Root)).ToArray();
        string targetCategories = string.Join(", ", data.Categories.Where(c => conflicts.Any(r => r.Categories.Contains(c.Id))).Select(c => c.Name));
        string sourceCategories = string.Join(" / ", Items.Where(i => Within(i.Path, current.Path)).Select(i => CategoryNames(i.Path)).Distinct());
        return new(current, target, scan, expectedRevision, conflicts.Length, sourceCategories, targetCategories.Length == 0 ? "없음" : targetCategories);
    }
    private static void ValidateTarget(StorageItem original, string target, ScanResult scan, CancellationToken token)
    {
        if (scan.Cancelled) throw new OperationCanceledException(token);
        if (scan.Limited || scan.Items.Any(i => !i.Accessible)) throw new IOException("선택한 새 위치를 모두 확인할 수 없습니다. 제외 사유/범위를 확인하고 다시 선택하세요.");
        var root = scan.Items.SingleOrDefault(i => Same(i.Path, target));
        if (root is null || root.IsDirectory != original.IsDirectory) throw new InvalidOperationException("기존 자료와 같은 종류의 파일 또는 폴더를 선택하세요.");
    }
    public Task ConfirmRelinkAsync(RelinkPreview preview, StorageScanner scanner, CancellationToken token, bool allowMerge = false) => MutateAsync(async next =>
    {
        if (preview.Revision != revision) throw new InvalidOperationException("등록 정보가 변경되어 미리보기가 만료됐습니다. 다시 선택하세요.");
        if (preview.Conflicts > 0 && !allowMerge) throw new InvalidOperationException("겹친 등록과 분류를 확인하고 연결 병합에 동의하세요.");
        var scan = await scanner.ScanAsync(new[] { preview.Target }, token);
        ValidateTarget(preview.Original, preview.Target, scan, token);
        if (!scan.Items.SequenceEqual(preview.Scan.Items)) throw new InvalidOperationException("새 위치의 내용이 미리보기 이후 변경됐습니다. 다시 확인하세요.");
        string oldRoot = preview.Original.Path, target = preview.Target;
        string Map(string path) => Same(path, oldRoot) ? target : Path.Combine(target, Path.GetRelativePath(oldRoot, path));
        var relocated = new List<StorageRegistration>();
        foreach (var r in next.Registrations.ToArray())
        {
            var affected = r.Members.Where(i => Within(i.Path, oldRoot)).ToArray();
            if (affected.Length == 0) continue;
            bool whole = Within(r.Root, oldRoot);
            string newRoot = whole ? Map(r.Root) : target;
            var members = affected.Select(i => i with { Path = Map(i.Path), Reason = "원본 확인 필요 · 선택한 새 폴더에서 이 하위 항목을 확인하지 못했습니다." })
                .Concat(scan.Items.Where(i => Within(i.Path, newRoot))).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var exclusions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in r.CategoryExclusions)
            {
                string? mapped = Within(e.Key, oldRoot) ? Map(e.Key) : Within(oldRoot, e.Key) ? target : null;
                if (mapped is not null)
                    exclusions[mapped] = (exclusions.TryGetValue(mapped, out var existing) ? existing : new List<string>()).Concat(e.Value).Distinct().ToList();
            }
            relocated.Add(new() { Root = newRoot, Members = members, Categories = r.Categories.ToList(), CategoryExclusions = exclusions });
            if (whole) next.Registrations.Remove(r);
            else r.Members.RemoveAll(i => Within(i.Path, oldRoot));
        }
        // Keep separate provenance when a destination was already registered: queries union the links.
        next.Registrations.AddRange(relocated);
        var observed = scan.Items.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var r in next.Registrations)
            r.Members = r.Members.Select(i => observed.TryGetValue(i.Path, out var fresh) ? fresh : i).ToList();
        foreach (string excluded in next.Exclusions.Where(e => Within(e, oldRoot)).ToArray())
            if (!next.Exclusions.Any(e => Same(e, Map(excluded)))) next.Exclusions.Add(Map(excluded));
        if (!next.Exclusions.Any(e => Same(e, oldRoot))) next.Exclusions.Add(oldRoot);
        next.Exclusions.RemoveAll(e => Same(e, target)); // Explicit user reconnection restores this selected root.
    }, token);
}
