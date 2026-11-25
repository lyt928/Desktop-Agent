using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;

namespace DesktopAgent.Features.Todos;

// The 할 일 tab of the planner window (docs/features/menu-redesign.md 7-1a, 7-1b).
// 7-1b: list grouped by due date with one-line rows; editing happens in the planner's right detail panel.
// The host window forwards Activated/Deactivated/Closing/Closed; storage and sync (TodoEditorSession, the 300ms
// save timer, PersistAsync, FlushForShutdownAsync, the unapplied-schedule confirmation) are unchanged.
/// <summary>
/// Opened from another tab: an optional back button (캘린더: '‹ 11월 18일'), an optional top text button
/// (타임라인: 캘린더에서 보기), and 할 일 탭에서 보기.
/// </summary>
internal sealed record TodoEditorContext(string? BackLabel, Action? Back, Action ShowInTodoTab, string? TopLabel = null, Action? TopAction = null);

internal sealed class TodoView : UserControl
{
    private static TodoView? current;
    internal static event Action? Saved;
    internal static Action<Window, string> ReportError = (owner, message) => ProductDialog.Show(owner, message);
    internal static Func<TodoStore> CreateStore = () => new TodoStore(((App)Application.Current).WorkItems, TodoStoragePaths.LegacyTodoPath);
    internal static Func<Window, bool> ConfirmReload = owner => ProductDialog.Show(owner,
        "저장 안 된 편집을 버리고 최신 목록 읽기\n필요한 내용은 먼저 복사", "새로 읽기", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    private readonly TodoEditorSession editor = new(CreateStore());
    private List<TodoItem> tasks => editor.Items;

    internal Task Ready { get; private set; } = Task.CompletedTask;

    private bool allowClose;
    private bool closing;
    private bool reportingError;
    private HashSet<TodoItem> scheduleDrafts => editor.ScheduleDrafts;
    private string view = "목록";
    private readonly StackPanel rows = new();
    private readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Tag = "ThemeTitle" };
    private readonly TextBox newItem = new() { MaxLength = 2000 };
    private readonly Grid newItemLine = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly RadioButton[] viewTabs = new RadioButton[3];
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool dirty => editor.IsDirty;
    private bool switchingView;
    private bool completedOpen;
    private Guid? selectedId;
    // Detail panels of items with unapplied schedule edits are kept, so reselecting shows the edits again
    // (the old in-row editor kept its values while collapsed).
    private readonly Dictionary<Guid, FrameworkElement> detailPanels = new();
    private (StatusKind? Kind, string? Text, string? Action, Action? Run) status = (StatusKind.Info, "불러오는 중", null, null);

    /// <summary>Right detail panel of the planner window (null closes it).</summary>
    internal Action<UIElement?>? DetailRequested { get; set; }
    /// <summary>Bottom status line of the planner window: tag kind, one line, optional text action.</summary>
    internal Action<StatusKind?, string?, string?, Action?>? StatusChanged { get; set; }

    // Dialog owner: the planner window hosting this view.
    private Window Host => Window.GetWindow(this) ?? Application.Current.MainWindow;

