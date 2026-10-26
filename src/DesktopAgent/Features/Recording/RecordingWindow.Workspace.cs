using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.Recording;

public sealed partial class RecordingWindow
{
    private readonly TextBlock recordClock = new(), recordingCount = new(), detailTitle = new(), detailMeta = new(), retention = new();
    private readonly TextBlock emptyTitle = new(), emptyHint = new();
    private readonly StackPanel emptyContent = new(), diagnostics = new(), consentContent = new();
    private readonly StackPanel resultNavigation = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer resultScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Border consent = new(), captureNotice = new();
    private readonly TextBlock captureClock = new();
    private Button play = null!, copy = null!, summaryTab = null!, transcriptTab = null!, process = null!, cancelAi = null!, cancelFile = null!;
    private readonly ContextMenu moreMenu = new(), libraryMenu = new();
    private bool showingSummary = true, loadingResult, wasRecording;
    private int selectionVersion;
    private Task selectionLoad = Task.CompletedTask;
    private RecordingProcessingState? processingState;
    private readonly StackPanel recordActions = new() { Orientation = Orientation.Horizontal };
    private readonly Grid workspace = new();
    private readonly Border library = new();
    private readonly Grid detail = new();
    private readonly DockPanel readingFooter = new(), navigation = new(), detailHead = new();
    private readonly StackPanel detailTools = new() { Orientation = Orientation.Horizontal };
    private readonly Expander recordingSettings = new();
    private readonly TextBlock recordingHint = new();
    private Button discardRecording = null!, confirmDiscard = null!;
    private readonly StackPanel discardPrompt = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock discardHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly ContextMenu recordingMenu = new();
    private string? contextRecordingId;
    private bool contextPointerTarget;

