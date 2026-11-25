using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Appearance;
using DesktopAgent.Features.ClipboardShelf;

namespace DesktopAgent.Features.FileOrganization;

public enum StorageTab { Files, Text }

// 펫 창고 frame (docs/features/menu-redesign.md 7-4a): the shared tabbed-window frame with 파일 | 글.
// 파일 is drawn in WPF (StorageWindow.Files.cs, 7-4b); 글 is the former 클립보드 서랍 window (ClipboardShelfView).
public sealed partial class StorageWindow
{
    private readonly WorkspaceFrame frame = new([("파일", "archive"), ("글", "inbox")]);
    private readonly Grid fileSurface = new();
    private readonly ClipboardShelfView textView = new();
    private readonly Button addFiles = new() { Content = "자료 추가" };
    private StorageTab tab;
    private bool workspaceReady;

    private void BuildWorkspace()
    {
        addFiles.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        UiPart.SetIcon(addFiles, "plus");
        System.Windows.Automation.AutomationProperties.SetName(addFiles, "자료 추가");
        // Enabled only while no scan, result or relink check is open (the former page's '자료 추가' rule).
        addFiles.Click += (_, _) => { if (files.IsEnabled) PickFiles(); };

        textView.Owner = () => this;
        textView.DetailRequested = content => { if (tab == StorageTab.Text) frame.ShowDetail(content); };
        textView.StatusChanged = (kind, text, actionText, action) => { if (tab == StorageTab.Text) frame.SetStatus(kind, text, actionText, action); };
        textView.NoteChanged = text => { if (tab == StorageTab.Text) frame.SetNote(text); };

        frame.TabRequested += index => SelectTab((StorageTab)index);
        frame.Body = new Grid { Children = { fileSurface, textView } };
        Content = frame;
        // The 글 tab reads its list again when the window comes forward (the 파일 tab keeps its refresh on open).
        Activated += async (_, _) => { if (tab == StorageTab.Text && IsLoaded) await textView.OnShownAsync(); };
        workspaceReady = true;
        ShowTab(true);
    }

    /// <summary>Switches the visible tab (menu entries, drop window).</summary>
    internal void SelectTab(StorageTab value)
    {
        bool changed = value != tab;
        tab = value;
        if (!workspaceReady) return;
        ShowTab(changed);
    }

    private void ShowTab(bool changed)
    {
        frame.CheckTab((int)tab);
        bool text = tab == StorageTab.Text;
        fileSurface.Visibility = text ? Visibility.Collapsed : Visibility.Visible;
        textView.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        frame.SetTools(text ? textView.Tools : filesTools);
        frame.SetActions(text ? textView.Primary : addFiles);
        // Each tab owns the detail panel and status line while it is shown.
        frame.ShowDetail(null); frame.SetStatus(null, null); frame.SetNote(null); frame.SetStatusToolTip(null);
        if (text)
        {
            textView.Replay();
            if (changed && IsLoaded) _ = textView.OnShownAsync();
        }
        else { renderedDetailKey = null; RenderFilesNow(); }
    }
}
