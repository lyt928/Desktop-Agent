using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly StorageSession session;
    private readonly StorageScanner scanner;
    public StorageFeedback Feedback { get; }
    private readonly ComboBox categoryFilter = new() { Width = 130, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 8, 4) };
    private readonly ComboBox formatFilter = new() { Width = 100, Margin = new Thickness(0, 0, 8, 4) };
    private readonly ComboBox assignment = new() { Width = 120, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBox categoryName = new() { Width = 120, Margin = new Thickness(0, 0, 8, 4), ToolTip = "새 분류 이름 또는 변경할 이름" };
    private readonly List<Control> mutationControls = new();
    private readonly StorageOperationState operations = new();

    private string? pendingCategory;
    private readonly Action<System.Diagnostics.ProcessStartInfo>? launch;
    private string[] pendingRoots = Array.Empty<string>();
    private string? Category => (categoryFilter.SelectedItem as StorageCategory)?.Id;
    private string Format => formatFilter.SelectedItem as string ?? "구조";
    private readonly ListBox list = new() { Width = 448, Height = 448, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 56 };
    private readonly TextBlock scope = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock location = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button files, folders, accept, discard, cancel, open, reveal, all, up, previous, next;
    private readonly TextBlock pageLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<StorageItem> visibleItems = Array.Empty<StorageItem>();
    private int page;
    private const int PageSize = 48;

    private ScanResult? pending;
    private string? currentFolder;
    public bool IsBusy => operations.IsBusy;
    public ScanResult? Pending => pending;
    public string StatusText => status.Text;
    public IReadOnlyList<StorageItem> VisibleItems => visibleItems;
    public int SlotCount => list.Items.Count;
    public int CurrentPage => page;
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

    public async Task ImportAsync(IEnumerable<string> paths)
    {
        await Initialization; await OpenRefresh;
        if (operations.IsSuspended) return;
        if (session.LoadError is not null) { Report(StoragePhase.Failed, session.LoadError); return; }
        if (IsBusy || HasPreview) { status.Text = "현재 조회/결과를 먼저 완료하거나 닫아주세요."; return; }
        var inputs = paths.ToArray(); if (inputs.Length == 0) return;
        await PreviewAsync(inputs);
        if (operations.IsSuspended) return;
        if (pending is not { Cancelled: false, Limited: false } result || !result.Items.Any(i => i.Accessible)) { popupKind="operation";PublishStorage();return; }
        string select = result.Items.First(i => i.Accessible).Path;
        await AcceptPendingAsync();
        if (pending is not null) { popupKind="operation";PublishStorage();return; } // Failed commits retain the exact result.
        if (popupKind=="operation") popupKind=null;
        formatFilter.SelectedItem = "구조"; sortFilter.SelectedItem = "최근 추가순";
        Browse(null); SelectItem(select);
    }

    private void Report(StoragePhase phase, string message, int available = 0, int excluded = 0)
    {
        status.Text = message; status.ToolTip = message;
        Feedback.Publish(new(phase, message, available, excluded));
        PublishStorage();
    }
    public async Task PreviewAsync(IEnumerable<string> paths)
    {
        await Initialization;
        await OpenRefresh;
        if (operations.IsSuspended) return;
        if (session.LoadError is not null) { Report(StoragePhase.Failed, session.LoadError); return; }
        if (IsBusy || HasPreview) { status.Text = "현재 조회/결과를 먼저 등록하거나 닫아주세요."; return; }
        var inputs = paths.ToArray(); pendingRoots = inputs; pendingCategory = Category;
        if (inputs.Length == 0) return;
        using var operation = operations.Begin(cancellable: true);
        scope.Text = "접수 범위: " + string.Join(" / ", inputs.Take(4)) + (inputs.Length > 4 ? $" 외 {inputs.Length - 4}개" : "");
        Report(StoragePhase.Received, $"자료 {inputs.Length}개 경로를 접수했습니다. 아직 등록되지 않았습니다.");
        Report(StoragePhase.Scanning, "접수했습니다. 하위 항목을 확인 중입니다. 아직 등록되지 않았습니다.");
        Refresh();
        try
        {
            pending = await scanner.ScanAsync(inputs, operation.Token);
            int excluded = pending.Items.Count(x => !x.Accessible);
            string message = pending.Cancelled ? "조회 취소됨 · 아래는 확인한 일부입니다. 등록하지 않았습니다." :
                pending.Limited ? "조회 한도 10,000개에 도달했습니다. 미조회 범위가 있으므로 더 작은 폴더를 선택하세요. 등록하지 않았습니다." :
                $"확인 결과 · 등록 가능 {pending.Items.Count - excluded}개 / 제외·확인 필요 {excluded}개. 아래 경로와 이유를 확인하세요.";
            Report(pending.Cancelled ? StoragePhase.Cancelled : pending.Limited || excluded > 0 ? StoragePhase.Partial : StoragePhase.PreviewReady,
                message, pending.Items.Count - excluded, excluded);
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "조회 실패 · 등록하지 않았습니다. " + ex.Message); }
        finally { operation.Dispose(); currentFolder = null; page = 0; Refresh(); }
    }
    public async Task InitializeAsync()
    {
        using var operation = operations.Begin(initialization: true);
        try
        {
            Refresh();
            await session.LoadAsync();
            ReloadCategories();
            Report(session.LoadError is null ? StoragePhase.Loaded : StoragePhase.Failed, session.LoadError ?? "로컬 저장 정보를 불러왔습니다.");
        }
        finally { operation.Dispose(); Refresh(); }
    }
    private string RequireCategory() => !string.IsNullOrEmpty(Category) ? Category : throw new InvalidOperationException("전체·미분류 대신 사용자 분류를 선택하세요.");
    private void ReloadCategories()
    {
        string? selected = Category;
        categoryFilter.ItemsSource = new[] { new StorageCategory(null!, "전체"), new StorageCategory("", "미분류") }.Concat(session.Categories).ToArray();
        categoryFilter.SelectedItem = categoryFilter.Items.Cast<StorageCategory>().FirstOrDefault(c => c.Id == selected) ?? categoryFilter.Items[0];
        assignment.ItemsSource = session.Categories; assignment.SelectedIndex = 0;
        RenderCategoryTabs();
    }
    private async Task ChangeSelectedAsync(Func<StorageItem, Task> change)
    {
        if (SelectedItem is StorageItem item) await ChangeAsync(() => change(item));
        else status.Text = "등록된 항목을 먼저 선택하세요.";
    }
    private async Task ChangeAsync(Func<Task> change)
    {
        if (operations.IsSuspended || IsBusy || HasPreview) return;
        using var operation = operations.Begin(); Report(StoragePhase.Saving, "로컬 저장 중…"); Refresh();
        try { await change(); Report(StoragePhase.Updated, "로컬 저장 완료 · 등록 정보 변경됨 · 원본은 그대로입니다."); ReloadCategories(); }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 등록 정보를 유지했습니다. " + ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    public async Task AcceptPendingAsync()
    {
        if (operations.IsSuspended || pending is null || pending.Cancelled || pending.Limited || IsBusy) return;
        using var operation = operations.Begin(); Report(StoragePhase.Saving, "로컬 저장 중… 아직 등록 완료가 아닙니다."); Refresh();
        try
        {
            int before = session.Items.Count;
            int excluded = pending.Items.Count(x => !x.Accessible);
            string excludedReasons = excluded == 0 ? "" : "\n제외 이유: " + string.Join(" / ", pending.Items.Where(x => !x.Accessible)
                .Select(x => x.Name + " — " + x.Reason).Take(3)) + (excluded > 3 ? $" 외 {excluded - 3}개" : "");
            await session.RegisterAsync(pending, pendingRoots, pendingCategory);
            Report(StoragePhase.Registered, $"로컬 저장 완료 · 창고에 등록됨 · {session.Items.Count - before}개 추가 / 제외 {excluded}개. 원본은 그대로입니다." + excludedReasons, session.Items.Count - before, excluded);
            pending = null; scope.Text = "";
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 등록과 확인 결과를 유지했습니다. " + ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    public void Browse(string? path) { currentFolder = path; page = 0; Refresh(); }
    public void SelectItem(string path)
    {
        int index = visibleItems.ToList().FindIndex(x => x.Path == path);
        if (index < 0) return;
        page = index / PageSize; RefreshSlots();
        selectedPaths.Clear(); selectedPaths.Add(path);
        list.SelectedItem = list.Items.OfType<InventorySlot>().First(x => x.Item?.Path == path);
    }
    private void Refresh()
    {
        var source = pending?.Items ?? session.Query(Category, Format);
        visibleItems = currentFolder is null ? (Format is "구조" or "폴더" ? TopLevelItems(source) : source) : source.Where(x =>
            string.Equals(ParentPath(x.Path), currentFolder, StringComparison.OrdinalIgnoreCase)).ToArray();
        visibleItems = SortItems(visibleItems);
        location.Text = currentFolder is null ? (Format is "구조" or "폴더" ? "전체 목록 · 폴더를 두 번 누르면 내부를 탐색합니다." : "하위 파일 모아보기 · " + Format) : "현재 폴더: " + currentFolder;
        files.IsEnabled = folders.IsEnabled = refreshSources.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        foreach (var control in mutationControls) control.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        categoryFilter.IsEnabled = formatFilter.IsEnabled = !IsBusy && !HasPreview;
        applyRelink.Visibility = cancelRelink.Visibility = relinkPreview is null ? Visibility.Collapsed : Visibility.Visible;
        applyRelink.IsEnabled = cancelRelink.IsEnabled = !IsBusy && relinkPreview is not null;
        cancel.IsEnabled = operations.CanCancel;
        accept.IsEnabled = session.LoadError is null && !IsBusy && pending is { Cancelled: false, Limited: false } && pending.Items.Any(x => x.Accessible);
        discard.IsEnabled = !IsBusy && pending is not null;
        all.IsEnabled = up.IsEnabled = !IsBusy;
        RefreshSlots(); RefreshPresentation();
    }
    private void SelectionChanged()
    {
        var item = SelectedItem;
        selectedName.Text = item?.Name ?? "선택한 자료 없음";
        selectedName.ToolTip = item?.Name;
        selectedPath.Text = item?.Path ?? "파일을 선택하면 이름과 원본 경로를 확인할 수 있습니다.";
        selectedPath.ToolTip = item?.Path;
        details.Text = item is null ? "항목을 선택하면 원본 경로와 제외 이유를 확인할 수 있습니다." :
            item.Path + "\n" + (item.Reason.Length > 0 ? item.Reason : item.IsDirectory ? "폴더 · 내부 탐색은 두 번 누르세요." :
                StorageOpener.CanOpenDocument(item.Path) ? "원본 열기는 연결된 앱을 사용합니다." : "이 형식은 원본 위치에서 확인하세요.");
        if (item is not null && pending is null) details.Text += "\n분류: " + session.CategoryNames(item.Path);
        if (item?.ModifiedUtc is DateTime modified) details.Text += $" · 수정 {modified.ToLocalTime():g}" + (item.Size is long size ? $" · {size:N0}바이트" : "");
        relink.IsEnabled = !IsBusy && !HasPreview && item is { Accessible: false } && session.LoadError is null;
        open.IsEnabled = !IsBusy && item is { Accessible: true } && (item.IsDirectory || StorageOpener.CanOpenDocument(item.Path));
        reveal.IsEnabled = !IsBusy && item is { Accessible: true };
        PublishStorage();
    }
    private StorageItem? SelectedItem => (list.SelectedItem as InventorySlot)?.Item;
    private void RefreshSlots()
    {
        int pages = Math.Max(1, (visibleItems.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        SyncSelection();
        list.ItemsSource = Enumerable.Range(0, PageSize).Select(i => new InventorySlot(visibleItems.ElementAtOrDefault(page * PageSize + i))).ToArray();
        previous.IsEnabled = !IsBusy && page > 0;
        next.IsEnabled = !IsBusy && page + 1 < pages;
        pageLabel.Text = $"{page + 1} / {pages} · {visibleItems.Count}개";
        SelectionChanged();
    }
    private sealed record InventorySlot(StorageItem? Item);
    private static string? ParentPath(string path)
    {
        try { return System.IO.Path.GetDirectoryName(path); }
        catch (ArgumentException) { return null; }
    }
    private async Task OpenSelectedAsync(bool locationOnly)
    {
        if (SelectedItem is not StorageItem item) return;
        try { await StorageOpener.OpenAsync(item, locationOnly, launch); }
        catch (Exception ex) { Report(StoragePhase.ConnectionRequired, "원본 열기 실패 · " + ex.Message); }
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
        window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (window.OpenRefresh.IsCompleted) window.OpenRefresh = window.RefreshAfterOpenAsync();
        window.Activate(); return window;
    }
    public void Shutdown() { if (window is not null) { window.AllowClose = true; window.Close(); } }
    internal void SetSuspended(bool value) => window?.SetSuspended(value);
    internal Task ShutdownAsync() => window?.ShutdownAsync() ?? Task.CompletedTask;
}