    internal TodoView()
    {
        var layout = new DockPanel { Margin = new Thickness(16, 12, 16, 0) };
        Content = layout;

        // 목록 | 보관함 | 휴지통 + remaining count. ('새로 읽기' is gone: showing the tab or the window reloads,
        // and a failed save or load offers it on the status line.)
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(top, Dock.Top); layout.Children.Add(top);
        var tabGroup = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = tabGroup };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        DockPanel.SetDock(tabs, Dock.Left); top.Children.Add(tabs);
        string[] names = ["목록", "보관함", "휴지통"];
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];
            var tab = new RadioButton { Content = name, GroupName = "todo-view-" + GetHashCode(), IsChecked = i == 0 };
            tab.SetResourceReference(StyleProperty, "Ui.Tab");
            tab.Checked += (_, _) => SwitchView(name);
            viewTabs[i] = tab; tabGroup.Children.Add(tab);
        }
        var remaining = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var remainingLabel = new TextBlock { Text = "남은 할 일", FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        remainingLabel.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        count.FontFamily = AppTheme.PixelMonoFont;
        remaining.Children.Add(remainingLabel); remaining.Children.Add(count);
        top.Children.Add(remaining);

        // New item line: 32px input, Enter adds and selects.
        newItem.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(newItem, "새 할 일");
        var hint = new TextBlock { Text = "할 일 입력", FontSize = 13, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        newItemLine.Children.Add(newItem); newItemLine.Children.Add(hint);
        newItem.TextChanged += (_, _) => hint.Visibility = newItem.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        newItem.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; AddFromInput(); } };
        DockPanel.SetDock(newItemLine, Dock.Top); layout.Children.Add(newItemLine);

        // Rows. A click on empty space clears the selection.
        var list = new Grid { Background = Brushes.Transparent };
        list.Children.Add(rows);
        list.MouseLeftButtonDown += (_, e) => { if (RowOf(e.OriginalSource as DependencyObject) is null) ClearSelection(); };
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 0, 12) });

        saveTimer.Tick += async (_, _) => { saveTimer.Stop(); await PersistAsync(); };
        current = this;
        Render();
        Ready = ReloadAsync();
    }

    // Host window events (same handlers the old window registered on itself).
    internal void OnHostClosed() { saveTimer.Stop(); if (current == this) current = null; }
    internal async void OnHostDeactivated() { if (dirty && !reportingError) { saveTimer.Stop(); await PersistAsync(); } }
    /// <summary>Old window Activated: reload when nothing is pending. The planner calls it when this tab is shown or the window activates on it.</summary>
    internal async void OnShown() { if (editor.IsLoaded && !dirty) await ReloadAsync(); }
    /// <summary>Shows this tab's last status again (the planner clears the status line on other tabs).</summary>
    internal void ReplayStatus() => StatusChanged?.Invoke(status.Kind, status.Text, status.Action, status.Run);

    /// <summary>"추가 ▾ › 할 일 추가": show the list and put the caret in the new-item line.</summary>
    internal void FocusNewItem()
    {
        if (view != "목록") viewTabs[0].IsChecked = true;
        if (view != "목록") return; // The unapplied-schedule confirmation was declined.
        newItem.Focus();
    }

    /// <summary>Esc on the 할 일 tab: clears the selection first. Returns false when nothing was selected.</summary>
    internal bool HandleEscape()
    {
        if (selectedId is null) return false;
        ClearSelection();
        return true;
    }

    internal void ClearSelection()
    {
        if (selectedId is null) return;
        selectedId = null;
        DetailRequested?.Invoke(null);
        RenderList();
    }

    private void SetStatus(StatusKind kind, string text, string? action = null, Action? run = null)
    {
        status = (kind, text, action, run);
        StatusChanged?.Invoke(kind, text, action, run);
    }

    private void SwitchView(string name)
    {
        if (switchingView || view == name) return;
        if (!ConfirmScheduleDiscard())
        {
            switchingView = true;
            viewTabs[Array.IndexOf(new[] { "목록", "보관함", "휴지통" }, view)].IsChecked = true;
            switchingView = false;
            return;
        }
        view = name;
        selectedId = null;
        DetailRequested?.Invoke(null);
        Render();
    }

    private void AddFromInput()
    {
        if (!editor.IsLoaded || view != "목록" || string.IsNullOrWhiteSpace(newItem.Text)) return;
        var item = new TodoItem { Title = newItem.Text };
        TodoTitleSchedule.ApplyIfUnchanged(item, string.Empty);
        tasks.Add(item);
        newItem.Clear();
        ScheduleSave();
        Select(item);
    }

    // ---- List -------------------------------------------------------------------------------------------

    private void Render()
    {
        foreach (var id in detailPanels.Keys.ToArray())
            if (!scheduleDrafts.Any(x => x.Id == id)) detailPanels.Remove(id);
        newItemLine.Visibility = view == "목록" ? Visibility.Visible : Visibility.Collapsed;
        RenderList();
        RefreshDetail();
    }

    private IEnumerable<TodoItem> VisibleItems() => tasks.Where(x => view == "휴지통" ? x.Deleted : view == "보관함" ? x.Archived && !x.Deleted : !x.Deleted && !x.Archived);

    private void RenderList()
    {
        rows.Children.Clear();
        UpdateCount();
        if (!editor.IsLoaded) return;
        var items = VisibleItems().ToList();
        if (items.Count == 0)
        {
            rows.Children.Add(view switch
            {
                "보관함" => new EmptyState { Icon = "inbox", Title = "보관한 할 일 없음", Text = "목록의 할 일을 보관하면 여기에 모임" },
                "휴지통" => new EmptyState { Icon = "trash", Title = "휴지통 비어 있음", Text = "휴지통으로 옮긴 할 일은 여기서 되돌리기 가능" },
                _ => new EmptyState { Icon = "list-todo", Title = "할 일 없음", Text = "위 입력 줄에 쓰고 Enter로 추가" }
            });
            return;
        }
        if (view != "목록") { foreach (var item in items) rows.Children.Add(Row(item)); return; }

        var now = DateTimeOffset.Now;
        var today = DateTime.Today;
        var weekEnd = today.AddDays(6 - (int)today.DayOfWeek);
        string Group(TodoItem item)
        {
            if (item.Completed) return "완료";
            if (LocalDue(item) is not DateTime due) return "기한 없음";
            if (item.DueAt is DateTimeOffset at ? at < now : due.Date < today) return "기한 지남";
            if (due.Date == today) return "오늘";
            return due.Date <= weekEnd ? "이번 주" : "나중";
        }
        foreach (string group in new[] { "기한 지남", "오늘", "이번 주", "나중", "기한 없음", "완료" })
        {
            var members = items.Where(x => Group(x) == group).OrderBy(x => LocalDue(x) ?? DateTime.MaxValue).ToList();
            if (members.Count == 0) continue;
            bool done = group == "완료";
            rows.Children.Add(GroupHeader(group, members.Count, overdue: group == "기한 지남", toggle: done));
            if (!done || completedOpen) foreach (var item in members) rows.Children.Add(Row(item));
        }
    }

    private FrameworkElement GroupHeader(string label, int total, bool overdue, bool toggle)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 2), Background = Brushes.Transparent };
        if (toggle)
        {
            var chevron = new LucideIcon { Kind = completedOpen ? "chevron-down" : "chevron-right", Margin = new Thickness(-2, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            chevron.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
            line.Children.Add(chevron);
        }
        // Galmuri 12 heading + count. Overdue uses the danger colour on the text only.
        var name = new TextBlock { Text = label, FontFamily = AppTheme.PixelFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        name.SetResourceReference(TextBlock.ForegroundProperty, overdue ? "Theme.danger" : "Theme.muted");
        var number = new TextBlock { Text = total.ToString(CultureInfo.InvariantCulture), FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.ForegroundProperty, overdue ? "Theme.danger" : "Theme.muted");
        line.Children.Add(name); line.Children.Add(number);
        if (!toggle) return line;
        // The 완료 group starts folded; its header toggles it (mouse, Enter, Space).
        line.Cursor = Cursors.Hand; line.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(line, $"{label} {total}개 · {(completedOpen ? "접기" : "펼치기")}");
        void Toggle() { completedOpen = !completedOpen; RenderList(); }
        line.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle(); };
        line.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Toggle(); } };
        return line;
    }

    // One 32px row: check · title (one line, …) · bell when reminding · short due. Click selects; the check works in place.
    private FrameworkElement Row(TodoItem item)
    {
        bool selected = item.Id == selectedId;
        var row = new Border { Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(0, 0, 0, 1), Tag = item, Focusable = true, Cursor = Cursors.Hand, SnapsToDevicePixels = true };
        // Selected: accent 1px border + selected fill (same as the menu and Ui.ListRow).
        if (selected) { row.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); row.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else { row.Background = Brushes.Transparent; row.BorderBrush = Brushes.Transparent; }
        var hover = new Border { CornerRadius = new CornerRadius(7), Margin = new Thickness(-8, 0, -8, 0), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new DockPanel { LastChildFill = true };
        var check = new CheckBox { IsChecked = item.Completed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        System.Windows.Automation.AutomationProperties.SetName(check, (item.Completed ? "완료 해제: " : "완료로 표시: ") + item.Title);
        check.Click += (_, _) => ToggleComplete(item);
        DockPanel.SetDock(check, Dock.Left); content.Children.Add(check);
        if (DueLabel(item) is string due)
        {
            var label = new TextBlock { Text = due, FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, IsOverdue(item) ? "Theme.danger" : "Theme.muted");
            DockPanel.SetDock(label, Dock.Right); content.Children.Add(label);
        }
        if (item.ReminderEnabled && !item.Completed)
        {
            var bell = new LucideIcon { Kind = "bell", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), ToolTip = "알림 켜짐" };
            bell.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
            DockPanel.SetDock(bell, Dock.Right); content.Children.Add(bell);
        }
        var title = new TextBlock { Text = string.IsNullOrWhiteSpace(item.Title) ? "제목 없음" : item.Title.ReplaceLineEndings(" "), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = item.Title };
        title.SetResourceReference(TextBlock.ForegroundProperty, item.Completed ? "Theme.muted" : "Theme.ink");
        if (item.Completed) title.TextDecorations = TextDecorations.Strikethrough;
        content.Children.Add(title);
        row.Child = new Grid { Children = { hover, content } };
        System.Windows.Automation.AutomationProperties.SetName(row, item.Title);

        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; return; }
            hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(false);
        row.MouseLeftButtonUp += (_, e) => { if (!IsInButton(e.OriginalSource as DependencyObject, row)) { e.Handled = true; Select(item); } };
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space && e.OriginalSource == row) { e.Handled = true; Select(item); } };
        return row;
    }

    private static Border? RowOf(DependencyObject? node)
    {
        for (; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is Border { Tag: TodoItem } row) return row;
        return null;
    }

    private static DateTime? LocalDue(TodoItem item) =>
        item.DueAt is DateTimeOffset at ? TimeZoneInfo.ConvertTime(at, TodoSchedule.Zone(item)).DateTime : item.DueDate;

    private static bool IsOverdue(TodoItem item) => !item.Completed &&
        (item.DueAt is DateTimeOffset at ? at < DateTimeOffset.Now : item.DueDate is DateTime day && day.Date < DateTime.Today);

    // Short due: "18:00" today, "11/18 14:00" or "11/18" otherwise.
    private static string? DueLabel(TodoItem item)
    {
        if (LocalDue(item) is not DateTime due) return null;
        bool timed = item.DueAt is not null;
        if (due.Date == DateTime.Today) return timed ? due.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
        return due.ToString(timed ? "M/d HH:mm" : "M/d", CultureInfo.InvariantCulture);
    }

    private void UpdateCount()
    {
        var left = tasks.Count(x => !x.Deleted && !x.Archived && !x.Completed && !string.IsNullOrWhiteSpace(x.Title));
        count.Text = left.ToString(CultureInfo.InvariantCulture);
    }

    private void ToggleComplete(TodoItem item)
    {
        item.Completed = !item.Completed;
        if (item.Completed) Character.DuckReactions.Send(Character.DuckReaction.Success);
        ScheduleSave();
        RenderList();
        if (item.Id == selectedId && detailPanels.TryGetValue(item.Id, out var panel) && panel.Tag is Action sync) sync();
    }

    // ---- Detail panel -----------------------------------------------------------------------------------

    private void Select(TodoItem item)
    {
        selectedId = item.Id;
        RenderList();
        ShowDetail(item, rebuild: false);
    }

    private TodoItem? SelectedItem => selectedId is Guid id ? VisibleItems().FirstOrDefault(x => x.Id == id) : null;

    // After Render (reload, view change, archive…): keep the panel of an item with unapplied edits, rebuild others.
    private void RefreshDetail()
    {
        if (selectedId is null) return;
        if (SelectedItem is not TodoItem item) { selectedId = null; DetailRequested?.Invoke(null); return; }
        ShowDetail(item, rebuild: !scheduleDrafts.Contains(item));
    }

    private void ShowDetail(TodoItem item, bool rebuild)
    {
        if (rebuild || !detailPanels.TryGetValue(item.Id, out var panel) || !scheduleDrafts.Contains(item))
            detailPanels[item.Id] = panel = BuildDetail(item);
        DetailRequested?.Invoke(panel);
    }

    private FrameworkElement BuildDetail(TodoItem item, TodoEditorContext? context = null)
    {
        var zone = TodoSchedule.Zone(item);
        var localDue = LocalDue(item);
        WorkItem Probe() => new() { Type = WorkItemType.Todo, Title = item.Title, Body = item.Body };
        var root = new DockPanel();
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 8) };

        // From the calendar: "‹ 11월 18일" back to the day panel.
        if (context?.BackLabel is not null)
        {
            var back = new Button { Content = context.BackLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 8) };
            back.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            UiPart.SetIcon(back, "chevron-left");
            back.Click += (_, _) => context.Back?.Invoke();
            body.Children.Add(back);
        }
        if (context?.TopLabel is not null)
        {
            var top = new Button { Content = context.TopLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 8) };
            top.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            UiPart.SetIcon(top, "calendar");
            top.Click += (_, _) => context.TopAction?.Invoke();
            body.Children.Add(top);
        }

        // Title (editable) with its check.
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var check = new CheckBox { IsChecked = item.Completed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(check, "완료");
        check.Click += (_, _) => ToggleComplete(item);
        DockPanel.SetDock(check, Dock.Left); head.Children.Add(check);
        var title = new TextBox { Text = item.Title, MaxLength = 2000 };
        title.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(title, "제목");
        head.Children.Add(title);
        body.Children.Add(head);
        root.Tag = (Action)(() => check.IsChecked = item.Completed);

        // Due date and time. Fixed widths: the fields never get narrower than their content.
        var schedule = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var picker = new ThemedDatePicker { Width = 150, SelectedDate = localDue?.Date };
        var time = new TextBox { Width = 86, MaxLength = 5, ToolTip = "24시간제 HH:mm · 비우면 날짜만", Text = item.DueAt is not null ? localDue!.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "" };
        time.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(picker, "기한");
        System.Windows.Automation.AutomationProperties.SetName(time, "시각");
        schedule.Children.Add(Field("기한", picker, new Thickness(0, 0, 8, 0)));
        schedule.Children.Add(Field("시각", time, new Thickness(0)));
        body.Children.Add(schedule);

        // Start date and time (7-1c, from the old calendar to-do editor): the start of a calendar range bar.
        // Kept in Body like the memo; a repeating to-do also keeps its series start (StartAt).
        var startPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var startPicker = new ThemedDatePicker { Width = 150, SelectedDate = CalendarTodoBridge.StartDate(Probe())?.ToDateTime(TimeOnly.MinValue) };
        var startTime = new TextBox { Width = 86, MaxLength = 5, ToolTip = "24시간제 HH:mm · 선택", Text = CalendarTodoBridge.StartTime(Probe()) ?? "" };
        startTime.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(startPicker, "시작일");
        System.Windows.Automation.AutomationProperties.SetName(startTime, "시작 시각");
        startPanel.Children.Add(Field(string.IsNullOrWhiteSpace(item.RecurrenceRule) ? "시작일 · 선택" : "시작일 · 반복", startPicker, new Thickness(0, 0, 8, 0)));
        startPanel.Children.Add(Field("시작 시각", startTime, new Thickness(0)));
        body.Children.Add(startPanel);

        // Reminder: toggle + lead time. A lead made elsewhere (not 0 or 10 minutes) is offered as is, so moving
        // the due keeps it (the old calendar editor kept it too).
        var reminderLine = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
        var reminderLabel = new TextBlock { Text = "알림", VerticalAlignment = VerticalAlignment.Center };
        reminderLabel.SetResourceReference(StyleProperty, "Ui.FieldLabel");
        reminderLabel.Margin = new Thickness(0);
        DockPanel.SetDock(reminderLabel, Dock.Left); reminderLine.Children.Add(reminderLabel);
        var remind = new CheckBox { IsChecked = item.ReminderEnabled, VerticalAlignment = VerticalAlignment.Center };
        remind.SetResourceReference(StyleProperty, "Ui.Toggle");
        System.Windows.Automation.AutomationProperties.SetName(remind, "알림");
        DockPanel.SetDock(remind, Dock.Right); reminderLine.Children.Add(remind);
        var leads = new List<(string Label, int Minutes)> { ("10분 전", 10), ("기한 시각", 0) };
        int currentLead = item.DueAt is DateTimeOffset due0 && item.RemindAt is DateTimeOffset remind0 ? (int)Math.Round((due0 - remind0).TotalMinutes) : 10;
        if (currentLead is not (0 or 10) && currentLead > 0 && currentLead <= 60 * 24 * 7) leads.Add(($"{currentLead}분 전", currentLead));
        var lead = new ComboBox { Width = 110, Margin = new Thickness(0, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Right,
            ItemsSource = leads.Select(x => x.Label).ToArray(), SelectedIndex = Math.Max(0, leads.FindIndex(x => x.Minutes == currentLead)) };
        lead.SetResourceReference(StyleProperty, "Ui.Select");
        System.Windows.Automation.AutomationProperties.SetName(lead, "알림 시점");
        DockPanel.SetDock(lead, Dock.Right); reminderLine.Children.Add(lead);
        reminderLine.Children.Add(new Border());
        body.Children.Add(reminderLine);
        if (zone.Id != TimeZoneInfo.Local.Id)
        {
            var zoneLabel = new TextBlock { Text = zone.DisplayName, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            zoneLabel.SetResourceReference(StyleProperty, "Ui.RowCaption");
            zoneLabel.TextTrimming = TextTrimming.None;
            body.Children.Add(zoneLabel);
        }

        // Time/reminder/start edits wait for 적용 (unchanged flow: they count as unapplied until applied or discarded).
        var applyLine = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var apply = new Button { Content = "적용", Margin = new Thickness(0, 0, 4, 0) };
        apply.SetResourceReference(StyleProperty, "Ui.Button");
        var clear = new Button { Content = "기한 지우기" };
        clear.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
        applyLine.Children.Add(apply); applyLine.Children.Add(clear);
        body.Children.Add(applyLine);
        var scheduleStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
        scheduleStatus.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        body.Children.Add(scheduleStatus);
        void ShowScheduleStatus(string text, bool error)
        {
            scheduleStatus.Text = text;
            scheduleStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "Theme.danger" : "Theme.muted");
        }

        // Location (7-1c, from the old calendar to-do editor), saved as typed.
        var location = new TextBox { Text = item.Location ?? "", MaxLength = 500 };
        location.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(location, "장소");
        body.Children.Add(Field("장소 · 선택", location, new Thickness(0, 0, 0, 8)));

        // Memo (multi-line), saved like the title. Body keeps its format: plain text, or the announcement /
        // calendar JSON whose notes field CalendarTodoBridge rewrites (start date and other fields are kept).
        var memoLabel = new TextBlock { Text = "메모" };
        memoLabel.SetResourceReference(StyleProperty, "Ui.FieldLabel");
        body.Children.Add(memoLabel);
        var memo = new TextBox { Text = CalendarTodoBridge.Notes(Probe()) ?? "", MaxLength = 8000 };
        memo.SetResourceReference(StyleProperty, "Ui.TextArea");
        System.Windows.Automation.AutomationProperties.SetName(memo, "메모");
        var memoHint = new TextBlock { Text = "메모 입력", FontSize = 13, Margin = new Thickness(11, 8, 0, 0), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
        memoHint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        memoHint.Visibility = memo.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        body.Children.Add(new Grid { Margin = new Thickness(0, 0, 0, 12), Children = { memo, memoHint } });
        string? Notes() => string.IsNullOrWhiteSpace(memo.Text) ? null : memo.Text;
        memo.TextChanged += (_, _) =>
        {
            memoHint.Visibility = memo.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var probe = Probe();
            item.Body = CalendarTodoBridge.UpdateNotesAndStart(probe, CalendarTodoBridge.StartDate(probe), CalendarTodoBridge.StartTime(probe), Notes());
            ScheduleSave();
        };
        if (item.Body?.StartsWith("campus-announcement:v1\n", StringComparison.Ordinal) == true)
        {
            var source = new Button { Content = "원본 공지", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
            source.SetResourceReference(StyleProperty, "Ui.Button");
            UiPart.SetIcon(source, "file-text");
            source.Click += async (_, _) => await Planner.PlannerWindow.OpenNoticeSourceAsync(item.Id, selectTodo: false);
            body.Children.Add(source);
        }

        // Bottom: 보관 · 휴지통으로 (list), 목록으로 되돌리기 (archive, trash), 완전히 삭제 (trash).
        // From the calendar the panel returns to the day after any of them, and offers 할 일 탭에서 보기.
        // After 보관·휴지통·되돌리기 the item may leave the host's view: go back (calendar) or close (timeline).
        Action? after = context?.Back;
        var actions = new WrapPanel { Margin = new Thickness(12, 8, 12, 12) };
        if (item.Deleted || item.Archived)
            actions.Children.Add(TextAction("목록으로 되돌리기", "inbox", "Ui.Button.Quiet", () => { item.Deleted = false; item.Archived = false; }, after));
        if (item.Deleted)
        {
            var purge = new Button { Content = "완전히 삭제" };
            purge.SetResourceReference(StyleProperty, "Ui.Button.Danger");
            UiPart.SetIcon(purge, "trash");
            purge.Click += (_, _) => { if (PurgeAsk(item)) after?.Invoke(); };
            actions.Children.Add(purge);
        }
        else
        {
            actions.Children.Add(TextAction("보관", "archive", "Ui.Button.Quiet", () => item.Archived = true, after));
            actions.Children.Add(TextAction("휴지통으로", "trash", "Ui.Button.Danger", () => item.Deleted = true, after));
        }
        if (context is not null)
        {
            var show = new Button { Content = "할 일 탭에서 보기" };
            show.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            show.Click += (_, _) => context.ShowInTodoTab();
            actions.Children.Add(show);
        }
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        // ---- behaviour (same rules as the old in-row editor) ----
        bool building = true;
        void ToggleTime()
        {
            bool timed = time.Text.Trim().Length > 0;
            remind.IsEnabled = timed; lead.IsEnabled = timed;
            if (!timed) remind.IsChecked = false;
        }
        void MarkSchedule()
        {
            if (building) return;
            scheduleDrafts.Add(item);
            ShowScheduleStatus("적용 전", false);
        }
        ToggleTime();
        title.TextChanged += (_, _) =>
        {
            string previousTitle = item.Title;
            item.Title = title.Text;
            TodoTitleSchedule.ApplyIfUnchanged(item, previousTitle);
            UpdateCount();
            ScheduleSave();
            RenderList();
        };
        location.TextChanged += (_, _) => { item.Location = string.IsNullOrWhiteSpace(location.Text) ? null : location.Text.Trim(); ScheduleSave(); };
        time.TextChanged += (_, _) => { ToggleTime(); MarkSchedule(); };
        startTime.TextChanged += (_, _) => MarkSchedule();
        startPicker.SelectedDateChanged += (_, _) => MarkSchedule();
        remind.Checked += (_, _) => MarkSchedule(); remind.Unchecked += (_, _) => MarkSchedule();
        lead.SelectionChanged += (_, _) => MarkSchedule();
        picker.SelectedDateChanged += (_, _) =>
        {
            if (building) return;
            if (time.Text.Trim().Length > 0 || item.DueAt is not null || scheduleDrafts.Contains(item)) { MarkSchedule(); return; }
            item.DueDate = picker.SelectedDate; ScheduleSave(); RenderList();
        };
        apply.Click += (_, _) =>
        {
            string? clock = time.Text.Trim().Length > 0 ? time.Text : null;
            // Start checks from the old calendar to-do editor.
            DateOnly? start = startPicker.SelectedDate is DateTime first ? DateOnly.FromDateTime(first) : null;
            TimeOnly? startClock = null;
            if (startTime.Text.Trim().Length > 0)
            {
                if (!TimeOnly.TryParseExact(startTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                { ShowScheduleStatus("시작 시각은 09:30처럼 시:분으로 입력", true); return; }
                if (start is null) { ShowScheduleStatus("시작 시각은 시작일을 정한 뒤 사용", true); return; }
                startClock = parsed;
            }
            bool repeating = !string.IsNullOrWhiteSpace(item.RecurrenceRule);
            if (repeating && start is null) { ShowScheduleStatus("반복 할 일은 시작일 필요", true); return; }
            if (start is not null && picker.SelectedDate is null) { ShowScheduleStatus("시작일은 기한과 함께 사용", true); return; }
            if (start is DateOnly s && picker.SelectedDate is DateTime d)
            {
                if (s > DateOnly.FromDateTime(d)) { ShowScheduleStatus("시작일은 기한보다 늦을 수 없음", true); return; }
                if (s == DateOnly.FromDateTime(d) && startClock is TimeOnly sc && clock is not null &&
                    TimeOnly.TryParseExact(clock.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dc) && sc > dc)
                { ShowScheduleStatus("시작 시각은 기한 시각보다 늦을 수 없음", true); return; }
            }
            DateTimeOffset? seriesStart = item.StartAt;
            if (repeating && start is DateOnly seriesDay)
            {
                var local = DateTime.SpecifyKind(seriesDay.ToDateTime(startClock ?? TimeOnly.MinValue), DateTimeKind.Unspecified);
                if (LocalTimeResolver.Resolve(local, TimeZoneInfo.Local, out var resolved) != LocalTimeResolution.Success)
                { ShowScheduleStatus("시간대 전환으로 없거나 두 번 있는 시작 시각 · 다른 시각 선택", true); return; }
                seriesStart = resolved.ToUniversalTime();
            }
            try
            {
                TodoSchedule.Apply(item, picker.SelectedDate, clock, remind.IsChecked == true, leads[Math.Max(0, lead.SelectedIndex)].Minutes, zone);
                item.Body = CalendarTodoBridge.UpdateNotesAndStart(Probe(), start, startClock?.ToString("HH:mm", CultureInfo.InvariantCulture), Notes());
                item.StartAt = seriesStart;
                scheduleDrafts.Remove(item);
                ShowScheduleStatus("적용됨", false);
                ScheduleSave(); RenderList();
            }
            catch (ArgumentException ex) { ShowScheduleStatus(ex.Message, true); }
        };
        clear.Click += (_, _) =>
        {
            TodoSchedule.Apply(item, null, null, false, 10, zone);
            // A start without a due is not allowed (old calendar editor); a repeating to-do keeps its series start.
            item.Body = CalendarTodoBridge.UpdateNotesAndStart(Probe(), null, null, Notes());
            building = true;
            time.Text = ""; remind.IsChecked = false; picker.SelectedDate = null; startPicker.SelectedDate = null; startTime.Text = "";
            building = false;
            scheduleDrafts.Remove(item);
            ShowScheduleStatus("기한·알림 해제됨", false);
            ScheduleSave(); RenderList();
        };
        building = false;
        return root;
    }

    private static FrameworkElement Field(string label, FrameworkElement input, Thickness margin)
    {
        var field = new StackPanel { Margin = margin };
        var text = new TextBlock { Text = label };
        text.SetResourceReference(StyleProperty, "Ui.FieldLabel");
        field.Children.Add(text); field.Children.Add(input);
        return field;
    }

    // Archive / trash / restore: same confirmation and save as the old row buttons. The item leaves this view.
    private Button TextAction(string label, string icon, string style, Action change, Action? after = null)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 4, 0) };
        button.SetResourceReference(StyleProperty, style);
        UiPart.SetIcon(button, icon);
        button.Click += (_, _) =>
        {
            if (!ConfirmScheduleDiscard()) return;
            change();
            ScheduleSave(); Render();
            after?.Invoke();
        };
        return button;
    }

    // 휴지통 › 완전히 삭제: confirm (same dialog as deleting a calendar event), then the item leaves the list and
    // the next save removes it from the store (TodoStore only removes items that were already in the trash).
    private bool PurgeAsk(TodoItem item)
    {
        if (!ConfirmScheduleDiscard()) return false;
        var answer = ProductDialog.Show(Host, $"‘{item.Title}’ 할 일 완전히 삭제\n되돌릴 수 없음", "완전히 삭제 확인",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger: true);
        if (answer != MessageBoxResult.Yes) return false;
        tasks.Remove(item);
        scheduleDrafts.Remove(item);
        detailPanels.Remove(item.Id);
        ScheduleSave(); Render();
        return true;
    }

    // ---- Shared with the 캘린더 tab (7-1c): the same panel and the same session/saving ---------------------

    /// <summary>Raised after the list was read again (items are new objects); an open calendar editor rebuilds.</summary>
    internal event Action? ListReloaded;
    internal bool IsListLoaded => editor.IsLoaded;
    /// <summary>"할 일 탭에서 보기" from the calendar: show the to-do in its list and select it.</summary>
    internal void SelectById(Guid id)
    {
        if (tasks.FirstOrDefault(x => x.Id == id) is not TodoItem item) return;
        int target = item.Deleted ? 2 : item.Archived ? 1 : 0;
        if (viewTabs[target].IsChecked != true) viewTabs[target].IsChecked = true;
        if (VisibleItems().Contains(item)) { if (item.Completed) completedOpen = true; Select(item); }
    }
    internal bool HasUnapplied(Guid id) => scheduleDrafts.Any(x => x.Id == id);
    /// <summary>The unapplied-schedule confirmation (버리기 / 계속 편집). True when nothing is pending or the user discards.</summary>
    internal bool ConfirmDiscardUnapplied() => ConfirmScheduleDiscard();
    internal FrameworkElement? BuildEditor(Guid id, TodoEditorContext context) =>
        tasks.FirstOrDefault(x => x.Id == id) is TodoItem item ? BuildDetail(item, context) : null;
    /// <summary>Check from the calendar day panel: same change and save as checking a row.</summary>
    internal bool SetCompleted(Guid id, bool done)
    {
        if (tasks.FirstOrDefault(x => x.Id == id) is not TodoItem item) return false;
        if (item.Completed != done) ToggleComplete(item);
        return true;
    }
    /// <summary>"이 날에 추가 › 할 일": a new to-do due on <paramref name="date"/> unless its title names a date.</summary>
    internal bool AddForDate(string title, DateOnly date)
    {
        if (!editor.IsLoaded || string.IsNullOrWhiteSpace(title)) return false;
        var item = new TodoItem { Title = title };
        TodoTitleSchedule.ApplyIfUnchanged(item, string.Empty);
        if (item.DueDate is null && item.DueAt is null) item.DueDate = date.ToDateTime(TimeOnly.MinValue);
        tasks.Add(item);
        ScheduleSave(); RenderList();
        return true;
    }

    // ---- Saving (unchanged) -----------------------------------------------------------------------------

    private void ScheduleSave()
    {
        editor.MarkEdited();
        SetStatus(StatusKind.Info, "저장 대기");
        saveTimer.Stop();
        saveTimer.Start();
    }

    internal async Task<bool> PersistAsync()
    {
        try
        {
            if (dirty) SetStatus(StatusKind.Info, "저장 중");
            if (await editor.SaveAsync()) Saved?.Invoke();
            if (dirty) SetStatus(StatusKind.Info, "저장 대기"); else SetStatus(StatusKind.Success, "저장됨");
            return true;
        }
        catch (Exception ex)
        {
            // A list changed elsewhere can only be resolved by reading it again; other failures can be retried.
            if (ex is TodoConflictException) SetStatus(StatusKind.Error, "저장 실패 · 편집 유지", "새로 읽기", () => _ = ReloadWithConfirmAsync());
            else SetStatus(StatusKind.Error, "저장 실패 · 편집 유지", "다시 시도", () => _ = PersistAsync());
            ShowError("할 일 저장 실패 · 편집 내용은 창에 남아 있음\n" + ex.Message);
            return false;
        }
    }
    internal async void OnHostClosing(object? sender, CancelEventArgs e)
    {
        if (!allowClose && !ConfirmScheduleDiscard()) { e.Cancel = true; return; }
        if (allowClose || (!dirty && !editor.IsBusy)) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        saveTimer.Stop();
        rows.IsEnabled = false;
        if (await PersistAsync() && !dirty) { allowClose = true; Host.Close(); }
        else { closing = false; rows.IsEnabled = true; }
    }

    internal async Task ReloadAsync(bool discard = false)
    {
        try
        {
            if (!await editor.ReloadAsync(discard)) return;
            SetStatus(StatusKind.Success, "저장됨");
            Render();
            ListReloaded?.Invoke();
        }
        catch (Exception ex)
        {
            SetStatus(StatusKind.Error, "불러오기 실패", "다시 시도", () => _ = ReloadWithConfirmAsync());
            ShowError("할 일 목록 다시 읽기 실패\n" + ex.Message);
        }
    }
    // The former '새로 읽기' button, now reached from the status line after a failure.
    private async Task ReloadWithConfirmAsync()
    {
        if ((!dirty && scheduleDrafts.Count == 0) || ConfirmReload(Host)) await ReloadAsync(true);
    }
    private static readonly HashSet<Task<bool>> pendingTransfers = new();
    internal static Func<Window, bool> ConfirmUnappliedSchedule = owner => ProductDialog.Show(owner,
        "적용 전 시간·알림 변경을 버리고 계속", "적용 전 변경", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    private bool ConfirmScheduleDiscard()
    {
        if (scheduleDrafts.Count == 0) return true;
        if (!ConfirmUnappliedSchedule(Host)) return false;
        scheduleDrafts.Clear();
        Render(); // A cancelled exit or failed save must not leave discarded draft values on screen.
        return true;
    }
    private void ShowError(string message)
    {
        reportingError = true;
        try { ReportError(Host, message); }
        finally { reportingError = false; }
    }
    internal static Task<bool> AppendNoteAsync(string content, Guid id)
    {
        var transfer = AppendNoteCoreAsync(content, id);
        pendingTransfers.Add(transfer);
        return FinishTransferAsync(transfer);
    }
    internal static async Task SaveChatTodoAsync(LocalProvider provider, WorkItem item)
    {
        if (item.Type != WorkItemType.Todo) throw new ArgumentException("할 일만 저장 가능");
        var window = current;
        if (window is not null)
        {
            await window.AddExternalAsync(() => provider.CreateAsync(item), rejectScheduleDrafts: true);
            return;
        }
        await provider.CreateAsync(item);
        Saved?.Invoke();
    }
    private async Task AddExternalAsync(Func<Task> write, bool rejectScheduleDrafts)
    {
        saveTimer.Stop();
        bool enabled = IsEnabled;
        IsEnabled = false;
        try
        {
            var result = await editor.AddExternalAsync(write, rejectScheduleDrafts, () => Saved?.Invoke());
            if (result.Reloaded)
            {
                SetStatus(StatusKind.Success, "저장됨");
                Render();
                ListReloaded?.Invoke();
            }
            if (result.ReloadError is not null)
            {
                SetStatus(StatusKind.Error, "불러오기 실패", "다시 시도", () => _ = ReloadWithConfirmAsync());
                ShowError("할 일 목록 다시 읽기 실패\n" + result.ReloadError.Message);
            }
            Saved?.Invoke();
        }
        finally { IsEnabled = enabled; }
    }

    // Calendar changes use the same flush/reload boundary as imported Todos.
    internal static async Task<bool> ApplyCalendarChangeAsync(Func<Task<bool>> change)
    {
        var window = current;
        if (window is not null)
        {
            if (window.scheduleDrafts.Count > 0)
                throw new System.IO.IOException("할 일 탭의 적용 전 기한·알림 변경을 먼저 적용하거나 취소");
            window.saveTimer.Stop();
            if (!await window.PersistAsync())
                throw new System.IO.IOException("열린 할 일 탭의 편집 저장 실패");
        }
        bool enabled = window?.IsEnabled ?? true;
        if (window is not null) window.IsEnabled = false;
        try
        {
            bool changed = await change();
            if (changed)
            {
                if (window is not null) await window.ReloadAsync();
                Saved?.Invoke();
            }
            return changed;
        }
        finally { if (window is not null) window.IsEnabled = enabled; }
    }

    internal static Task<bool> MoveToTrashFromCalendarAsync(Guid id) => MoveToTrashCoreAsync(id);

    private static async Task<bool> MoveToTrashCoreAsync(Guid id)
    {
        var store = CreateStore();
        var snapshot = await store.LoadAsync();
        var edited = JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(snapshot.Items))!;
        var item = edited.SingleOrDefault(value => value.Id == id);
        if (item is null || item.Deleted) return false;
        item.Deleted = true;
        await store.SaveAsync(snapshot, edited);
        return true;
    }
    private static async Task<bool> FinishTransferAsync(Task<bool> transfer)
    {
        try { return await transfer; }
        finally { pendingTransfers.Remove(transfer); }
    }
    private static async Task<bool> AppendNoteCoreAsync(string content, Guid id)
    {
        // Flush the open editor before appending so delayed edits cannot overwrite the note.
        if (current is not null && current.dirty)
        {
            current.saveTimer.Stop();
            if (!await current.PersistAsync()) return false;
        }
        var window = current;
        if (window is not null)
            await window.AddExternalAsync(() => AppendNoteToStoreAsync(content, id), rejectScheduleDrafts: false);
        else await AppendNoteToStoreAsync(content, id);
        return true;
    }
    private static async Task AppendNoteToStoreAsync(string content, Guid id)
    {
        var store = CreateStore();
        var snapshot = await store.LoadAsync();
        var todos = JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(snapshot.Items))!;
        var existing = todos.SingleOrDefault(x => x.Id == id);
        if (existing is not null && existing.Title != content)
            throw new System.IO.IOException("이미 옮긴 메모와 내용이 다름 · 할 일 목록 확인");
        if (existing is null) {
            todos.Add(new TodoItem { Id = id, Title = content });
            await store.SaveAsync(snapshot, todos);
        }
    }

    internal static async Task<bool> FlushForShutdownAsync()
    {
        try { foreach (var transfer in pendingTransfers.ToArray()) if (!await transfer) return false; }
        catch { return false; } // The originating memo displays the error and remains open.
        var window = current;
        if (window is null) return true;
        if (!window.ConfirmScheduleDiscard()) return false;
        window.saveTimer.Stop();
        var wasEnabled = window.IsEnabled;
        window.IsEnabled = false;
        var saved = await window.PersistAsync();
        window.IsEnabled = wasEnabled;
        return saved && !window.dirty;
    }

    private static bool IsInButton(DependencyObject? source, DependencyObject stop)
    {
        for (var node = source; node is not null && node != stop;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ButtonBase) return true;
        return false;
    }
}
