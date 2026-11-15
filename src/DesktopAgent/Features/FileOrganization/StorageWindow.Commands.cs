using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow
{
    // Command/state objects drive the enabled rules (unchanged); the 파일 tab (StorageWindow.Files.cs) reads them.
    private readonly ComboBox sortFilter = new();
    public Func<string[]?>? FilePicker { get; set; }
    public Func<StorageItem,string?>? RelinkPicker { get; set; }

    public StorageWindow(StorageSession session, StorageScanner? scanner = null, StorageFeedback? feedback = null,
        Action<ProcessStartInfo>? launch = null)
    {
        this.session = session; this.scanner = scanner ?? new StorageScanner(); this.launch = launch;
        Feedback = feedback ?? new StorageFeedback(); NameScope.SetNameScope(this, new NameScope());
        // 7-4a: the shared product frame (title bar · pin · minimize · maximize · close), same size rules as 계획.
        Title = "펫 창고"; Width = 1040; Height = Math.Min(680, SystemParameters.WorkArea.Height);
        MinWidth = 720; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize; ShowPinButton = true; ShowInTaskbar = true;
        files = Command("AddFiles",PickFiles); folders = Command("AddFolders",PickFolders);
        refreshSources = Command("RefreshSources",()=>_ = RefreshSourcesAsync());
        all = Command("AllItems",()=>Browse(null)); up = Command("ParentFolder",BrowseParent);
        open = Command("OpenOriginal",()=>_ = OpenSelectedAsync(false)); reveal = Command("RevealOriginal",()=>_ = OpenSelectedAsync(true));
        relink = Command("RelinkSource",PickRelink); applyRelink = Command("ApplyRelink",()=>_ = ApplyRelinkAsync()); cancelRelink = Command("CancelRelink",CancelRelink);
        cancel = Command("CancelScan",()=>operations.Cancel()); accept = Command("AcceptScan",()=>_ = AcceptPendingAsync()); discard = Command("DiscardScan",DiscardPending);
        RegisterName("CategoryFilter",categoryFilter); RegisterName("FormatFilter",formatFilter); RegisterName("SortFilter",sortFilter);
        RegisterName("CategoryName",categoryName); RegisterName("AssignmentCategory",assignment);
        mutationControls.Add(categoryName); mutationControls.Add(assignment);
        mutationControls.Add(Command("CreateCategory",()=>_ = ChangeAsync(()=>session.CreateCategoryAsync(categoryName.Text))));
        mutationControls.Add(Command("RenameCategory",()=>_ = ChangeAsync(()=>session.RenameCategoryAsync(RequireCategory(),categoryName.Text))));
        mutationControls.Add(Command("AssignCategory",()=>_ = ChangeSelectedAsync(i=>session.AssignAsync(i,(assignment.SelectedItem as StorageCategory)?.Id ?? throw new InvalidOperationException("분류 선택 필요")))));
        mutationControls.Add(Command("RemoveCategory",()=>_ = ChangeSelectedAsync(i=>session.RemoveCategoryAsync(i,RequireCategory()))));
        formatFilter.ItemsSource = new[] { "구조", "전체 파일", "PDF", "Word", "이미지", "폴더", "기타" }; formatFilter.SelectedIndex = 0;
        sortFilter.ItemsSource = new[] { "이름순", "최근 추가순", "파일 형식순" }; sortFilter.SelectedIndex = 0;
        ReloadCategories();
        categoryFilter.SelectionChanged += (_,_)=>Browse(null); formatFilter.SelectionChanged += (_,_)=>Browse(null); sortFilter.SelectionChanged += (_,_)=>Browse(currentFolder);
        status.Text = "";
        BuildFilesTab(); BuildWorkspace(); Refresh();
        AllowDrop = true;
        DragOver += (_,e)=>{ e.Effects = !IsBusy&&!HasPreview&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Link:DragDropEffects.None; e.Handled=true; };
        // Files dropped on the 글 tab still go to the files (the 파일 tab opens first).
        Drop += async (_,e)=>{e.Handled=true;if(e.Data.GetData(DataFormats.FileDrop) is string[] paths){SelectTab(StorageTab.Files);await ImportAsync(paths);}};
        // Esc after the focused part had its turn (inline name boxes, the grid's own steps): one step back, then hide.
        KeyDown += (_,e)=>{
            if(e.Key!=Key.Escape||e.Handled)return;
            e.Handled=true;
            bool stepped=tab==StorageTab.Text?textView.HandleEscape():FilesEscape();
            if(!stepped)HideWithMotion();};
        Closing += (_,e)=>{if(!AllowClose){e.Cancel=true;HideWithMotion();}else operations.Cancel();};
    }
    private Button Command(string name,Action action)
    {
        var command = new Button { Name = name }; RegisterName(name,command); command.Click += (_,_)=>action(); return command;
    }
    private void DiscardPending() { pending=null;scope.Text="";Report(StoragePhase.Discarded,"등록 안 함");Refresh(); }
    private void RefreshPresentation() { sortFilter.IsEnabled=!IsBusy&&!HasPreview;addFiles.IsEnabled=files.IsEnabled;RenderFiles(); }
    private IReadOnlyList<StorageItem> SortItems(IReadOnlyList<StorageItem> items)
    {
        return ((sortFilter.SelectedItem as string) switch {
            "최근 추가순" => items.OrderByDescending(i=>session.AddedAt(i.Path)??DateTime.MinValue).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase),
            "파일 형식순" => items.OrderBy(i=>TypeOf(i),StringComparer.CurrentCultureIgnoreCase).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase),
            _ => items.OrderBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase)
        }).ThenBy(i=>i.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string TypeOf(StorageItem item)
    {
        if(item.IsDirectory)return "폴더";
        string extension=System.IO.Path.GetExtension(item.Path).ToLowerInvariant();
        return extension==".pdf"?"PDF":extension is ".doc" or ".docx"?"Word":
            extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".ico" or ".svg"?"이미지":"기타";
    }
}
