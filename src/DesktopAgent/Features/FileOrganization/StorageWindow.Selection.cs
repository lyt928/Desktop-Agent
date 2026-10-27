using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow
{
    private readonly HashSet<string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string selectionContext = "", selectionScope = Guid.NewGuid().ToString("N");
    private string[] removalPreview = [];
    private string? removalScope;

    private static IReadOnlyList<StorageItem> TopLevelItems(IReadOnlyList<StorageItem> items)
    {
        var folders = items.Where(i => i.IsDirectory).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return items.Where(item =>
        {
            for (string? parent = ParentPath(item.Path); !string.IsNullOrEmpty(parent); parent = ParentPath(parent))
                if (folders.Contains(parent)) return false;
            return true;
        }).ToArray();
    }

    private void BrowseParent()
    {
        string? parent = currentFolder is null ? null : ParentPath(currentFolder);
        Browse(parent is not null && session.Items.Any(i => i.IsDirectory && StorageSession.Same(i.Path, parent)) ? parent : null);
    }

    private void SyncSelection()
    {
        var pageItems = visibleItems.Skip(page * PageSize).Take(PageSize).Select(i => i.Path).ToArray();
        string context = string.Join('\0', new[] { Category, Format, currentFolder, sortFilter.SelectedItem as string, page.ToString() }.Concat(pageItems));
        if (context == selectionContext) return;
        selectionContext = context; selectionScope = Guid.NewGuid().ToString("N"); selectedPaths.Clear();
    }

    private bool SelectMany(string[] paths, string? scope)
    {
        if (scope != selectionScope || paths.Length > PageSize) return false;
        var pageItems = visibleItems.Skip(page * PageSize).Take(PageSize).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Any(p => !pageItems.Contains(p))) return false;
        selectedPaths.Clear(); selectedPaths.UnionWith(paths);
        list.SelectedItem = list.Items.OfType<InventorySlot>().FirstOrDefault(s => s.Item is not null && selectedPaths.Contains(s.Item.Path));
        return true;
    }

    private void PreviewRemoval()
    {
        if (selectedPaths.Count == 0) return;
        removalPreview = selectedPaths.ToArray(); removalScope = selectionScope;
        confirmation = "unregister-many"; popupKind = "confirm";
    }

    private async Task ConfirmRemovalAsync()
    {
        if (removalScope != selectionScope || removalPreview.Length == 0 || !selectedPaths.SetEquals(removalPreview))
        { Report(StoragePhase.Failed, "선택 범위가 바뀌었습니다. 다시 선택해 주세요."); return; }
        using var operation = operations.Begin();
        Report(StoragePhase.Saving, "선택한 자료의 창고 등록을 해제하는 중…"); Refresh();
        try
        {
            await session.UnregisterManyAsync(removalPreview);
            Report(StoragePhase.Updated, $"{removalPreview.Length}개 항목의 창고 등록을 해제했습니다. 원본은 그대로입니다.");
            selectedPaths.Clear(); removalPreview = []; removalScope = null; confirmation = null; popupKind = null;
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 등록과 선택을 유지했습니다. " + ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
}
