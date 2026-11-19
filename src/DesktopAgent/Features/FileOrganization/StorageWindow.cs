using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DesktopAgent.Features.FileOrganization;

// 펫 창고 (docs/features/menu-redesign.md 7-4a frame, 7-4b 파일 tab in WPF). Storage, scanning, categories, unregistering,
// relinking and operation state are unchanged; StorageWindow.Files.cs draws the tab and calls the methods below.
public sealed partial class StorageWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly StorageSession session;
    private readonly StorageScanner scanner;
    public StorageFeedback Feedback { get; }
    private readonly ComboBox categoryFilter = new() { DisplayMemberPath = "Name" };
    private readonly ComboBox formatFilter = new();
    private readonly ComboBox assignment = new() { DisplayMemberPath = "Name" };
    private readonly TextBox categoryName = new();
    private readonly List<Control> mutationControls = new();
    private readonly StorageOperationState operations = new();

    private string? pendingCategory;
    private readonly Action<System.Diagnostics.ProcessStartInfo>? launch;
    private string[] pendingRoots = Array.Empty<string>();
    private string? Category => (categoryFilter.SelectedItem as StorageCategory)?.Id;
    private string Format => formatFilter.SelectedItem as string ?? "구조";
    private readonly TextBlock status = new();
    private readonly TextBlock scope = new();
    private readonly Button files, folders, accept, discard, cancel, open, reveal, all, up;
    private IReadOnlyList<StorageItem> visibleItems = Array.Empty<StorageItem>();

    private ScanResult? pending;
    private string? currentFolder;
    /// <summary>'원본 확인 필요 N개 [확인]': only the items whose original is missing, across categories and folders.</summary>
    private bool attentionOnly;
    public bool IsBusy => operations.IsBusy;
    public ScanResult? Pending => pending;
    public string StatusText => status.Text;
    public IReadOnlyList<StorageItem> VisibleItems => visibleItems;
    public bool AllowClose { get; set; }
    public Task Initialization { get; set; } = Task.CompletedTask;
    internal void SetSuspended(bool value) => operations.IsSuspended = value;
    internal async Task ShutdownAsync()
    {
        operations.IsSuspended = true;
        IsEnabled = false;
        operations.Cancel();
        await Initialization;
        await OpenRefresh;
        await operations.Completion;
        AllowClose = true;
        Close();
    }

    /// <summary>
    /// The storage window hides instead of closing; the close motion starts while it is still visible, then the
    /// window hides without leaving its last frame behind (<see cref="Appearance.ProductWindow.HideClean"/>).
    /// </summary>
    internal void HideWithMotion()
    {
        if (IsVisible) Appearance.WindowMotion.Close(this);
        HideClean();
    }

    /// <summary>Call right before Show(): cancels a transparent hide still waiting, and restores the opacity.</summary>
    internal void PrepareShow() => CancelCleanHide();

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        await Initialization; await OpenRefresh;
        if (operations.IsSuspended) return;
        if (session.LoadError is not null) { Report(StoragePhase.Failed, "저장 정보 읽기 실패 · 변경 잠김", detail: session.LoadError); return; }
        if (IsBusy || HasPreview) { Notice("진행 중인 확인·결과를 끝낸 뒤 다시"); return; }
        var inputs = paths.ToArray(); if (inputs.Length == 0) return;
        await PreviewAsync(inputs);
        if (operations.IsSuspended) return;
        // A cancelled, limited or empty result stays as a result card in the detail panel (등록 재시도 · 결과 닫기).
        if (pending is not { Cancelled: false, Limited: false } result || !result.Items.Any(i => i.Accessible)) { RenderFiles(); return; }
        string select = result.Items.First(i => i.Accessible).Path;
        await AcceptPendingAsync();
        if (pending is not null) { RenderFiles(); return; } // Failed commits retain the exact result.
        attentionOnly = false;
        formatFilter.SelectedItem = "구조"; sortFilter.SelectedItem = "최근 추가순";
        Browse(null); SelectItem(select);
    }

    // Plan-B status (short noun phrase); the long numbers and reasons go to the tooltip.
    private void Report(StoragePhase phase, string message, int available = 0, int excluded = 0, string? detail = null, string? actionText = null, Action? action = null)
    {
        status.Text = message; status.ToolTip = detail;
        statusPhase = phase; statusAction = (actionText, action);
        Feedback.Publish(new(phase, message, available, excluded));
        RenderFiles();
    }

    // A status that is not storage feedback (guards, selection hints).
    private DesktopAgent.Appearance.StatusKind noticeKind;
    private void Notice(string message, DesktopAgent.Appearance.StatusKind kind = DesktopAgent.Appearance.StatusKind.Warning)
    {
        status.Text = message; status.ToolTip = null; statusPhase = null; statusAction = default; noticeKind = kind;
        RenderFiles();
    }

    public async Task PreviewAsync(IEnumerable<string> paths)
    {
        await Initialization;
        await OpenRefresh;
        if (operations.IsSuspended) return;
        if (session.LoadError is not null) { Report(StoragePhase.Failed, "저장 정보 읽기 실패 · 변경 잠김", detail: session.LoadError); return; }
        if (IsBusy || HasPreview) { Notice("진행 중인 확인·결과를 끝낸 뒤 다시"); return; }
        var inputs = paths.ToArray(); pendingRoots = inputs; pendingCategory = Category;
        if (inputs.Length == 0) return;
        using var operation = operations.Begin(cancellable: true);
        scope.Text = string.Join("\n", inputs.Take(4)) + (inputs.Length > 4 ? $"\n외 {inputs.Length - 4}개" : "");
        Report(StoragePhase.Received, $"자료 {inputs.Length}개 접수 · 아직 등록 안 됨", detail: scope.Text);
        Report(StoragePhase.Scanning, "하위 항목 확인 중 · 아직 등록 안 됨", detail: scope.Text, actionText: "조회 취소", action: () => operations.Cancel());
        Refresh();
        try
        {
            pending = await scanner.ScanAsync(inputs, operation.Token);
            int excluded = pending.Items.Count(x => !x.Accessible);
            string message = pending.Cancelled ? "조회 취소됨 · 등록 안 함" :
                pending.Limited ? "조회 한도 10,000개 · 더 작은 폴더 선택 · 등록 안 함" :
                $"확인 결과 · 등록 가능 {pending.Items.Count - excluded}개 · 제외 {excluded}개";
            Report(pending.Cancelled ? StoragePhase.Cancelled : pending.Limited || excluded > 0 ? StoragePhase.Partial : StoragePhase.PreviewReady,
                message, pending.Items.Count - excluded, excluded, detail: scope.Text);
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "조회 실패 · 등록 안 함", detail: ex.Message); }
        finally { operation.Dispose(); currentFolder = null; Refresh(); }
    }
    public async Task InitializeAsync()
    {
        using var operation = operations.Begin(initialization: true);
        try
        {
            Refresh();
            await session.LoadAsync();
            ReloadCategories();
            // Loaded is published for the character but not shown on the status line.
            if (session.LoadError is null) Report(StoragePhase.Loaded, "저장 정보 불러옴");
            else Report(StoragePhase.Failed, "저장 정보 읽기 실패 · 변경 잠김", detail: session.LoadError);
        }
        finally { operation.Dispose(); Refresh(); }
    }
    private string RequireCategory() => !string.IsNullOrEmpty(Category) ? Category : throw new InvalidOperationException("사용자 분류 선택 필요");
    private void ReloadCategories()
    {
        string? selected = Category;
        categoryFilter.ItemsSource = new[] { new StorageCategory(null!, "전체"), new StorageCategory("", "미분류") }.Concat(session.Categories).ToArray();
        categoryFilter.SelectedItem = categoryFilter.Items.Cast<StorageCategory>().FirstOrDefault(c => c.Id == selected) ?? categoryFilter.Items[0];
        assignment.ItemsSource = session.Categories; assignment.SelectedIndex = 0;
        RenderFiles();
    }
    private async Task ChangeSelectedAsync(Func<StorageItem, Task> change)
    {
        if (SelectedItem is StorageItem item) await ChangeAsync(() => change(item));
        else Notice("자료 선택 필요");
    }
    private async Task ChangeAsync(Func<Task> change, string done = "저장됨 · 원본 그대로")
    {
        if (operations.IsSuspended || IsBusy || HasPreview) return;
        using var operation = operations.Begin(); Report(StoragePhase.Saving, "저장 중"); Refresh();
        try { await change(); Report(StoragePhase.Updated, done); ReloadCategories(); }
        catch (InvalidOperationException ex) { Report(StoragePhase.Failed, ex.Message); }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 정보 유지", detail: ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    public async Task AcceptPendingAsync()
    {
        if (operations.IsSuspended || pending is null || pending.Cancelled || pending.Limited || IsBusy) return;
        using var operation = operations.Begin(); Report(StoragePhase.Saving, "등록 중 · 아직 완료 아님"); Refresh();
        try
        {
            int before = session.Items.Count;
            int excluded = pending.Items.Count(x => !x.Accessible);
            string reasons = excluded == 0 ? "" : "제외: " + string.Join("\n", pending.Items.Where(x => !x.Accessible)
                .Select(x => x.Name + " — " + x.Reason).Take(3)) + (excluded > 3 ? $"\n외 {excluded - 3}개" : "");
            await session.RegisterAsync(pending, pendingRoots, pendingCategory);
            int added = session.Items.Count - before;
            Report(StoragePhase.Registered, $"{added}개 등록됨" + (excluded > 0 ? $" · 제외 {excluded}개" : "") + " · 원본 그대로",
                added, excluded, detail: reasons.Length > 0 ? reasons : null);
            pending = null; scope.Text = "";
        }
        catch (Exception ex)
        {
            Report(StoragePhase.Failed, "등록 실패 · 확인 결과 유지", detail: ex.Message, actionText: "다시 시도", action: () => _ = AcceptPendingAsync());
        }
        finally { operation.Dispose(); Refresh(); }
    }
    public void Browse(string? path) { currentFolder = path; Refresh(); }
    public void SelectItem(string path)
    {
        if (!visibleItems.Any(x => StorageSession.Same(x.Path, path))) return;
        selectedPaths.Clear(); selectedPaths.Add(path); primaryPath = path; anchorPath = path;
        SelectionChanged(); ScrollToItem(path);
    }
    private void Refresh()
    {
        var source = pending?.Items ?? (attentionOnly ? session.Items.Where(i => !i.Accessible).ToArray() : session.Query(Category, Format));
        currentSource = source;
        visibleItems = pending is null && attentionOnly ? source :
            currentFolder is null ? (Format is "구조" or "폴더" ? TopLevelItems(source) : source) : source.Where(x =>
            string.Equals(ParentPath(x.Path), currentFolder, StringComparison.OrdinalIgnoreCase)).ToArray();
        visibleItems = SortItems(visibleItems);
        files.IsEnabled = folders.IsEnabled = refreshSources.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        foreach (var control in mutationControls) control.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        categoryFilter.IsEnabled = formatFilter.IsEnabled = !IsBusy && !HasPreview;
        applyRelink.IsEnabled = cancelRelink.IsEnabled = !IsBusy && relinkPreview is not null;
        cancel.IsEnabled = operations.CanCancel;
        accept.IsEnabled = session.LoadError is null && !IsBusy && pending is { Cancelled: false, Limited: false } && pending.Items.Any(x => x.Accessible);
        discard.IsEnabled = !IsBusy && pending is not null;
        all.IsEnabled = up.IsEnabled = !IsBusy;
        SyncSelection(); SelectionChanged(); RefreshPresentation();
    }
    private void SelectionChanged()
    {
        var item = SelectedItem;
        relink.IsEnabled = !IsBusy && !HasPreview && item is { Accessible: false } && session.LoadError is null;
        open.IsEnabled = !IsBusy && item is { Accessible: true } && (item.IsDirectory || StorageOpener.CanOpenDocument(item.Path));
        reveal.IsEnabled = !IsBusy && item is { Accessible: true };
        RenderFiles();
    }
    /// <summary>The selected item shown in the detail panel (the last one clicked when several are selected).</summary>
    private StorageItem? SelectedItem => primaryPath is not null && selectedPaths.Contains(primaryPath)
        ? visibleItems.FirstOrDefault(x => StorageSession.Same(x.Path, primaryPath)) : null;
    private static string? ParentPath(string path)
    {
        try { return System.IO.Path.GetDirectoryName(path); }
        catch (ArgumentException) { return null; }
    }
    private async Task OpenSelectedAsync(bool locationOnly)
    {
        if (SelectedItem is not StorageItem item) return;
        try { await StorageOpener.OpenAsync(item, locationOnly, launch); }
        catch (Exception ex) { Report(StoragePhase.ConnectionRequired, locationOnly ? "원본 폴더 위치 열기 실패" : "원본 열기 실패", detail: ex.Message); }
    }
    private async void PickFiles()
    {
        if (FilePicker is not null) { var selected = FilePicker(); if(selected is not null) await ImportAsync(selected); return; }
        var dialog = new OpenFileDialog { Multiselect = true, Title = "창고에 등록할 파일 선택" };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileNames);
    }
    private async void PickFolders()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "하위 항목을 포함할 폴더 선택" };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FolderNames);
    }
}

public sealed class StorageController
{
    public StorageFeedback Feedback { get; } = new();
    private readonly StorageSession session;
    private readonly StorageScanner? scanner;
    public StorageController(StorageSession? session = null, StorageScanner? scanner = null)
    { this.session = session ?? new(new StorageRepository(StorageRepository.DefaultPath)); this.scanner = scanner; }
    private StorageWindow? window;
    public StorageSession Session => session;
    /// <summary>Opens 펫 창고 on <paramref name="tab"/> (파일 by default), or brings it forward and switches to that tab.</summary>
    public StorageWindow Show(StorageTab tab = StorageTab.Files)
    {
        if (window is null) { window = new StorageWindow(session, scanner, Feedback); window.Initialization = window.InitializeAsync(); }
        window.SelectTab(tab);
        window.PrepareShow();
        window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (window.OpenRefresh.IsCompleted) window.OpenRefresh = window.RefreshAfterOpenAsync();
        window.Activate(); return window;
    }
    public void Shutdown() { if (window is not null) { window.AllowClose = true; window.Close(); } }
    internal void SetSuspended(bool value) => window?.SetSuspended(value);
    internal Task ShutdownAsync() => window?.ShutdownAsync() ?? Task.CompletedTask;
}
