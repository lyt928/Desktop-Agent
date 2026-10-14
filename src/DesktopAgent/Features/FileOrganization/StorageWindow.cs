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

public sealed partial class StorageWindow : Window
{
    private readonly StorageSession session;
    private readonly StorageScanner scanner;
    public StorageFeedback Feedback { get; }
    private readonly ComboBox categoryFilter = new() { Width = 130, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 8, 4) };
    private readonly ComboBox formatFilter = new() { Width = 100, Margin = new Thickness(0, 0, 8, 4) };
    private readonly ComboBox assignment = new() { Width = 120, DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBox categoryName = new() { Width = 120, Margin = new Thickness(0, 0, 8, 4), ToolTip = "새 분류 이름 또는 변경할 이름" };
    private readonly List<Control> mutationControls = new();
    private bool saving;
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
    private const int PageSize = 16;
    private CancellationTokenSource? cancellation;
    private ScanResult? pending;
    private string? currentFolder;
    public bool IsBusy => cancellation is not null || saving;
    public ScanResult? Pending => pending;
    public string StatusText => status.Text;
    public IReadOnlyList<StorageItem> VisibleItems => visibleItems;
    public int SlotCount => list.Items.Count;
    public int CurrentPage => page;
    public bool AllowClose { get; set; }
    public Task Initialization { get; set; } = Task.CompletedTask;

    public StorageWindow(StorageSession session, StorageScanner? scanner = null, StorageFeedback? feedback = null)
    {
        this.session = session;
        this.scanner = scanner ?? new StorageScanner();
        Feedback = feedback ?? new StorageFeedback();
        NameScope.SetNameScope(this, new NameScope());
        Title = "펫 창고"; Width = 820; Height = 860; MinWidth = 620; MinHeight = 620;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width); Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiSkin.Surface; Foreground = UiSkin.Foreground; FontFamily = new FontFamily("Malgun Gothic"); FontSize = 13;
        var root = new DockPanel { Margin = new Thickness(20), LastChildFill = true, Height = 780 };
        RegisterName("StorageLayout", root);
        var scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Content = scroll;
        scroll.SizeChanged += (_, _) => root.Height = Math.Max(780, scroll.ActualHeight - 40);
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "펫 창고 · 인벤토리", FontSize = 24, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = "등록 정보는 이 PC에 저장됩니다. 원본은 이동·복사하지 않습니다.", Margin = new Thickness(0, 6, 0, 4) });
        header.Children.Add(new TextBlock { Text = "분류와 파일 형식으로 하위 자료도 모아봅니다. 원본 폴더에는 정보를 쓰지 않습니다.", TextWrapping = TextWrapping.Wrap });
        var toolbar = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) }; header.Children.Add(toolbar);
        files = Button("AddFiles", "파일 추가", toolbar, PickFiles);
        folders = Button("AddFolders", "폴더 추가", toolbar, PickFolders);
        refreshSources = Button("RefreshSources", "새로고침", toolbar, () => _ = RefreshSourcesAsync());
        cancel = Button("CancelScan", "조회 취소", toolbar, () => cancellation?.Cancel());
        accept = Button("AcceptScan", "창고에 저장", toolbar, () => _ = AcceptPendingAsync());
        discard = Button("DiscardScan", "결과 닫기", toolbar, () => { pending = null; scope.Text = ""; Report(StoragePhase.Discarded, "등록하지 않았습니다."); Refresh(); });
        header.Children.Add(scope); header.Children.Add(status);
        var filters = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) }; header.Children.Add(filters);
        RegisterName("CategoryFilter", categoryFilter); RegisterName("FormatFilter", formatFilter);
        filters.Children.Add(categoryFilter); filters.Children.Add(formatFilter);
        formatFilter.ItemsSource = new[] { "구조", "전체 파일", "PDF", "Word", "이미지", "기타" }; formatFilter.SelectedIndex = 0;
        var categories = new WrapPanel(); header.Children.Add(categories);
        RegisterName("CategoryName", categoryName); categories.Children.Add(categoryName); mutationControls.Add(categoryName);
        mutationControls.Add(Button("CreateCategory", "분류 만들기", categories, () => _ = ChangeAsync(() => session.CreateCategoryAsync(categoryName.Text))));
        mutationControls.Add(Button("RenameCategory", "이름 변경", categories, () => _ = ChangeAsync(() => session.RenameCategoryAsync(RequireCategory(), categoryName.Text))));
        mutationControls.Add(Button("DeleteCategory", "분류 제거", categories, () =>
        {
            if (!string.IsNullOrEmpty(Category) && MessageBox.Show(this, "이 분류의 연결만 제거합니다. 다른 분류·창고 등록·원본은 유지됩니다.", "분류 제거", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                _ = ChangeAsync(() => session.DeleteCategoryAsync(RequireCategory()));
        }));
        var nav = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) }; header.Children.Add(nav);
        all = Button("AllItems", "전체 목록", nav, () => Browse(null));
        up = Button("ParentFolder", "상위 폴더", nav, () => Browse(currentFolder is null ? null : System.IO.Path.GetDirectoryName(currentFolder)));
        header.Children.Add(location);
        previous = Button("PreviousPage", "◀ 이전", nav, () => { page--; RefreshSlots(); });
        next = Button("NextPage", "다음 ▶", nav, () => { page++; RefreshSlots(); });
        nav.Children.Add(pageLabel);
        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        footer.Children.Add(details);
        var actions = new WrapPanel(); footer.Children.Add(actions);
        open = Button("OpenOriginal", "원본 열기", actions, () => _ = OpenSelectedAsync(false));
        reveal = Button("RevealOriginal", "원본 위치 열기", actions, () => _ = OpenSelectedAsync(true));
        Button("HideStorage", "창고 숨기기", actions, Hide);
        relink = Button("RelinkSource", "새 위치 연결", actions, PickRelink);
        applyRelink = Button("ApplyRelink", "이 연결 적용", actions, () => _ = ApplyRelinkAsync());
        cancelRelink = Button("CancelRelink", "연결 취소", actions, CancelRelink);
        var links = new WrapPanel(); footer.Children.Add(links);
        RegisterName("AssignmentCategory", assignment); links.Children.Add(assignment); mutationControls.Add(assignment);
        mutationControls.Add(Button("AssignCategory", "분류에 추가", links, () => _ = ChangeSelectedAsync(i => session.AssignAsync(i, (assignment.SelectedItem as StorageCategory)?.Id ?? throw new InvalidOperationException("추가할 분류를 선택하세요.")))));
        mutationControls.Add(Button("RemoveCategory", "이 분류에서 빼기", links, () =>
        {
            if (SelectedItem is { IsDirectory: true } && MessageBox.Show(this, "이 폴더와 하위 자료를 현재 분류에서 뺍니다. 다른 분류·창고 등록·원본은 유지됩니다.", "분류에서 빼기", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            _ = ChangeSelectedAsync(i => session.RemoveCategoryAsync(i, RequireCategory()));
        }));
        mutationControls.Add(Button("Unregister", "창고 등록 해제", links, () =>
        {
            if (SelectedItem is not StorageItem item) return;
            string message = item.IsDirectory ? "이 폴더를 통한 하위 자료 등록을 해제합니다. 별도로 등록한 하위 자료는 유지됩니다. 부모 폴더에서 다시 발견되어도 자동 복원하지 않습니다." : "모든 분류와 폴더에서 이 파일의 등록을 해제합니다. 명시적으로 다시 등록하기 전에는 복원하지 않습니다.";
            if (MessageBox.Show(this, item.Path + "\n" + message + "\n원본은 삭제하지 않습니다.", "창고 등록 해제", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                _ = ChangeSelectedAsync(i => session.UnregisterAsync(i));
        }));
        ConfigureSlots();
        list.SelectionChanged += (_, _) => SelectionChanged();
        list.MouseDoubleClick += (_, e) =>
        {
            // An empty slot must not activate the previously selected folder.
            if (ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem { Content: InventorySlot { Item: { IsDirectory: true, Accessible: true } item } }) Browse(item.Path);
        };
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter && SelectedItem is { IsDirectory: true, Accessible: true } item) { Browse(item.Path); e.Handled = true; } };
        var chest = new Border { Background = new SolidColorBrush(Color.FromRgb(52, 64, 72)), BorderBrush = new SolidColorBrush(Color.FromRgb(105, 123, 130)), BorderThickness = new Thickness(4), Padding = new Thickness(10) };
        chest.Child = new Viewbox { Stretch = Stretch.Uniform, Child = list };
        root.Children.Add(chest);
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = !IsBusy && pending is null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        Drop += async (_, e) => { e.Handled = true; if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await PreviewAsync(paths); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } else cancellation?.Cancel(); };
        ReloadCategories();
        categoryFilter.SelectionChanged += (_, _) => Browse(null);
        formatFilter.SelectionChanged += (_, _) => Browse(null);
        status.Text = "파일이나 폴더를 펫 또는 이 창에 건네주세요.";
        Refresh();
    }
    private Button Button(string name, string text, Panel parent, Action action)
    {
        var button = new Button { Name = name, Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 4) };
        RegisterName(name, button); button.Click += (_, _) => action(); parent.Children.Add(button); return button;
    }
    private void Report(StoragePhase phase, string message, int available = 0, int excluded = 0)
    {
        status.Text = message;
        Feedback.Publish(new(phase, message, available, excluded));
    }
    public async Task PreviewAsync(IEnumerable<string> paths)
    {
        await Initialization;
        await OpenRefresh;
        if (session.LoadError is not null) { Report(StoragePhase.Failed, session.LoadError); return; }
        if (IsBusy || HasPreview) { status.Text = "현재 조회/결과를 먼저 등록하거나 닫아주세요."; return; }
        var inputs = paths.ToArray(); pendingRoots = inputs;
        if (inputs.Length == 0) return;
        cancellation = new CancellationTokenSource();
        scope.Text = "접수 범위: " + string.Join(" / ", inputs.Take(4)) + (inputs.Length > 4 ? $" 외 {inputs.Length - 4}개" : "");
        Report(StoragePhase.Received, $"자료 {inputs.Length}개 경로를 접수했습니다. 아직 등록되지 않았습니다.");
        Report(StoragePhase.Scanning, "접수했습니다. 하위 항목을 확인 중입니다. 아직 등록되지 않았습니다.");
        Refresh();
        try
        {
            pending = await scanner.ScanAsync(inputs, cancellation.Token);
            int excluded = pending.Items.Count(x => !x.Accessible);
            string message = pending.Cancelled ? "조회 취소됨 · 아래는 확인한 일부입니다. 등록하지 않았습니다." :
                pending.Limited ? "조회 한도 10,000개에 도달했습니다. 미조회 범위가 있으므로 더 작은 폴더를 선택하세요. 등록하지 않았습니다." :
                $"확인 결과 · 등록 가능 {pending.Items.Count - excluded}개 / 제외·확인 필요 {excluded}개. 아래 경로와 이유를 확인하세요.";
            Report(pending.Cancelled ? StoragePhase.Cancelled : pending.Limited || excluded > 0 ? StoragePhase.Partial : StoragePhase.PreviewReady,
                message, pending.Items.Count - excluded, excluded);
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "조회 실패 · 등록하지 않았습니다. " + ex.Message); }
        finally { cancellation.Dispose(); cancellation = null; currentFolder = null; page = 0; Refresh(); }
    }
    public async Task InitializeAsync()
    {
        saving = true; Refresh();
        await session.LoadAsync();
        saving = false; ReloadCategories();
        Report(session.LoadError is null ? StoragePhase.Loaded : StoragePhase.Failed, session.LoadError ?? "로컬 저장 정보를 불러왔습니다.");
        Refresh();
    }
    private string RequireCategory() => !string.IsNullOrEmpty(Category) ? Category : throw new InvalidOperationException("전체·미분류 대신 사용자 분류를 선택하세요.");
    private void ReloadCategories()
    {
        string? selected = Category;
        categoryFilter.ItemsSource = new[] { new StorageCategory(null!, "전체"), new StorageCategory("", "미분류") }.Concat(session.Categories).ToArray();
        categoryFilter.SelectedItem = categoryFilter.Items.Cast<StorageCategory>().FirstOrDefault(c => c.Id == selected) ?? categoryFilter.Items[0];
        assignment.ItemsSource = session.Categories; assignment.SelectedIndex = 0;
    }
    private async Task ChangeSelectedAsync(Func<StorageItem, Task> change)
    {
        if (SelectedItem is StorageItem item) await ChangeAsync(() => change(item));
        else status.Text = "등록된 항목을 먼저 선택하세요.";
    }
    private async Task ChangeAsync(Func<Task> change)
    {
        if (IsBusy || HasPreview) return;
        saving = true; Report(StoragePhase.Saving, "로컬 저장 중…"); Refresh();
        try { await change(); Report(StoragePhase.Updated, "로컬 저장 완료 · 등록 정보 변경됨 · 원본은 그대로입니다."); ReloadCategories(); }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 등록 정보를 유지했습니다. " + ex.Message); }
        finally { saving = false; Refresh(); }
    }
    public async Task AcceptPendingAsync()
    {
        if (pending is null || pending.Cancelled || pending.Limited || IsBusy) return;
        saving = true; Report(StoragePhase.Saving, "로컬 저장 중… 아직 등록 완료가 아닙니다."); Refresh();
        try
        {
            int before = session.Items.Count;
            int excluded = pending.Items.Count(x => !x.Accessible);
            string excludedReasons = excluded == 0 ? "" : "\n제외 이유: " + string.Join(" / ", pending.Items.Where(x => !x.Accessible)
                .Select(x => x.Name + " — " + x.Reason).Take(3)) + (excluded > 3 ? $" 외 {excluded - 3}개" : "");
            await session.RegisterAsync(pending, pendingRoots, Category);
            Report(StoragePhase.Registered, $"로컬 저장 완료 · 창고에 등록됨 · {session.Items.Count - before}개 추가 / 제외 {excluded}개. 원본은 그대로입니다." + excludedReasons, session.Items.Count - before, excluded);
            pending = null; scope.Text = "";
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "저장 실패 · 기존 등록과 확인 결과를 유지했습니다. " + ex.Message); }
        finally { saving = false; Refresh(); }
    }
    public void Browse(string? path) { currentFolder = path; page = 0; Refresh(); }
    public void SelectItem(string path)
    {
        int index = visibleItems.ToList().FindIndex(x => x.Path == path);
        if (index < 0) return;
        page = index / PageSize; RefreshSlots();
        list.SelectedItem = list.Items.OfType<InventorySlot>().First(x => x.Item?.Path == path);
    }
    private void Refresh()
    {
        // A long reconnection summary uses scrolling rather than shrinking inventory cells.
        if (FindName("StorageLayout") is DockPanel layout) layout.MinHeight = relinkPreview is null ? 780 : 1040;
        var source = pending?.Items ?? session.Query(Category, Format);
        visibleItems = currentFolder is null ? source : source.Where(x =>
            string.Equals(ParentPath(x.Path), currentFolder, StringComparison.OrdinalIgnoreCase)).ToArray();
        location.Text = currentFolder is null ? (Format == "구조" ? "전체 목록 · 폴더를 두 번 누르면 내부를 탐색합니다." : "하위 파일 모아보기 · " + Format) : "현재 폴더: " + currentFolder;
        files.IsEnabled = folders.IsEnabled = refreshSources.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        foreach (var control in mutationControls) control.IsEnabled = !IsBusy && !HasPreview && session.LoadError is null;
        categoryFilter.IsEnabled = formatFilter.IsEnabled = !IsBusy && !HasPreview;
        applyRelink.Visibility = cancelRelink.Visibility = relinkPreview is null ? Visibility.Collapsed : Visibility.Visible;
        applyRelink.IsEnabled = cancelRelink.IsEnabled = !IsBusy && relinkPreview is not null;
        cancel.IsEnabled = cancellation is not null;
        accept.IsEnabled = session.LoadError is null && !IsBusy && pending is { Cancelled: false, Limited: false } && pending.Items.Any(x => x.Accessible);
        discard.IsEnabled = !IsBusy && pending is not null;
        all.IsEnabled = up.IsEnabled = !IsBusy;
        RefreshSlots();
    }
    private void SelectionChanged()
    {
        var item = SelectedItem;
        details.Text = item is null ? "항목을 선택하면 원본 경로와 제외 이유를 확인할 수 있습니다." :
            item.Path + "\n" + (item.Reason.Length > 0 ? item.Reason : item.IsDirectory ? "폴더 · 내부 탐색은 두 번 누르세요." :
                StorageOpener.CanOpenDocument(item.Path) ? "원본 열기는 연결된 앱을 사용합니다." : "이 형식은 원본 위치에서 확인하세요.");
        if (item is not null && pending is null) details.Text += "\n분류: " + session.CategoryNames(item.Path);
        if (item?.ModifiedUtc is DateTime modified) details.Text += $" · 수정 {modified.ToLocalTime():g}" + (item.Size is long size ? $" · {size:N0}바이트" : "");
        relink.IsEnabled = !IsBusy && !HasPreview && item is { Accessible: false } && session.LoadError is null;
        open.IsEnabled = !IsBusy && item is { Accessible: true } && (item.IsDirectory || StorageOpener.CanOpenDocument(item.Path));
        reveal.IsEnabled = !IsBusy && item is { Accessible: true };
    }
    private StorageItem? SelectedItem => (list.SelectedItem as InventorySlot)?.Item;
    private void RefreshSlots()
    {
        int pages = Math.Max(1, (visibleItems.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        list.ItemsSource = Enumerable.Range(0, PageSize).Select(i => new InventorySlot(visibleItems.ElementAtOrDefault(page * PageSize + i))).ToArray();
        previous.IsEnabled = !IsBusy && page > 0;
        next.IsEnabled = !IsBusy && page + 1 < pages;
        pageLabel.Text = $"{page + 1} / {pages} · {visibleItems.Count}개";
        SelectionChanged();
    }
    private void ConfigureSlots()
    {
        RegisterName("InventorySlots", list);
        // Fixed markup only; file names are bound as text, never parsed as XAML.
        list.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><UniformGrid Rows='4' Columns='4'/></ItemsPanelTemplate>");
        list.ItemContainerStyle = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
 <Setter Property='IsEnabled' Value='{Binding HasItem}'/>
 <Setter Property='ToolTip' Value='{Binding Description}'/>
 <Setter Property='AutomationProperties.Name' Value='{Binding Description}'/>
 <Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='VerticalContentAlignment' Value='Stretch'/>
 <Setter Property='Margin' Value='4'/><Setter Property='Background' Value='#CAD4D6'/>
 <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>
  <Border x:Name='Frame' BorderBrush='#18242A' BorderThickness='3' Background='{TemplateBinding Background}'>
   <Border BorderBrush='#EEF3F3' BorderThickness='3,3,0,0' Padding='5'><ContentPresenter/></Border>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property='IsSelected' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#F2BC5A'/><Setter Property='Background' Value='#FFF0C9'/></Trigger>
   <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
   <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Frame' Property='BorderBrush' Value='#F2BC5A'/></Trigger>
   <Trigger Property='IsEnabled' Value='False'><Setter Property='Background' Value='#677A84'/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate></Setter.Value></Setter>
</Style>");
        list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
 <Grid><Grid.RowDefinitions><RowDefinition Height='38'/><RowDefinition Height='18'/><RowDefinition Height='*'/></Grid.RowDefinitions>
  <Path Data='{Binding IconPath}' Fill='{Binding IconFill}' Stroke='#354E61' StrokeThickness='2' Width='34' Height='34' Stretch='Uniform' HorizontalAlignment='Center' VerticalAlignment='Center'/>
  <TextBlock Grid.Row='1' Text='{Binding Format}' Foreground='#6C4B19' FontSize='10' FontWeight='Bold' TextAlignment='Center'/>
  <TextBlock Grid.Row='2' Text='{Binding Label}' Foreground='#1E303B' FontSize='11' TextAlignment='Center' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'/>
 </Grid>
</DataTemplate>");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
    }
    private sealed record InventorySlot(StorageItem? Item)
    {
        public bool HasItem => Item is not null;
        public string Label => Item?.Name ?? "";
        public string IconPath => Item is null ? "" : !Item.Accessible ? "M20,2 L38,20 L20,38 L2,20 Z M20,10 V23 M20,27 V30" : Item.IsDirectory ? "M2,10 V34 H38 V10 H19 L15,5 H2 Z" : "M8,2 H25 L34,11 V38 H8 Z M25,2 V11 H34";
        public string IconFill => Item?.IsDirectory == true ? "#EDBF64" : Item?.Accessible == false ? "#F3BA83" : "#EAF5FC";
        public string Format => Item is null ? "" : !Item.Accessible ? "확인 필요" : Item.IsDirectory ? "폴더" : System.IO.Path.GetExtension(Item.Path).TrimStart('.').ToUpperInvariant();
        public string Description => Item is null ? "빈 슬롯 · 여기에 파일을 건네세요" : Item.Path + (Item.Reason.Length > 0 ? "\n" + Item.Reason : "");
    }
    private static string? ParentPath(string path)
    {
        try { return System.IO.Path.GetDirectoryName(path); }
        catch (ArgumentException) { return null; }
    }
    private async Task OpenSelectedAsync(bool locationOnly)
    {
        if (SelectedItem is not StorageItem item) return;
        try { await StorageOpener.OpenAsync(item, locationOnly); }
        catch (Exception ex) { Report(StoragePhase.ConnectionRequired, "원본 열기 실패 · " + ex.Message); }
    }
    private async void PickFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "창고에 등록할 파일 선택" };
        if (dialog.ShowDialog(this) == true) await PreviewAsync(dialog.FileNames);
    }
    private async void PickFolders()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, Title = "하위 항목을 포함할 폴더 선택" };
        if (dialog.ShowDialog(this) == true) await PreviewAsync(dialog.FolderNames);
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
    public StorageWindow Show()
    {
        if (window is null) { window = new StorageWindow(session, scanner, Feedback); window.Initialization = window.InitializeAsync(); }
        window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (window.OpenRefresh.IsCompleted) window.OpenRefresh = window.RefreshAfterOpenAsync();
        window.Activate(); return window;
    }
    public void Shutdown() { if (window is not null) { window.AllowClose = true; window.Close(); } }
}
