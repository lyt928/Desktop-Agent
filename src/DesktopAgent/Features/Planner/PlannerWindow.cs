using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using DesktopAgent.Appearance;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.Search;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Planner;

public enum PlannerTab { Todo, Calendar, Timeline }

/// <summary>
/// 계획 window (docs/features/menu-redesign.md 7-1a): one window for 할 일 · 캘린더 · 타임라인.
/// Frame: title bar (pin · minimize · maximize · close), top tool row (view tabs, per-tab tool slot, search, primary "추가 ▾"),
/// body with a right detail panel slot (about 300px, collapsed while empty) and a bottom status line (collapsed while empty).
/// The three tab views are the former TodoView/CalendarView/GanttView windows moved in unchanged; this window forwards
/// the window events each used to receive itself. Only one planner window exists.
/// </summary>
internal sealed class PlannerWindow : ProductWindow
{
    private static PlannerWindow? current;
    private readonly TodoView todo;
    private readonly CalendarView calendar;
    private readonly GanttView timeline;
    private readonly RadioButton[] tabButtons = new RadioButton[3];
    private readonly ContentControl tools = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Focusable = false };
    private readonly Border detail;
    private readonly ContentControl detailContent = new() { Focusable = false };
    private readonly Border statusBar;
    private readonly StatusLine statusLine = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel summaryPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock summaryLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock summaryText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private Action? statusAction;
    private PlannerTab tab;

    private PlannerWindow(PlannerTab initial)
    {
        Title = "계획";
        Width = 1040; Height = 680; MinWidth = 720; MinHeight = 480;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        ShowPinButton = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        todo = new TodoView { DetailRequested = ShowDetail, StatusChanged = SetTodoStatus };
        calendar = new CalendarView(((App)Application.Current).WorkItems)
        {
            ShowTodos = id => { if (Select(PlannerTab.Todo) && id is Guid todoId) todo.SelectById(todoId); },
            DetailRequested = ShowDetail, StatusChanged = SetCalendarStatus, SummaryChanged = SetCalendarSummary
        };
        calendar.AttachTodos(todo);
        timeline = new GanttView { ShowInCalendar = ShowInCalendarAsync };

        var root = new DockPanel();
        // Top tool row: view tabs | per-tab tools | search · 추가 ▾
        var toolbar = new DockPanel { Margin = new Thickness(16, 10, 16, 10), LastChildFill = true };
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        DockPanel.SetDock(tabs, Dock.Left); toolbar.Children.Add(tabs);
        foreach (var (value, label) in new[] { (PlannerTab.Todo, "할 일"), (PlannerTab.Calendar, "캘린더"), (PlannerTab.Timeline, "타임라인") })
        {
            var button = new RadioButton { Content = label, GroupName = "planner-view-" + GetHashCode() };
            button.SetResourceReference(StyleProperty, "Ui.Tab");
            button.Checked += (_, _) => { if (!switching) Select(value); };
            tabButtons[(int)value] = button; group.Children.Add(button);
        }
        var add = new Button { Content = AddLabel(), Margin = new Thickness(8, 0, 0, 0) };
        add.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        add.ContextMenu = AddMenu();
        add.Click += (_, _) => { add.ContextMenu.PlacementTarget = add; add.ContextMenu.Placement = PlacementMode.Bottom; add.ContextMenu.IsOpen = true; };
        DockPanel.SetDock(add, Dock.Right); toolbar.Children.Add(add);
        // Search slot: for now the existing unified search window (decided in 7-4).
        var search = new Button { ToolTip = "검색" };
        search.SetResourceReference(StyleProperty, "Ui.Button.Icon");
        UiPart.SetIcon(search, "search");
        System.Windows.Automation.AutomationProperties.SetName(search, "검색");
        search.Click += (_, _) => UnifiedSearchWindow.Open();
        DockPanel.SetDock(search, Dock.Right); toolbar.Children.Add(search);
        toolbar.Children.Add(tools);

        statusLine.ActionClick += (_, _) => statusAction?.Invoke();
        // Status line: an optional summary ("11월" + "일정 6 · 할 일 4") and the plan-B status (tag · text · [action]).
        summaryLabel.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        summaryText.FontFamily = AppTheme.PixelMonoFont;
        summaryPanel.Children.Add(summaryLabel); summaryPanel.Children.Add(summaryText);
        var statusRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(summaryPanel, Dock.Left); statusRow.Children.Add(summaryPanel); statusRow.Children.Add(statusLine);
        statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 32, Padding = new Thickness(16, 0, 16, 0), Child = statusRow, Visibility = Visibility.Collapsed };
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        DockPanel.SetDock(statusBar, Dock.Bottom); root.Children.Add(statusBar);

        detail = new Border { Width = 300, BorderThickness = new Thickness(1, 0, 0, 0), Child = detailContent, Visibility = Visibility.Collapsed };
        detail.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        DockPanel.SetDock(detail, Dock.Right); root.Children.Add(detail);

        // All three views stay in the tree (only one visible) so each keeps its state and save timers like the old windows.
        var body = new Grid { Children = { todo, calendar, timeline } };
        var rule = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = body };
        rule.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        root.Children.Add(rule);
        Content = root;

        // An unsaved event in the calendar panel asks first; then the 할 일 tab's own closing step (save, unapplied schedule).
        Closing += calendar.OnHostClosing;
        Closing += (sender, e) => { if (!e.Cancel) todo.OnHostClosing(sender, e); };
        Closed += (_, _) => { todo.OnHostClosed(); calendar.OnHostClosed(); if (current == this) current = null; };
        Deactivated += (_, _) => todo.OnHostDeactivated();
        Activated += (_, _) => ShownView();
        // Esc steps back first (calendar editor → day panel → no selection; 할 일 selection → none) and closes the
        // window only when nothing is selected. The timeline tab has nothing to step back from.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled || tab == PlannerTab.Timeline) return;
            e.Handled = true;
            bool handled = tab == PlannerTab.Todo ? todo.HandleEscape() : calendar.HandleEscape();
            if (!handled) Close();
        };
        Select(initial);
    }

    /// <summary>Opens the planner on <paramref name="tab"/>, or brings the open one forward and switches to it.</summary>
    internal static PlannerWindow? Open(PlannerTab tab)
    {
        try
        {
            if (current is null) { current = new PlannerWindow(tab); current.Show(); }
            else
            {
                current.Select(tab);
                if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
                current.Show(); current.Activate();
            }
            return current;
        }
        catch (Exception ex) { ProductDialog.Show("계획 창을 열지 못함 · " + ex.Message); return null; }
    }

    /// <summary>Opens the 캘린더 tab on a date (search results, timeline bars).</summary>
    internal static async Task OpenCalendarAtAsync(DateOnly date)
    {
        if (Open(PlannerTab.Calendar) is { } window) await window.calendar.NavigateToAsync(date);
    }

    /// <summary>Shutdown: close the window after TodoView.FlushForShutdownAsync has saved.</summary>
    internal static void CloseForShutdown() => current?.Close();

    private async Task ShowInCalendarAsync(DateOnly date)
    {
        if (Select(PlannerTab.Calendar)) await calendar.NavigateToAsync(date);
    }

    private bool switching;

    /// <summary>Switches the visible tab. False when the calendar editor has unsaved values and the user keeps editing.</summary>
    private bool Select(PlannerTab value)
    {
        bool changed = value != tab;
        if (changed && tab == PlannerTab.Calendar && !calendar.TryLeaveEditor())
        {
            switching = true; tabButtons[(int)tab].IsChecked = true; switching = false;
            return false;
        }
        // Leaving a tab closes its detail panel; the status line shows only the visible tab's state.
        if (changed && tab == PlannerTab.Todo) todo.ClearSelection();
        if (changed && tab == PlannerTab.Calendar) calendar.ClearSelection();
        tab = value;
        if (tabButtons[(int)value].IsChecked != true) { switching = true; tabButtons[(int)value].IsChecked = true; switching = false; }
        todo.Visibility = value == PlannerTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        calendar.Visibility = value == PlannerTab.Calendar ? Visibility.Visible : Visibility.Collapsed;
        timeline.Visibility = value == PlannerTab.Timeline ? Visibility.Visible : Visibility.Collapsed;
        SetTools(value == PlannerTab.Calendar ? calendar.Tools : null);
        SetSummary(null, null);
        if (value == PlannerTab.Todo) todo.ReplayStatus();
        else if (value == PlannerTab.Calendar) calendar.ReplayStatus();
        else SetStatus(null, null);
        // Showing a tab does what activating its old window did (refresh if nothing is pending).
        if (changed && IsLoaded) ShownView();
        return true;
    }

    private void ShownView()
    {
        switch (tab)
        {
            case PlannerTab.Todo: todo.OnShown(); break;
            case PlannerTab.Calendar: calendar.OnShown(); break;
            default: timeline.OnShown(); break;
        }
    }

    /// <summary>Middle of the tool row (the 캘린더 tab's period and view controls).</summary>
    internal void SetTools(UIElement? content) => tools.Content = content;

    /// <summary>Right detail panel (300px); collapsed while empty.</summary>
    internal void ShowDetail(UIElement? content)
    {
        detailContent.Content = content;
        detail.Visibility = content is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Bottom status line, rule 2-1 plan B: a Galmuri Mono tag (알림·완료·주의·오류) is the only colour, one line, no fill,
    /// and an optional text action at the right ("[다시 시도]"). Collapsed while empty.
    /// </summary>
    internal void SetStatus(StatusKind? kind, string? text, string? actionText = null, Action? action = null)
    {
        statusLine.Kind = kind ?? StatusKind.Info;
        statusLine.Text = text;
        statusLine.ActionText = action is null ? null : actionText;
        statusAction = action;
        statusLine.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusBar();
    }

    /// <summary>Left part of the status line: a muted label and Galmuri Mono counts, e.g. "11월" "일정 6 · 할 일 4".</summary>
    internal void SetSummary(string? label, string? text)
    {
        summaryLabel.Text = label ?? string.Empty;
        summaryText.Text = text ?? string.Empty;
        summaryPanel.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusBar();
    }

    private void UpdateStatusBar() => statusBar.Visibility =
        statusLine.Visibility == Visibility.Visible || summaryPanel.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;

    private void SetCalendarStatus(StatusKind? kind, string? text, string? actionText, Action? action)
    {
        if (tab == PlannerTab.Calendar) SetStatus(kind, text, actionText, action);
    }

    private void SetCalendarSummary(string? label, string? text)
    {
        if (tab == PlannerTab.Calendar) SetSummary(label, text);
    }

    private void SetTodoStatus(StatusKind? kind, string? text, string? actionText, Action? action)
    {
        if (tab == PlannerTab.Todo) SetStatus(kind, text, actionText, action);
    }

    private static StackPanel AddLabel()
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock { Text = "추가", VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new LucideIcon { Kind = "chevron-down", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return label;
    }

    // 7-1a: each item opens what exists today; the add panel replaces them in 7-1e.
    private ContextMenu AddMenu()
    {
        var menu = new ContextMenu();
        void Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("일정 추가", async () => { if (Select(PlannerTab.Calendar)) await calendar.AddEventFromMenuAsync(); });
        Item("할 일 추가", () => { if (Select(PlannerTab.Todo)) todo.FocusNewItem(); });
        Item("공지에서 찾기", AnnouncementWindow.Open);
        return menu;
    }
}
