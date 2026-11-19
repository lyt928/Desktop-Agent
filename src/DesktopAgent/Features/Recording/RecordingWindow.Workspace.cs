using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.Recording;

// Layout of 회의록 (7-3b): tool row (녹음 시작 · microphone · AI usage, or the live recording row), list 260px
// (목록 | 휴지통), detail (title · info · 재생 · ⋯ · 요약 | 전사), and the plan-B status line at the bottom.
public sealed partial class RecordingWindow
{
    private readonly TextBlock usageText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly TextBlock liveClock = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly TextBlock liveDevice = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle", Margin = new Thickness(6, 0, 12, 0) };
    private readonly TextBlock recordingCount = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly TextBlock detailTitle = new() { FontSize = 15, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock detailMeta = new() { FontSize = 12, Tag = "ThemeTitle", Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ScrollViewer resultScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ContentControl detailBody = new() { Focusable = false };
    private readonly DockPanel idleTools = new() { LastChildFill = false }, liveTools = new() { LastChildFill = false };
    private readonly StackPanel diagnostics = new() { Visibility = Visibility.Collapsed };
    private readonly ContextMenu moreMenu = new();
    private readonly StatusLine statusLine = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border statusBar = new() { BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 32, Padding = new Thickness(16, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly Border detailHead = new(), detailTabs = new();
    private readonly EmptyState listEmpty = new() { Icon = "mic" };
    private RadioButton listTab = null!, trashTab = null!, summaryTab = null!, transcriptTab = null!;
    private Button play = null!, more = null!;
    private Action? statusAction;
    private (StatusKind? Kind, string? Text) status;
    private bool showingSummary = true, loadingResult, wasRecording, switchingTabs;
    private int selectionVersion;
    private Task selectionLoad = Task.CompletedTask;
    private RecordingProcessingState? processingState;

    /// <summary>Bottom status line (plan B). Null text hides it.</summary>
    private void SetStatus(StatusKind? kind, string? text, string? actionText = null, Action? action = null)
    {
        status = (kind, text);
        statusLine.Kind = kind ?? StatusKind.Info; statusLine.Text = text;
        statusLine.ActionText = action is null ? null : actionText; statusAction = action;
        statusBar.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Button StyledButton(string? label, string style, string? icon = null)
    {
        var button = new Button { Content = label };
        button.SetResourceReference(StyleProperty, style);
        if (icon is not null) UiPart.SetIcon(button, icon);
        if (label is not null) AutomationProperties.SetName(button, label);
        return button;
    }

    private Button GuardedButton(string? label, string style, string? icon, Func<Task> action, string? success = null)
    {
        var button = StyledButton(label, style, icon);
        button.Click += async (_, _) => await RunAsync(action, success);
        return button;
    }

    private static TextBlock Muted(TextBlock text) { text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted"); return text; }

    private void BuildWorkspace(Func<RecordingDevice, IRecordingInput> createInput)
    {
        Title = "회의록"; Width = 1000; Height = 680; MinWidth = 720; MinHeight = 480;
        ResizeMode = ResizeMode.CanResize; ShowPinButton = true;
        var root = new DockPanel();
        Content = root;

        // ---- Tool row (48px) ----
        var toolbar = new Border { Height = 48, Padding = new Thickness(16, 0, 12, 0), BorderThickness = new Thickness(0, 0, 0, 1) };
        toolbar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        var toolGrid = new Grid { Children = { idleTools, liveTools } };
        toolbar.Child = toolGrid;
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);

        start = GuardedButton("녹음 시작", "Ui.Button.Primary", "mic", async () =>
        {
            if (devices.SelectedItem is not RecordingDevice device) throw new InvalidOperationException("마이크 없음");
            if (trashView) { SetTrashView(false); await LoadRowsAsync(); }
            StopPlayback(); await Task.Run(() => Session.Start(createInput(device), device.Name)); badge.Show();
            await LoadRowsAsync();
        });
        start.ToolTip = "최대 60분 · 창을 숨겨도 녹음 계속";
        start.VerticalAlignment = VerticalAlignment.Center;
        idleTools.Children.Add(start);
        devices.SetResourceReference(StyleProperty, "Ui.Select");
        devices.Width = 220; devices.Margin = new Thickness(8, 0, 0, 0); devices.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(devices, "녹음 마이크");
        idleTools.Children.Add(devices);
        Muted(usageText).FontFamily = AppTheme.PixelMonoFont;
        DockPanel.SetDock(usageText, Dock.Right); idleTools.Children.Add(usageText);

        // Recording: ● 녹음 중 12:34 / 60:00 · microphone [중지·저장] 버리기 … 창을 숨겨도 녹음 계속
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Theme.danger");
        liveTools.Children.Add(dot);
        liveTools.Children.Add(new TextBlock { Text = "녹음 중", FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        liveClock.FontFamily = AppTheme.PixelMonoFont; liveTools.Children.Add(liveClock);
        Muted(liveDevice).FontFamily = AppTheme.PixelMonoFont; liveTools.Children.Add(liveDevice);
        stop = GuardedButton("중지·저장", "Ui.Button.Primary", "square", async () => { await Session.StopAsync(); await LoadRowsAsync(Session.CurrentId); });
        stop.VerticalAlignment = VerticalAlignment.Center; liveTools.Children.Add(stop);
        var discard = StyledButton("버리기", "Ui.Button.Danger");
        discard.Margin = new Thickness(4, 0, 0, 0); discard.VerticalAlignment = VerticalAlignment.Center;
        discard.Click += async (_, _) =>
        {
            // Same rule as before: nothing is discarded until confirmed, and recording continues meanwhile.
            if (!Session.Active || busy) return;
            var answer = ProductDialog.Show(this, "지금 녹음 버리기\n저장 안 됨 · 되돌릴 수 없음 · 확인 전까지 녹음 계속", "녹음 버리기",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger: true);
            if (answer != MessageBoxResult.Yes) return;
            await RunAsync(async () =>
            {
                try { await Session.DiscardAsync(); }
                catch { throw new InvalidOperationException("녹음 버리기 실패 · 아직 녹음 중 · 다시 시도하거나 중지·저장"); }
                await LoadRowsAsync(); badge.HideClean();
            });
        };
        liveTools.Children.Add(discard);
        var keepOn = Muted(new TextBlock { Text = "창을 숨겨도 녹음 계속 · 최대 60분", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(keepOn, Dock.Right); liveTools.Children.Add(keepOn);

        // ---- Status line (bottom) ----
        statusLine.ActionClick += (_, _) => statusAction?.Invoke();
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        statusBar.Child = statusLine;
        DockPanel.SetDock(statusBar, Dock.Bottom); root.Children.Add(statusBar);

        // ---- Body: list 260px | detail ----
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(body);
        body.Children.Add(BuildLibrary());
        var detail = BuildDetail();
        Grid.SetColumn(detail, 1); body.Children.Add(detail);
        RenderResult();
    }

    private FrameworkElement BuildLibrary()
    {
        var library = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12) };
        library.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        var layout = new DockPanel();
        library.Child = layout;

        // 목록 | 휴지통 + '녹음 N'
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        listTab = new RadioButton { Content = "목록", GroupName = "recording-list-" + GetHashCode(), IsChecked = true };
        trashTab = new RadioButton { Content = "휴지통", GroupName = listTab.GroupName };
        foreach (var tab in new[] { listTab, trashTab }) { tab.SetResourceReference(StyleProperty, "Ui.Tab"); group.Children.Add(tab); }
        listTab.Checked += async (_, _) => { if (!switchingTabs) await ChangeListAsync(false); };
        trashTab.Checked += async (_, _) => { if (!switchingTabs) await ChangeListAsync(true); };
        DockPanel.SetDock(tabs, Dock.Left); head.Children.Add(tabs);
        var count = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        count.Children.Add(Muted(new TextBlock { Text = "녹음", FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }));
        recordingCount.FontFamily = AppTheme.PixelMonoFont; count.Children.Add(recordingCount);
        head.Children.Add(count);
        DockPanel.SetDock(head, Dock.Top); layout.Children.Add(head);

#if DEBUG
        // Synthetic fixtures for development only (debug builds): at the bottom of the list.
        var tools = StyledButton("개발용 시험 도구", "Ui.Button.Quiet", "settings");
        tools.HorizontalAlignment = HorizontalAlignment.Stretch; tools.HorizontalContentAlignment = HorizontalAlignment.Left;
        tools.Click += (_, _) => diagnostics.Visibility = diagnostics.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        DockPanel.SetDock(diagnostics, Dock.Bottom); layout.Children.Add(diagnostics);
        DockPanel.SetDock(tools, Dock.Bottom); layout.Children.Add(tools);
        diagnostics.Children.Add(Muted(new TextBlock { Text = "합성 자료 · 실제 회의와 무관", FontSize = 12, Margin = new Thickness(0, 4, 0, 4) }));
#endif
        fixture = GuardedButton("합성 시험 자료 만들기", "Ui.Button.Quiet", null, async () => { var item = await Task.Run(store.CreateFixture); await LoadRowsAsync(item.Id); });
        transcribe = GuardedButton("합성 자료 전사 (모형)", "Ui.Button.Quiet", null, async () => { var item = Selected(); transcript = await Task.Run(() => store.TranscribeFixture(item.Id)); showingSummary = false; RenderResult(); });
        summarize = GuardedButton("합성 전사의 요약 (모형)", "Ui.Button.Quiet", null, async () => { var current = transcript ?? throw new InvalidOperationException("합성 자료 전사 먼저"); transcript = await Task.Run(() => store.SummarizeFixture(current)); showingSummary = true; RenderResult(); });
        foreach (var button in new[] { fixture, transcribe, summarize }) { button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Left; diagnostics.Children.Add(button); }

        // Rows: 48px, two lines and a result mark (Ui.List / Ui.ListRow.Two).
        recordings.SetResourceReference(StyleProperty, "Ui.List");
        var rowStyle = new Style(typeof(ListBoxItem), (Style)FindResource("Ui.ListRow.Two"));
        rowStyle.Setters.Add(new Setter(MinHeightProperty, 48d));
        recordings.ItemContainerStyle = rowStyle;
        recordings.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <DockPanel LastChildFill="True">
                <Ellipse DockPanel.Dock="Right" Width="8" Height="8" Margin="8,0,0,0" VerticalAlignment="Center" Fill="{DynamicResource Theme.danger}" Visibility="{Binding DotVisibility}"/>
                <TextBlock DockPanel.Dock="Right" Text="{Binding Result}" Tag="ThemeTitle" FontFamily="{DynamicResource Theme.PixelMonoFont}" FontSize="12" Foreground="{DynamicResource Theme.muted}" Margin="8,0,0,0" VerticalAlignment="Center"/>
                <StackPanel VerticalAlignment="Center">
                  <TextBlock Text="{Binding Title}" FontSize="13" FontWeight="Medium" TextTrimming="CharacterEllipsis"/>
                  <TextBlock Text="{Binding Meta}" Tag="ThemeTitle" FontFamily="{DynamicResource Theme.PixelMonoFont}" FontSize="12" Foreground="{DynamicResource Theme.muted}" Margin="0,3,0,0"/>
                </StackPanel>
              </DockPanel>
            </DataTemplate>
            """);
        AutomationProperties.SetName(recordings, "회의 녹음 목록");
        recordings.SelectionChanged += (_, _) => selectionLoad = LoadSelectionAsync();
        layout.Children.Add(new Grid { Children = { recordings, listEmpty } });
        return library;
    }

    private FrameworkElement BuildDetail()
    {
        var detail = new DockPanel { Margin = new Thickness(20, 14, 20, 12) };
        // Head: title (15 Bold) + Galmuri Mono info, then 재생 and ⋯.
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        more = StyledButton(null, "Ui.Button.Icon", "ellipsis");
        more.Width = 28; more.Height = 28; more.ToolTip = "더보기"; AutomationProperties.SetName(more, "더보기");
        more.ContextMenu = moreMenu;
        more.Click += (_, _) => { moreMenu.PlacementTarget = more; moreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; moreMenu.IsOpen = true; };
        DockPanel.SetDock(more, Dock.Right); head.Children.Add(more);
        play = StyledButton("재생", "Ui.Button", "play");
        play.Height = 28; play.FontSize = 12; play.Padding = new Thickness(10, 0, 10, 0); play.Margin = new Thickness(0, 0, 4, 0);
        play.Click += async (_, _) => { if (playbackRequested) { StopPlayback(); UpdateWorkspaceState(); } else await RunAsync(() => PlayAsync(Selected().Id, 0)); };
        DockPanel.SetDock(play, Dock.Right); head.Children.Add(play);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Muted(detailMeta).FontFamily = AppTheme.PixelMonoFont;
        labels.Children.Add(detailTitle); labels.Children.Add(detailMeta);
        head.Children.Add(labels);
        detailHead.Child = head;
        DockPanel.SetDock(detailHead, Dock.Top); detail.Children.Add(detailHead);

        export = MoreItem("원본 WAV 내보내기", () => ManageAsync("Export"));
        trash = MoreItem("휴지통으로", () => ManageAsync("Trash"));
        restore = MoreItem("복원", () => ManageAsync("Restore"));
        if (processor is not null) MoreItem("저장된 결과 다시 열기", ReopenAiAsync);
        MoreItem("전체 복사", () => { CopyCurrent(); return Task.CompletedTask; }, "복사됨");
        MoreItem("최근 파일 작업", () =>
        {
            ProductDialog.Show(this, history.Text.Length == 0 ? "최근 파일 작업 없음" : $"파일 작업 {history.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length}건\n" + history.Text, "최근 파일 작업");
            return Task.CompletedTask;
        });

        // 요약 | 전사 + hint.
        var tabsRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        summaryTab = new RadioButton { Content = "요약", GroupName = "recording-view-" + GetHashCode(), IsChecked = true };
        transcriptTab = new RadioButton { Content = "전사", GroupName = summaryTab.GroupName };
        foreach (var tab in new[] { summaryTab, transcriptTab }) { tab.SetResourceReference(StyleProperty, "Ui.Tab"); group.Children.Add(tab); }
        summaryTab.Checked += (_, _) => { if (!switchingTabs) { showingSummary = true; RenderResult(); } };
        transcriptTab.Checked += (_, _) => { if (!switchingTabs) { showingSummary = false; RenderResult(); } };
        DockPanel.SetDock(tabs, Dock.Left); tabsRow.Children.Add(tabs);
        var hint = Muted(new TextBlock { Text = "문장을 누르면 복사 · 일정으로", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        tabsRow.Children.Add(hint);
        detailTabs.Child = tabsRow;
        DockPanel.SetDock(detailTabs, Dock.Top); detail.Children.Add(detailTabs);

        resultScroll.Content = results;
        AutomationProperties.SetName(resultScroll, "회의록 본문");
        detail.Children.Add(new Grid { Children = { resultScroll, detailBody } });
        return detail;
    }

    private MenuItem MoreItem(string title, Func<Task> action, string? success = null)
    {
        var item = new MenuItem { Header = title };
        AutomationProperties.SetName(item, title);
        item.Click += async (_, _) => await RunAsync(action, success);
        moreMenu.Items.Add(item);
        return item;
    }

    private async Task LoadSelectionAsync()
    {
        int version = ++selectionVersion; var info = (recordings.SelectedItem as Row)?.Info;
        transcript = null; persistedTranscript = null; resultExpiresAt = null; processingState = null; approvedRecording = null;
        StopPlayback(); loadingResult = false; showingSummary = true; RenderResult();
        if (info is null || processor is null || info.DeletedAt is not null || info.DurationSeconds <= 0 || info.DurationSeconds > 300) { UpdateWorkspaceState(); return; }
        loadingResult = true; RenderResult();
        try
        {
            var state = await processor.ReopenAsync(info.Id);
            if (!shuttingDown && version == selectionVersion) ShowProcessing(state);
        }
        catch { if (!shuttingDown && version == selectionVersion) SetStatus(StatusKind.Error, "저장된 결과 열기 실패 · 원본 보존", "다시 열기", () => _ = RunAsync(ReopenAiAsync)); }
        finally { if (version == selectionVersion && !shuttingDown) { loadingResult = false; RenderResult(); } }
    }

    private void UpdateWorkspaceState()
    {
        if (play is null) return;
        bool active = Session.Active, available = !busy && !active && !loadingResult && aiCancellation is null;
        var info = (recordings.SelectedItem as Row)?.Info;
        idleTools.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        liveTools.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        liveClock.Text = $"{Clock(Session.Seconds)} / 60:00";
        liveDevice.Text = "· " + Session.DeviceName;
        play.IsEnabled = available && info is { DeletedAt: null };
        play.Content = playbackRequested ? "정지" : "재생";
        UiPart.SetIcon(play, playbackRequested ? "square" : "play");
        more.IsEnabled = available && info is not null;
        export.Visibility = trash.Visibility = info?.DeletedAt is null ? Visibility.Visible : Visibility.Collapsed;
        restore.Visibility = info?.DeletedAt is not null ? Visibility.Visible : Visibility.Collapsed;
        export.IsEnabled = trash.IsEnabled = available && info is { DeletedAt: null };
        restore.IsEnabled = available && info?.DeletedAt is not null;
        summaryTab.IsEnabled = transcriptTab.IsEnabled = available;
        int items = recordings.Items.Count;
        recordingCount.Text = items.ToString(System.Globalization.CultureInfo.InvariantCulture);
        listEmpty.Title = trashView ? "휴지통 비어 있음" : "녹음 없음";
        listEmpty.Icon = trashView ? "trash" : "mic";
        listEmpty.Text = trashView ? null : "녹음 시작으로 회의 녹음";
        listEmpty.Visibility = items == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateUsageText();
    }

    private bool HasProcessingRequest() => (transcript is null ? processingState?.TranscriptionId : processingState?.SummaryId) is not null;

    private async Task CaptureFinishedAsync()
    {
        busy = true;
        try { await LoadRowsAsync(Session.CurrentId); }
        catch { if (!shuttingDown) SetStatus(StatusKind.Error, "목록 읽기 실패", "다시 시도", () => _ = RefreshListAsync()); }
        finally { busy = false; if (!shuttingDown) UpdateState(); }
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");
}
