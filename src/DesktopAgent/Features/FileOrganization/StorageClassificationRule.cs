using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed record ClassificationPreview(long Revision, string Extension, StorageCategory Category,
    IReadOnlyList<StorageItem> Targets, IReadOnlyList<StorageItem> Excluded, int AlreadyAssigned);

public sealed partial class StorageSession
{
    public async Task<ClassificationPreview> PreviewClassificationAsync(string extension, string categoryId)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(extension, @"^\.[a-zA-Z0-9]{1,16}$"))
            throw new ArgumentException("올바른 확장자를 입력하세요.");
        await gate.WaitAsync();
        try
        {
            if (LoadError is not null) throw new IOException(LoadError);
            var category = data.Categories.SingleOrDefault(c => c.Id == categoryId) ?? throw new IOException("분류가 변경/삭제되었습니다. 다시 선택하세요.");
            var matching = Query().Where(i => !i.IsDirectory && Path.GetExtension(i.Path).Equals(extension, StringComparison.OrdinalIgnoreCase)).ToArray();
            var targets = new List<StorageItem>(); var excluded = new List<StorageItem>(); int assigned = 0;
            await Task.Run(() =>
            {
                var scanner = new StorageScanner();
                foreach (var item in matching)
                {
                    if (!item.Accessible) { excluded.Add(item); continue; }
                    try
                    {
                        scanner.Validate(item.Path);
                        if ((File.GetAttributes(item.Path) & FileAttributes.Directory) != 0) throw new IOException("파일이 폴더로 변경되었습니다.");
                        if (data.Registrations.Any(r => r.Members.Any(m => Same(m.Path, item.Path) && Included(r, m) && Classes(r, m).Contains(categoryId)))) assigned++;
                        else targets.Add(item);
                    }
                    catch (Exception ex) when (StorageScanner.Expected(ex)) { excluded.Add(item with { Reason = "접근/경로 확인 필요: " + ex.Message }); }
                }
            });
            return new(revision, extension.ToLowerInvariant(), category, targets, excluded, assigned);
        }
        finally { gate.Release(); }
    }

    public Task ApplyClassificationAsync(ClassificationPreview preview) => MutateAsync(async next =>
    {
        // Revision belongs to this shared session; the preview is never a general-purpose path input.
        if (revision != preview.Revision || !next.Categories.Contains(preview.Category)) throw new IOException("창고 상태가 바뀌었습니다. 미리보기를 다시 확인하세요.");
        var current = Query().ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            var scanner = new StorageScanner();
            foreach (var item in preview.Targets)
            {
                if (!current.TryGetValue(item.Path, out var registered) || registered != item || !registered.Accessible || registered.IsDirectory ||
                    !Path.GetExtension(item.Path).Equals(preview.Extension, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("등록 범위나 미리보기 항목이 변경되었습니다.");
                scanner.Validate(item.Path);
                if ((File.GetAttributes(item.Path) & FileAttributes.Directory) != 0) throw new IOException("대상 파일이 변경되었습니다. 미리보기를 다시 확인하세요.");
                var registration = next.Registrations.SingleOrDefault(r => Same(r.Root, item.Path));
                if (registration is null) { registration = new() { Root = item.Path, Members = new() { registered } }; next.Registrations.Add(registration); }
                if (!registration.Categories.Contains(preview.Category.Id)) registration.Categories.Add(preview.Category.Id);
                foreach (var exclusions in registration.CategoryExclusions.Values) exclusions.Remove(preview.Category.Id);
            }
        });
    });
}
