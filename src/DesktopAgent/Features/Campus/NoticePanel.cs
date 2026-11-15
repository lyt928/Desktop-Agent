using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Campus;

// '공지에서 찾기' in the planner window's detail panel (docs/features/menu-redesign.md 7-1e; replaces AnnouncementWindow).
// Tabs 새 공지 | 등록한 공지, and the original-notice view with ‹ 뒤로. Parsing (AnnouncementParser), saving
// (AnnouncementImport) and the checks before saving are the same as the old window.
/// <summary>
/// Where the text came from when it is not a pasted notice (7-3b: a sentence from the recording window).
/// The reference date resolves '다음 주 화요일' against the meeting; Source/SourceRef go into the saved items as the
/// chat registration did (stable ids from the reference, so the same sentence cannot be registered twice), and
/// Revalidate runs right before saving (the transcript or summary must not have changed or expired).
/// </summary>
internal sealed record NoticeOrigin(DateOnly ReferenceDate, WorkItemSource Source, string SourceRef, Func<Task>? Revalidate);

internal sealed class NoticePanel : UserControl
{
    private enum Mode { New, Registered, Source }

    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private readonly LocalProvider provider;
    private readonly TextBox notice = new() { MaxLength = 8000 };
    private readonly TextBlock noticeHint = new() { Text = "공지 원문 붙여넣기", FontSize = 13, Margin = new Thickness(11, 8, 0, 0), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel cards = new();
    private readonly TextBlock foundCount = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly StackPanel foundHeader = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button save = new();
    private readonly StackPanel history = new();
    private readonly RadioButton newTab = new() { Content = "새 공지" }, registeredTab = new() { Content = "등록한 공지" };
    private readonly Border tabs;
    private readonly Grid pages = new();
    private readonly FrameworkElement newPage, registeredPage;
    private readonly ContentControl sourcePage = new() { Focusable = false };
    private readonly List<DraftCard> editors = new();
    private string analyzedText = "";
    private NoticeOrigin? origin;
    private bool busy;
    private bool switching;
    private Mode mode = Mode.New;
    private Mode beforeSource = Mode.New;

    /// <summary>Status line of the planner window (plan B).</summary>
    internal Action<StatusKind?, string?, string?, Action?>? Status { get; set; }
    /// <summary>The close button: the planner runs the unsaved check and closes the panel.</summary>
    internal Action? CloseRequested { get; set; }

    private Window Host => Window.GetWindow(this) ?? Application.Current.MainWindow;

    internal NoticePanel()
    {
        provider = ((App)Application.Current).WorkItems;
        var root = new DockPanel { Margin = new Thickness(16, 14, 16, 12) };

        // Head: clipboard-list icon + '공지에서 찾기' + close (28px).
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var close = new Button { Width = 28, Height = 28, ToolTip = "닫기" };
        close.SetResourceReference(StyleProperty, "Ui.Button.Icon");
        UiPart.SetIcon(close, "x");
        System.Windows.Automation.AutomationProperties.SetName(close, "공지에서 찾기 닫기");
        close.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        var icon = new LucideIcon { Kind = "clipboard-list", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        DockPanel.SetDock(icon, Dock.Left); head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = "공지에서 찾기", FontSize = 15, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

        // 새 공지 | 등록한 공지
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var tab in new[] { newTab, registeredTab })
        {
            tab.GroupName = "notice-tabs-" + GetHashCode();
            tab.SetResourceReference(StyleProperty, "Ui.Tab");
            group.Children.Add(tab);
        }
        newTab.IsChecked = true;
        newTab.Checked += (_, _) => { if (!switching) ShowMode(Mode.New); };
        registeredTab.Checked += async (_, _) => { if (!switching) { ShowMode(Mode.Registered); await RefreshHistoryAsync(); } };
        tabs = new Border { Child = group, Margin = new Thickness(0, 0, 0, 10) };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        DockPanel.SetDock(tabs, Dock.Top); root.Children.Add(tabs);

        newPage = BuildNewPage();
        registeredPage = new ScrollViewer { Content = history, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        pages.Children.Add(newPage); pages.Children.Add(registeredPage); pages.Children.Add(sourcePage);
        root.Children.Add(pages);
        Content = root;
        ShowMode(Mode.New);
    }

    private FrameworkElement BuildNewPage()
    {
        var page = new DockPanel();
        // Bottom (fixed): 취소 · 선택한 N개 등록.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = new Button { Content = "취소", Margin = new Thickness(0, 0, 6, 0) };
        cancel.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        cancel.Click += (_, _) => CloseRequested?.Invoke();
        save.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        UiPart.SetIcon(save, "check");
        save.Click += async (_, _) => await SaveAsync();
        actions.Children.Add(cancel); actions.Children.Add(save);
        DockPanel.SetDock(actions, Dock.Bottom); page.Children.Add(actions);

        var body = new StackPanel();
        // Original text: multi-line, starts at 88px, grows and scrolls inside the panel.
        notice.SetResourceReference(StyleProperty, "Ui.TextArea");
        notice.MinHeight = 88; notice.MaxHeight = 220;
        System.Windows.Automation.AutomationProperties.SetName(notice, "공지 원문");
        noticeHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        notice.TextChanged += (_, _) => noticeHint.Visibility = notice.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        body.Children.Add(new Grid { Children = { notice, noticeHint } });

        // 클립보드에서 붙여넣기 (analyses right away) · 다시 분석. Typing does not analyse by itself (same as the old window).
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var paste = new Button { Content = "클립보드에서 붙여넣기", Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 4, 0) };
        paste.SetResourceReference(StyleProperty, "Ui.Button");
        UiPart.SetIcon(paste, "clipboard-list");
        paste.Click += (_, _) => PasteText();
        var parse = new Button { Content = "다시 분석", Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0) };
        parse.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        UiPart.SetIcon(parse, "refresh-cw");
        parse.Click += (_, _) => ParseText();
        buttons.Children.Add(paste); buttons.Children.Add(parse);
        body.Children.Add(buttons);

        // 찾은 항목 N + cards.
        var label = new TextBlock { Text = "찾은 항목", FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        foundCount.FontFamily = AppTheme.PixelMonoFont;
        foundCount.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        foundHeader.Children.Add(label); foundHeader.Children.Add(foundCount);
        body.Children.Add(foundHeader);
        body.Children.Add(cards);
        page.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        UpdateSaveButton();
        return page;
    }

    private void ShowMode(Mode value)
    {
        mode = value;
        newPage.Visibility = value == Mode.New ? Visibility.Visible : Visibility.Collapsed;
        registeredPage.Visibility = value == Mode.Registered ? Visibility.Visible : Visibility.Collapsed;
        sourcePage.Visibility = value == Mode.Source ? Visibility.Visible : Visibility.Collapsed;
        tabs.Visibility = value == Mode.Source ? Visibility.Collapsed : Visibility.Visible;
        switching = true;
        if (value == Mode.New) newTab.IsChecked = true;
        if (value == Mode.Registered) registeredTab.IsChecked = true;
        switching = false;
    }

    private void SetStatus(StatusKind? kind, string? text, string? action = null, Action? run = null) => Status?.Invoke(kind, text, action, run);

    // ---- State the planner asks about ---------------------------------------------------------------

    /// <summary>Original text or found cards are still here (not registered).</summary>
    internal bool IsDirty => notice.Text.Trim().Length > 0 || editors.Count > 0;

    /// <summary>Unsaved check before the panel closes or another item opens. True when nothing is lost or the user discards it.</summary>
    internal bool TryLeave()
    {
        if (!IsDirty) return true;
        var answer = ProductDialog.Show(Host, "공지 분석 내용 버리기 · '아니요'면 계속 편집", "공지에서 찾기",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    /// <summary>Back to an empty 새 공지 tab (after the panel closed).</summary>
    internal void Reset()
    {
        notice.Clear(); analyzedText = ""; origin = null;
        editors.Clear(); cards.Children.Clear();
        sourcePage.Content = null;
        UpdateSaveButton();
        ShowMode(Mode.New);
    }

    /// <summary>The drop window's text: into the original box and analysed.</summary>
    internal void LoadText(string text, NoticeOrigin? from = null)
    {
        ShowMode(Mode.New);
        origin = from;
        notice.Text = text;
        ParseText();
    }

    /// <summary>
    /// Review cards rebuilt from the dashboard's waiting list. The original text was never kept, so the box only
    /// names the source; saving still goes through the normal confirmation.
    /// </summary>
    internal void LoadDrafts(IReadOnlyList<AnnouncementDraft> drafts, string sourceNote)
    {
        ShowMode(Mode.New);
        origin = null;
        notice.Text = sourceNote;
        analyzedText = sourceNote;
        SetCards(drafts.Select(draft => draft with { OriginalText = sourceNote }));
        SetStatus(StatusKind.Info, $"확인 대기에서 항목 {drafts.Count}개 가져옴 · 종류·날짜·내용 확인");
    }

    // ---- 새 공지 ------------------------------------------------------------------------------------

    private void PasteText()
    {
        if (!Clipboard.ContainsText()) { SetStatus(StatusKind.Warning, "클립보드에 글 없음"); return; }
        string text = Clipboard.GetText();
        if (text.Length > 8000) { SetStatus(StatusKind.Error, "공지는 8,000자 이내로 붙여넣기"); return; }
        origin = null; // a pasted notice is no longer the meeting sentence
        notice.Text = text;
        ParseText();
    }

    private void ParseText()
    {
        try
        {
            AnnouncementDraft[] drafts = (origin is null ? AnnouncementParser.ParseAll(notice.Text)
                : AnnouncementParser.ParseAll(notice.Text, origin.ReferenceDate)).ToArray();
            analyzedText = notice.Text;
            SetCards(drafts);
            if (drafts.Length == 0) SetStatus(StatusKind.Info, "찾은 항목 없음 · 원문 확인");
            else if (drafts.Any(draft => draft.Kind != AnnouncementKind.Todo && draft.DueDate is null && draft.StartDate is null))
                SetStatus(StatusKind.Warning, $"공지 분석 완료 · 항목 {drafts.Length}개 · 날짜 빈 카드 확인");
            else SetStatus(StatusKind.Info, $"공지 분석 완료 · 항목 {drafts.Length}개");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Notice parse failed: " + ex);
            SetStatus(StatusKind.Error, "공지 분석 실패", "다시 시도", ParseText);
        }
    }

    private void SetCards(IEnumerable<AnnouncementDraft> drafts)
    {
        editors.Clear(); cards.Children.Clear();
        int index = 0;
        foreach (var draft in drafts)
        {
            var card = new DraftCard(draft, UpdateSaveButton) { Index = index++ };
            editors.Add(card); cards.Children.Add(card.Root);
        }
        UpdateSaveButton();
    }

    private void UpdateSaveButton()
    {
        int selected = editors.Count(editor => editor.Selected);
        save.Content = $"선택한 {selected}개 등록";
        save.IsEnabled = selected > 0 && !busy;
        foundCount.Text = editors.Count.ToString(CultureInfo.InvariantCulture);
        foundHeader.Visibility = editors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task SaveAsync()
    {
        if (busy) return;
        var selected = editors.Where(editor => editor.Selected).ToArray();
        if (selected.Length == 0) { SetStatus(StatusKind.Warning, "등록할 항목 선택"); return; }
        if (notice.Text != analyzedText) { SetStatus(StatusKind.Warning, "원문이 바뀜 · 다시 분석 필요", "다시 분석", ParseText); return; }
        // Same checks as the old window, before anything is saved.
        foreach (var editor in selected)
        {
            if (Check(editor.ToDraft(notice.Text)) is string problem)
            {
                editor.Expand();
                editor.Root.BringIntoView();
                SetStatus(StatusKind.Error, problem);
                return;
            }
        }
        busy = true; UpdateSaveButton();
        SetStatus(StatusKind.Info, "등록 중");
        int todos = 0, events = 0;
        try
        {
            foreach (var editor in selected)
            {
                var draft = editor.ToDraft(notice.Text);
                if (origin is null) await AnnouncementImport.SaveAnyAsync(provider, draft);
                else
                {
                    // Same rules as the chat registration: source still valid, one stable id per item.
                    if (origin.Revalidate is not null) await origin.Revalidate();
                    var id = OriginId(origin, editor.Index);
                    if (await provider.GetAsync(id) is not null) throw new DuplicateOriginException();
                    await AnnouncementImport.SaveAnyAsync(provider, draft, origin.Source, id);
                }
                if (draft.Kind == AnnouncementKind.Event) events++; else todos++;
                editors.Remove(editor); cards.Children.Remove(editor.Root);
            }
            string detail = todos > 0 && events > 0 ? $" · 할 일 {todos} · 일정 {events}" : "";
            SetStatus(StatusKind.Success, $"{todos + events}개 등록됨{detail}");
            // Nothing left to review: show what was registered (and the box no longer holds unsaved work).
            if (editors.Count == 0)
            {
                notice.Clear(); analyzedText = "";
                ShowMode(Mode.Registered);
                await RefreshHistoryAsync();
            }
        }
        catch (Exception ex)
        {
            // Cards already registered left the list; the failed one and the rest stay for another try.
            System.Diagnostics.Trace.WriteLine("Notice save failed: " + ex);
            string done = todos + events > 0 ? $" · {todos + events}개는 등록됨" : "";
            if (ex is DuplicateOriginException) SetStatus(StatusKind.Warning, $"이미 등록한 회의록 문장{done}");
            else if (origin is not null && ex is InvalidOperationException) SetStatus(StatusKind.Error, $"회의록 결과가 바뀜 · 회의록에서 다시 보내기{done}");
            else SetStatus(StatusKind.Error, ex is ArgumentException ? $"등록 실패 · 카드 내용 확인{done}" : $"등록 실패{done}", "다시 시도", () => _ = SaveAsync());
        }
        finally { busy = false; UpdateSaveButton(); }
    }

    // The chat registration's id rule (source + "-schedule:" + reference), one per found card.
    private static Guid OriginId(NoticeOrigin from, int index) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
        from.Source.ToString().ToLowerInvariant() + "-schedule:" + from.SourceRef + (index == 0 ? "" : ":" + index.ToString(CultureInfo.InvariantCulture)))).AsSpan(0, 16));

    private sealed class DuplicateOriginException : Exception;

    private static string? Check(AnnouncementDraft draft)
    {
        string name = $"'{draft.Title}'";
        if (string.IsNullOrWhiteSpace(draft.Title)) return "이름이 빈 카드 있음";
        if (draft.Kind == AnnouncementKind.DeadlineTodo && draft.DueDate is null) return $"{name} 마감일 확인 · 날짜가 없으면 종류를 '할 일'로";
        if (draft.Kind == AnnouncementKind.Event && draft.StartDate is null) return $"{name} 날짜 선택";
        if (draft.Kind == AnnouncementKind.Todo && draft.DueDate is null && (draft.StartDate is not null || draft.DueTime is not null))
            return $"{name} 시작일·시각은 기한 날짜와 함께 사용";
        if (draft.StartDate > draft.DueDate) return $"{name} 시작일이 마감·종료일보다 늦음";
        if (draft.Kind == AnnouncementKind.Event && draft.StartTime is null && draft.DueTime is not null) return $"{name} 종료 시각은 시작 시각과 함께 사용";
        if (draft.StartDate?.Date == draft.DueDate?.Date && draft.StartTime is string start && draft.DueTime is string end && string.CompareOrdinal(start, end) > 0)
            return $"{name} 시작 시각이 마감 시각보다 늦음";
        if (draft.StartTime is not null && draft.StartDate is null) return $"{name} 시작 시각은 시작일과 함께 사용";
        foreach (string? time in new[] { draft.StartTime, draft.DueTime })
            if (time is not null && !System.Text.RegularExpressions.Regex.IsMatch(time, @"^(?:[01]\d|2[0-3]):[0-5]\d$"))
                return $"{name} 시각은 24시간제 HH:mm";
        return null;
    }

    // ---- 등록한 공지 ---------------------------------------------------------------------------------

    private async Task RefreshHistoryAsync()
    {
        try
        {
            var items = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Todo, IncludeUnscheduled = true });
            history.Children.Clear();
            foreach (var item in items.Reverse())
            {
                if (AnnouncementImport.ReadSource(item) is not AnnouncementSource source) continue;
                history.Children.Add(HistoryRow(item, source));
            }
            if (history.Children.Count == 0)
                history.Children.Add(new EmptyState { Icon = "clipboard-list", Title = "등록한 공지 없음", Text = "새 공지에 원문을 붙여넣고 항목을 등록하면 여기에 모임" });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Notice history failed: " + ex);
            SetStatus(StatusKind.Error, "등록한 공지 목록 읽기 실패", "다시 시도", () => _ = RefreshHistoryAsync());
        }
    }

    // 32px row: title · registered date (Galmuri Mono). Opens the original notice.
    private FrameworkElement HistoryRow(WorkItem item, AnnouncementSource source)
    {
        var row = new Border { Height = 32, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Focusable = true, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        var line = new DockPanel();
        var date = new TextBlock { Text = item.CreatedAt.ToLocalTime().ToString("MM.dd", CultureInfo.InvariantCulture), FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        date.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(date, Dock.Right); line.Children.Add(date);
        line.Children.Add(new TextBlock { Text = item.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = item.Title });
        row.Child = line;
        System.Windows.Automation.AutomationProperties.SetName(row, item.Title + " 원본 공지");
        void Open() => ShowSource(item.Title, source, null);
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(); };
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Open(); } };
        return row;
    }

    // ---- 원본 공지 --------------------------------------------------------------------------------

    /// <summary>The original notice of a registered to-do. <paramref name="back"/> overrides ‹ 뒤로 (default: the previous tab).</summary>
    internal async Task<bool> ShowSourceAsync(Guid id, Action? back)
    {
        try
        {
            var item = await provider.GetAsync(id);
            var source = item is null ? null : AnnouncementImport.ReadSource(item);
            if (item is null || source is null) throw new InvalidOperationException("No announcement source for " + id);
            ShowSource(item.Title, source, back);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Notice source failed: " + ex);
            SetStatus(StatusKind.Error, "원본 공지 열기 실패");
            return false;
        }
    }

    private void ShowSource(string title, AnnouncementSource source, Action? back)
    {
        if (mode != Mode.Source) beforeSource = mode;
        var body = new StackPanel();
        var backButton = new Button { Content = "뒤로", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 8) };
        backButton.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        UiPart.SetIcon(backButton, "chevron-left");
        backButton.Click += (_, _) => { if (back is not null) back(); else ShowMode(beforeSource); };
        body.Children.Add(backButton);
        body.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        void Section(string label, string text)
        {
            var caption = new TextBlock { Text = label };
            caption.SetResourceReference(StyleProperty, "Ui.FieldLabel");
            body.Children.Add(caption);
            var content = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), FontSize = 13, Margin = new Thickness(-2, 0, 0, 12) };
            content.SetResourceReference(TextBox.ForegroundProperty, "Theme.ink");
            body.Children.Add(content);
        }
        Section("제출 형식", source.Format.Length == 0 ? "미기재" : source.Format);
        Section("확인한 요구사항", source.Requirements.Length == 0 ? "없음" : source.Requirements);
        Section("붙여넣은 원문", source.OriginalText);
        sourcePage.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        ShowMode(Mode.Source);
    }

    /// <summary>Leaves the original-notice view for the tab shown before it.</summary>
    internal void LeaveSource() { if (mode == Mode.Source) ShowMode(beforeSource); }

    // ---- One found item ---------------------------------------------------------------------------

    private sealed class DraftCard
    {
        public readonly Border Root;
        /// <summary>Position in the analysis result (stable ids for meeting sentences).</summary>
        public int Index { get; init; }
        private readonly CheckBox selected = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        private readonly TextBlock heading = new() { FontSize = 13, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // Order matches AnnouncementKind.
        private readonly ComboBox kind = new() { Height = 24, MinHeight = 24, FontSize = 12, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = new[] { "할 일", "기한 할 일", "일정" } };
        private readonly Button expand = new() { Width = 28, Height = 28, Margin = new Thickness(2, 0, 0, 0) };
        private readonly TextBlock summary = new() { FontSize = 12, Tag = "ThemeTitle", TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(26, 2, 0, 0) };
        private readonly StackPanel details = new() { Margin = new Thickness(26, 8, 0, 2), Visibility = Visibility.Collapsed };
        private readonly TextBox subject = Input("과목", 120), title = Input("제목", 200), startTime = Input("시작 시각", 5), dueTime = Input("기한 시각", 5),
            location = Input("장소", 200), format = Input("제출 형식", 120);
        private readonly TextBox requirements = new() { MaxLength = 8000 };
        private readonly DatePicker startDate = new ThemedDatePicker(), dueDate = new ThemedDatePicker();
        private readonly TextBlock titleLabel = Label(""), startLabel = Label(""), startTimeLabel = Label(""), dueLabel = Label(""), dueTimeLabel = Label(""), locationLabel = Label("장소 · 선택");
        private readonly FrameworkElement locationField;

        public bool Selected => selected.IsChecked == true;
        private AnnouncementKind Kind => (AnnouncementKind)Math.Max(0, kind.SelectedIndex);

        public DraftCard(AnnouncementDraft draft, Action selectionChanged)
        {
            var panel = new StackPanel();
            Root = new Border { Child = panel, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 0, 0, 8) };

            // Row 1: check · title · kind ▾ · expand.
            var top = new DockPanel();
            System.Windows.Automation.AutomationProperties.SetName(selected, "등록할 항목 선택");
            DockPanel.SetDock(selected, Dock.Left); top.Children.Add(selected);
            expand.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Icon");
            DockPanel.SetDock(expand, Dock.Right); top.Children.Add(expand);
            System.Windows.Automation.AutomationProperties.SetName(kind, "종류");
            DockPanel.SetDock(kind, Dock.Right); top.Children.Add(kind);
            top.Children.Add(heading);
            panel.Children.Add(top);
            // Row 2: Galmuri Mono summary.
            summary.FontFamily = AppTheme.PixelMonoFont;
            summary.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            panel.Children.Add(summary);
            // Date chosen from context: one plan-B line (주의 tag only coloured).
            if (draft.DateInferred)
                panel.Children.Add(new StatusLine { Kind = StatusKind.Warning, Text = "연도 없음 · 날짜 확인", MinHeight = 24, FontSize = 12, Margin = new Thickness(26, 2, 0, 0) });

            // Details: every field of the old card. Dates stretch, times are 80px.
            details.Children.Add(Field(Label("과목"), subject));
            details.Children.Add(Field(titleLabel, title));
            details.Children.Add(DateTimeRow(startLabel, startDate, startTimeLabel, startTime));
            details.Children.Add(DateTimeRow(dueLabel, dueDate, dueTimeLabel, dueTime));
            locationField = Field(locationLabel, location);
            details.Children.Add(locationField);
            details.Children.Add(Field(Label("제출 형식"), format));
            requirements.SetResourceReference(FrameworkElement.StyleProperty, "Ui.TextArea");
            System.Windows.Automation.AutomationProperties.SetName(requirements, "요구사항");
            details.Children.Add(Field(Label("요구사항"), requirements));
            panel.Children.Add(details);

            kind.SelectedIndex = (int)draft.Kind;
            subject.Text = draft.Subject; title.Text = draft.Title;
            startDate.SelectedDate = draft.StartDate; startTime.Text = draft.StartTime ?? "";
            dueDate.SelectedDate = draft.DueDate; dueTime.Text = draft.DueTime ?? "";
            location.Text = draft.Location; format.Text = draft.Format; requirements.Text = draft.Requirements;

            selected.Checked += (_, _) => { Paint(); selectionChanged(); };
            selected.Unchecked += (_, _) => { Paint(); selectionChanged(); };
            expand.Click += (_, _) => SetExpanded(details.Visibility != Visibility.Visible);
            kind.SelectionChanged += (_, _) => { ApplyKind(); Refresh(); };
            title.TextChanged += (_, _) => Refresh();
            foreach (var box in new[] { startTime, dueTime, location }) box.TextChanged += (_, _) => Refresh();
            startDate.SelectedDateChanged += (_, _) => Refresh();
            dueDate.SelectedDateChanged += (_, _) => Refresh();
            ApplyKind(); Refresh(); Paint();
            // Collapsed unless it needs a check: a date taken from context, or a kind whose date is missing.
            SetExpanded(draft.DateInferred || (draft.Kind == AnnouncementKind.Event && draft.StartDate is null) ||
                (draft.Kind == AnnouncementKind.DeadlineTodo && draft.DueDate is null));
        }

        public void Expand() => SetExpanded(true);

        private void SetExpanded(bool open)
        {
            details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            UiPart.SetIcon(expand, open ? "chevron-down" : "chevron-right");
            expand.ToolTip = open ? "접기" : "펼치기";
            System.Windows.Automation.AutomationProperties.SetName(expand, open ? "편집 칸 접기" : "편집 칸 펼치기");
        }

        // Selected: accent border; otherwise the default edge.
        private void Paint() => Root.SetResourceReference(Border.BorderBrushProperty, Selected ? "Theme.accent" : "Theme.edge");

        // '11.18 (화) 18:00 · 공학관 301' for an event, '11.17 (월) 24:00 기한' for a to-do.
        private void Refresh()
        {
            heading.Text = string.IsNullOrWhiteSpace(title.Text) ? "이름 없음" : title.Text;
            heading.ToolTip = heading.Text;
            string Day(DateTime? date, string time) => date is DateTime d ? (d.ToString("MM.dd (ddd)", Korean) + (time.Trim().Length > 0 ? " " + time.Trim() : "")) : "날짜 없음";
            summary.Text = Kind switch
            {
                AnnouncementKind.Event => Day(startDate.SelectedDate, startTime.Text) + (location.Text.Trim().Length > 0 ? " · " + location.Text.Trim() : ""),
                AnnouncementKind.DeadlineTodo => Day(dueDate.SelectedDate, dueTime.Text) + " 기한",
                _ => dueDate.SelectedDate is null ? "기한 없음" : Day(dueDate.SelectedDate, dueTime.Text) + " 기한"
            };
        }

        // Same fields, worded for the selected kind. An event's second date/time is its end.
        private void ApplyKind()
        {
            bool isEvent = Kind == AnnouncementKind.Event;
            titleLabel.Text = isEvent ? "일정 이름" : "할 일 이름";
            startLabel.Text = isEvent ? "날짜 (시작일)" : "시작일 · 선택";
            startTimeLabel.Text = isEvent ? "시작 시각" : "시작 시각";
            dueLabel.Text = isEvent ? "종료일 · 선택" : Kind == AnnouncementKind.Todo ? "기한 · 선택" : "마감일";
            dueTimeLabel.Text = isEvent ? "종료 시각" : Kind == AnnouncementKind.Todo ? "기한 시각" : "마감 시각";
            startTime.ToolTip = isEvent ? "HH:mm · 비우면 종일" : "HH:mm · 선택";
            dueTime.ToolTip = "HH:mm · 선택";
            locationField.Visibility = isEvent ? Visibility.Visible : Visibility.Collapsed;
        }

        public AnnouncementDraft ToDraft(string originalText) => new(subject.Text, title.Text, dueDate.SelectedDate,
            string.IsNullOrWhiteSpace(dueTime.Text) ? null : dueTime.Text.Trim(), format.Text, requirements.Text, originalText)
        {
            StartDate = startDate.SelectedDate,
            StartTime = string.IsNullOrWhiteSpace(startTime.Text) ? null : startTime.Text.Trim(),
            Kind = Kind,
            Location = Kind == AnnouncementKind.Event ? location.Text.Trim() : ""
        };

        private static TextBox Input(string name, int max)
        {
            var box = new TextBox { MaxLength = max };
            box.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Input");
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        private static TextBlock Label(string text)
        {
            var label = new TextBlock { Text = text };
            label.SetResourceReference(FrameworkElement.StyleProperty, "Ui.FieldLabel");
            return label;
        }
        private static FrameworkElement Field(TextBlock label, FrameworkElement input)
        {
            var field = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            field.Children.Add(label); field.Children.Add(input);
            return field;
        }
        // Date fills the row, time is a fixed 80px (rule 7-1: fields never narrower than their content).
        private static FrameworkElement DateTimeRow(TextBlock dateLabel, DatePicker date, TextBlock timeLabel, TextBox time)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 130 });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            var left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            left.Children.Add(dateLabel); left.Children.Add(date);
            time.Width = 80;
            var right = new StackPanel();
            right.Children.Add(timeLabel); right.Children.Add(time);
            Grid.SetColumn(right, 1);
            row.Children.Add(left); row.Children.Add(right);
            return row;
        }
    }
}
