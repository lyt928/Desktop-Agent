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

public sealed class StorageWindow : Window
{
    private readonly StorageSession session;
    private readonly StorageScanner scanner;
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
    public bool IsBusy => cancellation is not null;
    public ScanResult? Pending => pending;
    public string StatusText => status.Text;
    public IReadOnlyList<StorageItem> VisibleItems => visibleItems;
    public int SlotCount => list.Items.Count;
    public int CurrentPage => page;
    public bool AllowClose { get; set; }

    public StorageWindow(StorageSession session, StorageScanner? scanner = null)
    {
        this.session = session;
        this.scanner = scanner ?? new StorageScanner();
        NameScope.SetNameScope(this, new NameScope());
        Title = "펫 창고 · 이번 실행"; Width = 820; Height = 860; MinWidth = 620; MinHeight = 620;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width); Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiSkin.Surface; Foreground = UiSkin.Foreground; FontFamily = new FontFamily("Malgun Gothic"); FontSize = 13;
        var root = new DockPanel { Margin = new Thickness(20), LastChildFill = true }; Content = root;
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "펫 창고 · 인벤토리", FontSize = 24, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = "이번 실행 동안만 유지됩니다. 원본은 이동·복사하지 않습니다.", Margin = new Thickness(0, 6, 0, 4) });
        header.Children.Add(new TextBlock { Text = "폴더 내부와 하위 파일을 확인합니다. 분류·형식 필터·영구 저장은 준비 중입니다.", TextWrapping = TextWrapping.Wrap });
        var toolbar = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) }; header.Children.Add(toolbar);
        files = Button("AddFiles", "파일 추가", toolbar, PickFiles);
        folders = Button("AddFolders", "폴더 추가", toolbar, PickFolders);
        cancel = Button("CancelScan", "조회 취소", toolbar, () => cancellation?.Cancel());
        accept = Button("AcceptScan", "이번 창고에 등록", toolbar, AcceptPending);
        discard = Button("DiscardScan", "결과 닫기", toolbar, () => { pending = null; scope.Text = ""; status.Text = "등록하지 않았습니다."; Refresh(); });
        header.Children.Add(scope); header.Children.Add(status);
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
        status.Text = "파일이나 폴더를 펫 또는 이 창에 건네주세요.";
        Refresh();
    }
    private Button Button(string name, string text, Panel parent, Action action)
    {
        var button = new Button { Name = name, Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 4) };
        RegisterName(name, button); button.Click += (_, _) => action(); parent.Children.Add(button); return button;
    }
    public async Task PreviewAsync(IEnumerable<string> paths)
    {
        if (IsBusy || pending is not null) { status.Text = "현재 조회/결과를 먼저 등록하거나 닫아주세요."; return; }
        var inputs = paths.ToArray();
        if (inputs.Length == 0) return;
        cancellation = new CancellationTokenSource();
        scope.Text = "접수 범위: " + string.Join(" / ", inputs.Take(4)) + (inputs.Length > 4 ? $" 외 {inputs.Length - 4}개" : "");
        status.Text = "접수했습니다. 하위 항목을 확인 중입니다. 아직 등록되지 않았습니다.";
        Refresh();
        try
        {
            pending = await scanner.ScanAsync(inputs, cancellation.Token);
            int excluded = pending.Items.Count(x => !x.Accessible);
            status.Text = pending.Cancelled ? "조회 취소됨 · 아래는 확인한 일부입니다. 등록하지 않았습니다." :
                pending.Limited ? "조회 한도 10,000개에 도달했습니다. 미조회 범위가 있으므로 더 작은 폴더를 선택하세요. 등록하지 않았습니다." :
                $"확인 결과 · 등록 가능 {pending.Items.Count - excluded}개 / 제외·확인 필요 {excluded}개. 아래 경로와 이유를 확인하세요.";
        }
        catch (Exception ex) { status.Text = "조회 실패 · 등록하지 않았습니다. " + ex.Message; }
        finally { cancellation.Dispose(); cancellation = null; currentFolder = null; page = 0; Refresh(); }
    }
    public void AcceptPending()
    {
        if (pending is null || pending.Cancelled || pending.Limited || IsBusy) return;
        int before = session.Items.Count;
        session.Add(pending);
        int excluded = pending.Items.Count(x => !x.Accessible);
        status.Text = $"이번 실행의 창고에 {session.Items.Count - before}개 추가 · 제외 {excluded}개. 원본은 그대로이며 앱 종료 시 목록은 사라집니다.";
        pending = null; scope.Text = ""; Refresh();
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
        var source = pending?.Items ?? session.Items;
        visibleItems = currentFolder is null ? source : source.Where(x =>
            string.Equals(ParentPath(x.Path), currentFolder, StringComparison.OrdinalIgnoreCase)).ToArray();
        location.Text = currentFolder is null ? "전체 목록 · 폴더를 두 번 누르면 내부를 탐색합니다." : "현재 폴더: " + currentFolder;
        files.IsEnabled = folders.IsEnabled = !IsBusy && pending is null;
        cancel.IsEnabled = IsBusy;
        accept.IsEnabled = !IsBusy && pending is { Cancelled: false, Limited: false } && pending.Items.Any(x => x.Accessible);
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
        catch (Exception ex) { status.Text = "원본 열기 실패 · " + ex.Message; }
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
    private readonly StorageSession session = new();
    private StorageWindow? window;
    public StorageWindow Show()
    {
        window ??= new StorageWindow(session);
        window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate(); return window;
    }
    public void Shutdown() { if (window is not null) { window.AllowClose = true; window.Close(); } }
}