    private static TextBlock Text(string value, double size = 14, string role = "ink")
    {
        var text = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.55 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme." + role); return text;
    }
    private static void Label(FrameworkElement control, string name) => AutomationProperties.SetName(control, name);
    private static void Accent(Button button)
    {
        button.FontWeight = FontWeights.SemiBold;
        button.SetResourceReference(Control.BorderBrushProperty, "Theme.accent");
        button.SetResourceReference(Control.BackgroundProperty, "Theme.selected");
    }
    private Button Action(Panel parent, string label, Func<Task> action)
    {
        var button = Add(parent, label, action); button.MinHeight = 36; button.Margin = new Thickness(0, 0, 8, 0);
        Label(button, label); return button;
    }
    private Button MenuAction(ContextMenu menu, string title, Func<Task> action)
    {
        // The same guarded action serves mouse, keyboard and the overflow entry.
        var host = new StackPanel(); var command = Add(host, title, action);
        var item = new MenuItem { Header = title }; Label(item, title);
        item.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = command });
        item.Click += (_, _) => command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        menu.Items.Add(item); return command;
    }
    private void BuildWorkspace(Func<RecordingDevice, IRecordingInput> createInput)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopAgent;component/Features/Recording/RecordingStyles.xaml", UriKind.Relative) });
        Title = "회의록"; Width = 960; Height = 690; MinWidth = 620; MinHeight = 540;
        var root = new DockPanel { Margin = new Thickness(22, 8, 22, 18), LastChildFill = true };
        Content = root;
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 18), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        DockPanel.SetDock(recordActions, Dock.Right); top.Children.Add(recordActions);
        recordClock.FontSize = 18; recordClock.VerticalAlignment = VerticalAlignment.Center; recordClock.Margin = new Thickness(0, 0, 12, 0);
        recordActions.Children.Add(recordClock);
        start = Action(recordActions, "녹음 시작", async () => {
            if (devices.SelectedItem is not RecordingDevice device) { recordingSettings.IsExpanded = true; throw new InvalidOperationException("녹음 설정에서 사용할 마이크를 선택해 주세요."); }
            if (trashView.IsChecked == true) { trashView.IsChecked = false; await LoadRowsAsync(); }
            discardPrompt.Visibility = Visibility.Collapsed;
            StopPlayback(); await Task.Run(() => Session.Start(createInput(device), device.Name)); badge.Show();
        }); Accent(start);
        stop = Action(recordActions, "중지·저장", async () => { await Session.StopAsync(); await LoadRowsAsync(Session.CurrentId); }); Accent(stop);
        var heading = new StackPanel(); heading.Children.Add(Text("회의 기록", 23));
        recordingHint.FontSize = 12; recordingHint.TextWrapping = TextWrapping.Wrap; recordingHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted"); heading.Children.Add(recordingHint); top.Children.Add(heading);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        status.FontSize = 12; status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted"); footer.Children.Add(status);
        managementStatus.FontSize = 12; footer.Children.Add(managementStatus);
        cancelFile = Action(footer, "파일 작업 취소", () => { operationCancellation?.Cancel(); return Task.CompletedTask; });
        // Cancellation must remain available while the normal action guard is busy.
        cancelFile.Click += (_, _) => operationCancellation?.Cancel();

        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); root.Children.Add(workspace);
        library.BorderThickness = new Thickness(0, 0, 1, 0); library.Padding = new Thickness(0, 0, 18, 0);
        library.SetResourceReference(Border.BorderBrushProperty, "Theme.rule"); workspace.Children.Add(library);
        var libraryLayout = new DockPanel(); library.Child = libraryLayout;
        var libraryHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(libraryHeader, Dock.Top); libraryLayout.Children.Add(libraryHeader);
        var libraryTools = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(libraryTools, Dock.Right); libraryHeader.Children.Add(libraryTools);
        var libraryMore = Action(libraryTools, "목록", () => { libraryMenu.PlacementTarget = libraryTools; libraryMenu.IsOpen = true; return Task.CompletedTask; });
        libraryMore.ContextMenu = libraryMenu;
        recordingCount.FontSize = 14; recordingCount.VerticalAlignment = VerticalAlignment.Center; libraryHeader.Children.Add(recordingCount);
        refresh = MenuAction(libraryMenu, "마이크·녹음 목록 새로고침", ReloadAsync);
        var trashToggle = new MenuItem { Header = "휴지통 보기 / 돌아가기" };
        trashToggle.Click += (_, _) => { if (!busy && !Session.Active) trashView.IsChecked = !trashView.IsChecked; }; libraryMenu.Items.Add(trashToggle);
        var settings = recordingSettings; settings.Header = "녹음 설정"; settings.Margin = new Thickness(0, 14, 0, 0); settings.Style = (Style)FindResource("RecordingDisclosure");
        DockPanel.SetDock(settings, Dock.Bottom); libraryLayout.Children.Add(settings);
        var settingsBody = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; settings.Content = settingsBody;
        settingsBody.Children.Add(Text("마이크", 12, "muted")); devices.MinHeight = 34; Label(devices, "녹음 마이크"); settingsBody.Children.Add(devices);
        settingsBody.Children.Add(Text("참여자에게 녹음을 알려 주세요. 최대 60분 후 자동 저장됩니다. 창을 숨겨도 녹음은 계속됩니다.", 12, "muted"));
        MenuAction(libraryMenu, "개발용 시험 도구", () => { diagnostics.Visibility = diagnostics.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; return Task.CompletedTask; });
        diagnostics.Visibility = Visibility.Collapsed; diagnostics.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(diagnostics, Dock.Bottom); libraryLayout.Children.Add(diagnostics);
        diagnostics.Children.Add(Text("개발용 합성 자료 · 실제 회의와 무관", 12, "muted"));
        fixture = Add(diagnostics, "합성 시험 자료 만들기", async () => { var item = await Task.Run(store.CreateFixture); await LoadRowsAsync(item.Id); });
        transcribe = Add(diagnostics, "합성 자료 전사 (모형)", async () => { var item = Selected(); transcript = await Task.Run(() => store.TranscribeFixture(item.Id)); showingSummary = false; RenderResult(); });
        summarize = Add(diagnostics, "합성 전사의 요약 (모형)", async () => { var current = transcript ?? throw new InvalidOperationException("먼저 합성 자료를 전사해 주세요."); transcript = await Task.Run(() => store.SummarizeFixture(current)); showingSummary = true; RenderResult(); });
        var audit = new Expander { Header = "최근 파일 작업", Content = new ScrollViewer { Content = history, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        audit.Style = (Style)FindResource("RecordingDisclosure");
        DockPanel.SetDock(audit, Dock.Bottom); libraryLayout.Children.Add(audit);
        MenuAction(libraryMenu, "최근 파일 작업", () => { audit.Visibility = audit.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; audit.IsExpanded = true; return Task.CompletedTask; });
        history.FontSize = 12;
        trashView.Content = "휴지통 보기"; DockPanel.SetDock(trashView, Dock.Bottom); libraryLayout.Children.Add(trashView);
        trashView.Checked += async (_, _) => await ChangeListAsync(); trashView.Unchecked += async (_, _) => await ChangeListAsync();
        recordings.Style = (Style)FindResource("RecordingList");
        ScrollViewer.SetHorizontalScrollBarVisibility(recordings, ScrollBarVisibility.Disabled);
        var rowStyle = new Style(typeof(ListBoxItem), (Style)FindResource("RecordingListItem")); rowStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 12, 10, 12))); rowStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 5)));
        recordings.ItemContainerStyle = rowStyle; Label(recordings, "저장된 회의 기록"); libraryLayout.Children.Add(recordings);
        recordings.SelectionChanged += (_, _) => selectionLoad = LoadSelectionAsync();

        Grid.SetColumn(detail, 1); detail.Margin = new Thickness(24, 0, 0, 0); workspace.Children.Add(detail);
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailHead.Margin = new Thickness(0, 0, 0, 18); detail.Children.Add(detailHead);
        DockPanel.SetDock(detailTools, Dock.Right); detailHead.Children.Add(detailTools);
        play = Action(detailTools, "원본 재생", async () => { if (playbackRequested) StopPlayback(); else await PlayAsync(Selected().Id, 0); });
        var more = Action(detailTools, "더보기", () => { moreMenu.PlacementTarget = detailTools; moreMenu.IsOpen = true; return Task.CompletedTask; }); more.ContextMenu = moreMenu;
        export = MenuAction(moreMenu, "원본 WAV 내보내기", () => ManageAsync("Export"));
        trash = MenuAction(moreMenu, "휴지통으로 보내기", () => ManageAsync("Trash"));
        restore = MenuAction(moreMenu, "선택 녹음 복원", () => ManageAsync("Restore"));
        if (processor is not null) MenuAction(moreMenu, "저장된 전사·요약 다시 열기", ReopenAiAsync);
        var detailLabels = new StackPanel(); detailTitle.FontSize = 20; detailTitle.TextWrapping = TextWrapping.Wrap; detailTitle.FontWeight = FontWeights.SemiBold;
        detailMeta.FontSize = 12; detailMeta.TextWrapping = TextWrapping.Wrap; detailMeta.Margin = new Thickness(0, 5, 0, 0); detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        detailLabels.Children.Add(detailTitle); detailLabels.Children.Add(detailMeta); detailHead.Children.Add(detailLabels);

        navigation.Margin = new Thickness(0, 0, 0, 12); Grid.SetRow(navigation, 1); detail.Children.Add(navigation);
        var processPanel = new StackPanel(); DockPanel.SetDock(processPanel, Dock.Right); navigation.Children.Add(processPanel);
        process = Action(processPanel, "전사 만들기", () => HasProcessingRequest() ? ReopenAiAsync() : PrepareAiAsync(transcript is not null)); Accent(process);
        summaryTab = Action(resultNavigation, "요약", () => { showingSummary = true; RenderResult(); return Task.CompletedTask; });
        transcriptTab = Action(resultNavigation, "전사", () => { showingSummary = false; RenderResult(); return Task.CompletedTask; }); navigation.Children.Add(resultNavigation);

        var aiLayout = new StackPanel(); Grid.SetRow(aiLayout, 2); detail.Children.Add(aiLayout); aiLayout.Children.Add(aiPanel);
        aiStatus.FontSize = 12; aiStatus.Margin = new Thickness(0, 0, 0, 8); aiPanel.Children.Add(aiStatus);
        consent.Padding = new Thickness(14); consent.Margin = new Thickness(0, 0, 0, 12); consent.CornerRadius = new CornerRadius(10);
        consent.SetResourceReference(Border.BackgroundProperty, "Theme.hover"); consent.Child = consentContent; consent.Visibility = Visibility.Collapsed; aiPanel.Children.Add(consent);
        consentContent.Children.Add(Text("전송 내용 확인", 16)); aiPreview.FontSize = 12; aiPreview.Margin = new Thickness(0, 8, 0, 12);
        consentContent.Children.Add(new ScrollViewer { Content = aiPreview, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var consentActions = new WrapPanel(); consentContent.Children.Add(consentActions);
        aiConfirm = Action(consentActions, "내용·비용 확인 후 전송", ConfirmAiAsync); Accent(aiConfirm);
        Action(consentActions, "돌아가기", () => { approvedRecording = null; consent.Visibility = Visibility.Collapsed; aiPreview.Text = ""; aiStatus.Text = "전송하지 않았습니다."; return Task.CompletedTask; });
        cancelAi = new Button { Content = "처리 중단", MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        cancelAi.Click += (_, _) => { aiCancellation?.Cancel(); approvedRecording = null; consent.Visibility = Visibility.Collapsed; aiStatus.Text = "중단 요청 중 · 원본은 보존됩니다. 전송·비용 결과를 확인하고 있습니다."; }; aiPanel.Children.Add(cancelAi);
        aiPanel.Visibility = processor is null ? Visibility.Collapsed : Visibility.Visible;

        var reading = new Grid(); Grid.SetRow(reading, 3); detail.Children.Add(reading);
        resultScroll.Content = results; resultScroll.Padding = new Thickness(0, 4, 12, 12); Label(resultScroll, "회의록 본문"); reading.Children.Add(resultScroll);
        emptyContent.VerticalAlignment = VerticalAlignment.Center; emptyContent.Margin = new Thickness(8, 24, 20, 24);
        emptyTitle.FontSize = 23; emptyTitle.TextWrapping = TextWrapping.Wrap; emptyHint.FontSize = 14; emptyHint.LineHeight = 23; emptyHint.TextWrapping = TextWrapping.Wrap;
        emptyHint.Margin = new Thickness(0, 10, 0, 0); emptyHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        emptyContent.Children.Add(emptyTitle); emptyContent.Children.Add(emptyHint); reading.Children.Add(emptyContent);
        captureNotice.SetResourceReference(Border.BackgroundProperty, "Theme.solid"); captureNotice.Visibility = Visibility.Collapsed;
        var capture = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28) };
        capture.Children.Add(Text("녹음 중", 23)); captureClock.FontSize = 48; captureClock.Margin = new Thickness(0, 12, 0, 12); capture.Children.Add(captureClock);
        capture.Children.Add(Text("회의에 집중하세요. 중지하면 이 PC에 저장됩니다.\n창을 숨겨도 녹음은 계속됩니다.", 14, "muted"));
        discardRecording = Action(capture, "저장하지 않고 중단", () => {
            discardHint.Text = "현재 녹음을 버릴까요? 저장되지 않으며 되돌릴 수 없습니다.\n확인 전까지 녹음은 계속됩니다.";
            discardPrompt.Visibility = Visibility.Visible;
            Dispatcher.InvokeAsync(() => confirmDiscard.BringIntoView()); return Task.CompletedTask;
        });
        discardRecording.HorizontalAlignment = HorizontalAlignment.Left; discardRecording.Margin = new Thickness(0, 20, 0, 0);
        discardPrompt.Margin = new Thickness(0, 12, 0, 0); discardHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted"); discardPrompt.Children.Add(discardHint);
        var discardActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; discardPrompt.Children.Add(discardActions);
        confirmDiscard = Action(discardActions, "녹음 버리기", async () => {
            try { await Session.DiscardAsync(); }
            catch { discardHint.Text = "녹음을 중단하지 못했습니다. 아직 녹음 중입니다. 다시 시도하거나 ‘중지·저장’을 이용해 주세요."; throw; }
            discardPrompt.Visibility = Visibility.Collapsed;
            await LoadRowsAsync(); badge.Hide();
        });
        confirmDiscard.SetResourceReference(Control.ForegroundProperty, "Theme.danger");
        Action(discardActions, "계속 녹음", () => { discardPrompt.Visibility = Visibility.Collapsed; return Task.CompletedTask; });
        capture.Children.Add(discardPrompt);
        captureNotice.Child = new ScrollViewer { Content = capture, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; reading.Children.Add(captureNotice);
        readingFooter.Margin = new Thickness(0, 8, 0, 0); Grid.SetRow(readingFooter, 4); detail.Children.Add(readingFooter);
        var copyPanel = new StackPanel(); DockPanel.SetDock(copyPanel, Dock.Right); readingFooter.Children.Add(copyPanel);
        copy = Action(copyPanel, "본문 복사", () => { CopyCurrent(); return Task.CompletedTask; });
        retention.FontSize = 12; retention.TextWrapping = TextWrapping.Wrap; retention.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted"); readingFooter.Children.Add(retention);
        SizeChanged += (_, _) => { workspace.ColumnDefinitions[0].Width = new GridLength(ActualWidth < 800 ? 180 : 230); detail.Margin = new Thickness(ActualWidth < 800 ? 16 : 24, 0, 0, 0); };
        ConfigureRecordingContextMenu();
        RenderResult();
    }

    private async Task LoadSelectionAsync()
    {
        int version = ++selectionVersion; var info = (recordings.SelectedItem as Row)?.Info;
        transcript = null; persistedTranscript = null; resultExpiresAt = null; processingState = null; approvedRecording = null; aiPreview.Text = ""; aiStatus.Text = "";
        consent.Visibility = Visibility.Collapsed; StopPlayback(); loadingResult = false; showingSummary = true; RenderResult();
        if (info is null || processor is null || info.DeletedAt is not null || info.DurationSeconds <= 0 || info.DurationSeconds > 300) { UpdateWorkspaceState(); return; }
        loadingResult = true; aiStatus.Text = "저장된 결과를 불러오는 중…"; UpdateWorkspaceState();
        try
        {
            var state = await processor.ReopenAsync(info.Id);
            if (!shuttingDown && version == selectionVersion) ShowProcessing(state);
        }
        catch { if (!shuttingDown && version == selectionVersion) aiStatus.Text = "저장된 결과를 열지 못했습니다. 더보기에서 다시 열어 주세요. 원본은 보존됩니다."; }
        finally { if (version == selectionVersion && !shuttingDown) { loadingResult = false; UpdateWorkspaceState(); } }
    }

    private void UpdateWorkspaceState()
    {
        if (play is null) return;
        bool active = Session.Active, available = !busy && !active && !loadingResult && aiCancellation is null;
        var info = (recordings.SelectedItem as Row)?.Info;
        start.Visibility = active ? Visibility.Collapsed : Visibility.Visible; stop.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        recordClock.Text = active ? Clock(Session.Seconds) : ""; captureClock.Text = Clock(Session.Seconds);
        captureNotice.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        discardRecording.IsEnabled = confirmDiscard.IsEnabled = active && !busy;
        discardRecording.Visibility = discardPrompt.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (!active) discardPrompt.Visibility = Visibility.Collapsed;
        detailTools.Visibility = navigation.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        aiPanel.Visibility = active || processor is null ? Visibility.Collapsed : Visibility.Visible;
        readingFooter.Visibility = active || approvedRecording is not null ? Visibility.Collapsed : Visibility.Visible;
        if (active) { detailTitle.Text = "새 회의 녹음 중"; detailMeta.Text = Session.DeviceName; }
        recordingHint.Text = devices.SelectedItem is RecordingDevice ? "녹음부터 요약까지, 회의별로 모아 보세요." : "마이크가 없습니다. 녹음 설정에서 장치를 확인해 주세요.";
        play.IsEnabled = available && info is { DeletedAt: null };
        play.Content = playbackRequested ? "재생 중지" : "원본 재생";
        export.IsEnabled = trash.IsEnabled = available && info is { DeletedAt: null };
        restore.IsEnabled = available && info?.DeletedAt is not null;
        summaryTab.IsEnabled = transcriptTab.IsEnabled = available;
        process.Visibility = processor is not null && info is { DeletedAt: null } && transcript?.Summary.Length is not > 0 ? Visibility.Visible : Visibility.Collapsed;
        process.Content = HasProcessingRequest() ? "처리 상태 확인" : transcript is null ? "전사 만들기" : "요약 만들기";
        process.IsEnabled = available && info is { DurationSeconds: > 0 and <= 300 } && approvedRecording is null;
        cancelAi.Visibility = aiCancellation is null ? Visibility.Collapsed : Visibility.Visible;
        cancelFile.Visibility = operationCancellation is null ? Visibility.Collapsed : Visibility.Visible;
        copy.Visibility = (showingSummary ? transcript?.Summary.Length is > 0 : transcript?.Segments.Length is > 0) ? Visibility.Visible : Visibility.Collapsed; copy.IsEnabled = available;
        if (aiConfirm is not null) aiConfirm.IsEnabled = available && approvedRecording is not null;
        // ConfirmAiCore clears approval before making a request; only that state may expose consent.
        consent.Visibility = approvedRecording is null ? Visibility.Collapsed : Visibility.Visible;
        recordingCount.Text = (trashView.IsChecked == true ? "휴지통" : "저장된 기록") + "  " + recordings.Items.Count;
    }

    private bool HasProcessingRequest() => (transcript is null ? processingState?.TranscriptionId : processingState?.SummaryId) is not null;

    private void ConfigureRecordingContextMenu()
    {
        recordings.ContextMenu = recordingMenu;
        var delete = new MenuItem { Header = "삭제", ToolTip = "휴지통으로 이동합니다. 원본을 보존하며 복원할 수 있습니다." };
        var recover = new MenuItem { Header = "복원" };
        delete.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = trash });
        recover.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(IsEnabled)) { Source = restore });
        delete.Click += (_, _) => RunContextCommand(trash); recover.Click += (_, _) => RunContextCommand(restore);
        recordingMenu.Items.Add(delete); recordingMenu.Items.Add(recover);
        recordings.PreviewMouseRightButtonDown += (_, e) => contextPointerTarget = PrepareRecordingContext(e.OriginalSource as DependencyObject, false);
        recordings.ContextMenuOpening += (_, e) => {
            bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
            bool valid = keyboard ? PrepareRecordingContext(Keyboard.FocusedElement as DependencyObject, true)
                : contextPointerTarget && !busy && !Session.Active && contextRecordingId == (recordings.SelectedItem as Row)?.Info.Id;
            contextPointerTarget = false;
            if (!valid)
            { e.Handled = true; return; }
        };
        recordingMenu.Opened += (_, _) => {
            bool deleted = (recordings.SelectedItem as Row)?.Info.DeletedAt is not null;
            delete.Visibility = deleted ? Visibility.Collapsed : Visibility.Visible;
            recover.Visibility = deleted ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    internal bool PrepareRecordingContext(DependencyObject? source, bool keyboard)
    {
        contextRecordingId = null;
        if (busy || Session.Active || shuttingDown) return false;
        var item = source is null ? null : ItemsControl.ContainerFromElement(recordings, source) as ListBoxItem;
        var row = item?.Content as Row ?? (keyboard ? recordings.SelectedItem as Row : null);
        if (row is null) return false;
        recordings.SelectedItem = row; contextRecordingId = row.Info.Id;
        return true;
    }

    private void RunContextCommand(Button command)
    {
        if (contextRecordingId is null || contextRecordingId != (recordings.SelectedItem as Row)?.Info.Id || !command.IsEnabled) return;
        command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task CaptureFinishedAsync()
    {
        busy = true;
        try { await LoadRowsAsync(Session.CurrentId); }
        catch { if (!shuttingDown) status.Text = "녹음이 끝났습니다. 목록을 새로고침해 저장 상태를 확인해 주세요."; }
        finally { busy = false; if (!shuttingDown) UpdateState(); }
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");
}
