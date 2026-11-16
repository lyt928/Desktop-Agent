using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow
{
    private readonly HashSet<string> selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? primaryPath, anchorPath;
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

    // A new view (category, format, folder, sort, filter or the shown items changed) starts a new selection scope;
    // within one view a refresh keeps the selected items that are still shown.
    private void SyncSelection()
    {
        string context = string.Join('\0', new[] { Category, Format, currentFolder, sortFilter.SelectedItem as string, attentionOnly ? "attention" : "" });
        if (context != selectionContext)
        {
            selectionContext = context; selectionScope = Guid.NewGuid().ToString("N"); selectedPaths.Clear(); primaryPath = anchorPath = null;
            return;
        }
        var shown = visibleItems.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selectedPaths.RemoveWhere(p => !shown.Contains(p)) > 0) selectionScope = Guid.NewGuid().ToString("N");
    }

    // Selection changes made by the grid (click, Ctrl/Shift, rectangle, Ctrl+A, keys).
    private void SetSelection(IEnumerable<string> paths, string? primary)
    {
        selectedPaths.Clear(); selectedPaths.UnionWith(paths);
        primaryPath = primary is not null && selectedPaths.Contains(primary) ? primary : selectedPaths.FirstOrDefault();
        selectionScope = Guid.NewGuid().ToString("N");
        SelectionChanged();
    }

    private bool PreviewRemoval()
    {
        if (selectedPaths.Count == 0) return false;
        removalPreview = selectedPaths.ToArray(); removalScope = selectionScope;
        return true;
    }

    private async Task ConfirmRemovalAsync()
    {
        if (removalScope != selectionScope || removalPreview.Length == 0 || !selectedPaths.SetEquals(removalPreview))
        { Report(StoragePhase.Failed, "선택이 바뀜 · 다시 선택"); return; }
        using var operation = operations.Begin();
        Report(StoragePhase.Saving, "등록 해제 중"); Refresh();
        try
        {
            await session.UnregisterManyAsync(removalPreview);
            Report(StoragePhase.Updated, $"{removalPreview.Length}개 등록 해제됨 · 원본 그대로");
            selectedPaths.Clear(); removalPreview = []; removalScope = null;
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 등록과 선택 유지", detail: ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
}
