using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Calendar;

// The 캘린더 tab of the planner window (docs/features/menu-redesign.md 7-1a, 7-1c).
// 7-1c: tools in the planner's tool row, a month grid with dot/square markers, and the selected day, event editing
// and to-do editing in the planner's right detail panel (the old event / to-do editor windows are gone).
// Event storage, the calendar ↔ to-do bridge and the range-bar layout are unchanged.
/// <summary>
/// How a host uses the shared event editor: an optional 뒤로 button, an optional top text button
/// (타임라인: 캘린더에서 보기), where status goes, and Done(date to show) after a save, delete or move.
/// </summary>
internal sealed record EventEditorHooks(string? BackLabel, Action? Back, string? TopLabel, Action? TopAction,
    Action<StatusKind?, string?, string?, Action?> Status, Func<DateOnly, Task> Done);

public sealed class CalendarView : UserControl
{
    private enum ViewMode { Day, Week, Month }
    private enum PanelMode { None, Day, EditEvent, EditTodo }

    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private readonly IWorkItemProvider provider;
    private readonly DateOnly today = DateOnly.FromDateTime(DateTime.Today);
    private readonly CalendarSettingsStore settings = new();
    private readonly Grid host = new();
    private readonly TextBlock periodLabel = new() { FontSize = 15, FontWeight = FontWeights.Bold, MinWidth = 92, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    private readonly RadioButton[] modeTabs = new RadioButton[3];
    private readonly List<Control> navigation = new();
    private DateOnly visibleDate;
    private ViewMode mode = ViewMode.Month;
    private bool showHolidays = true;
    private bool busy;
    private bool switchingMode;
    private DateOnly? pendingNavigation;
    private Guid? pendingEvent;
    private IReadOnlyList<WorkItem> visibleItems = Array.Empty<WorkItem>();
    private DateOnly? selectedDate;
    private PanelMode panel = PanelMode.None;
    private Guid? editingId;
    private Func<bool>? eventEditorDirty;
    private (StatusKind? Kind, string? Text, string? Action, Action? Run) status;
    private (string? Label, string? Text) summary;

    /// <summary>Tool-row content for the planner (after the view tabs): ‹ period › · 오늘 · 일 | 주 | 월.</summary>
    internal FrameworkElement Tools { get; }
    /// <summary>The shared to-do panel and its session (7-1b), set by the planner.</summary>
    internal TodoView? Todos { get; set; }
    /// <summary>Switch the planner to the 할 일 tab (optionally selecting a to-do).</summary>
    internal Action<Guid?>? ShowTodos { get; set; }
    internal Action<UIElement?>? DetailRequested { get; set; }
    internal Action<StatusKind?, string?, string?, Action?>? StatusChanged { get; set; }
    internal Action<string?, string?>? SummaryChanged { get; set; }

    // Dialog owner: the planner window hosting this view.
    private Window Host => Window.GetWindow(this) ?? Application.Current.MainWindow;

    public CalendarView(IWorkItemProvider provider)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        visibleDate = today;
        Tools = BuildTools();

        // Body: the grid (or the week/day list) and a one-line legend.
        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        legend.Children.Add(LegendItem(EventMarker(), "일정"));
        legend.Children.Add(LegendItem(TodoMarker(), "할 일"));
        DockPanel.SetDock(legend, Dock.Bottom); root.Children.Add(legend);
        root.Children.Add(host);
        Content = root;
        host.SizeChanged += (_, e) => { if (mode == ViewMode.Month && Math.Abs(e.PreviousSize.Height - e.NewSize.Height) > 1) RenderItems(); };

        TodoView.Saved += OnTodoSaved;
        CalendarSettingsStore.Changed += OnSettingsChanged;
        Loaded += async (_, _) =>
        {
            try { showHolidays = (await settings.LoadAsync()).ShowKoreanHolidays; }
            catch { SetStatus(StatusKind.Warning, "공휴일 설정을 읽지 못함 · 기본값 사용"); }
            await RefreshAsync();
        };
        UpdatePeriodLabel();
    }

    internal void OnHostClosed()
    {
        TodoView.Saved -= OnTodoSaved;
        CalendarSettingsStore.Changed -= OnSettingsChanged;
        if (Todos is not null) Todos.ListReloaded -= OnTodosReloaded;
    }
    /// <summary>Old window Activated: the planner calls it when this tab is shown or the window activates on it.</summary>
    internal async void OnShown() { if (IsLoaded && !busy) await RefreshAsync(); }
    internal void ReplayStatus()
    {
        StatusChanged?.Invoke(status.Kind, status.Text, status.Action, status.Run);
        SummaryChanged?.Invoke(summary.Label, summary.Text);
    }
    internal void AttachTodos(TodoView todos)
    {
        Todos = todos;
        todos.ListReloaded += OnTodosReloaded;
    }

    /// <summary>"추가 ▾ › 일정 추가": a new event on the selected (or shown) day, in the panel.</summary>
    internal Task AddEventFromMenuAsync()
    {
        if (!TryLeaveEditor()) return Task.CompletedTask;
        DateOnly date = selectedDate ?? visibleDate;
        selectedDate = date;
        RenderItems();
        ShowEventEditor(null, date);
        return Task.CompletedTask;
    }

    /// <summary>Search results and timeline bars: show <paramref name="date"/> and open its day panel.</summary>
    internal async Task NavigateToAsync(DateOnly date)
    {
        if (busy)
        {
            pendingNavigation = date;
            Host.Activate();
            return;
        }
        if (!TryLeaveEditor()) return;
        visibleDate = date;
        selectedDate = date;
        UpdatePeriodLabel();
        await RefreshAsync();
        ShowDay(date);
        Host.Activate();
    }

    /// <summary>
    /// Planner search (7-4c): show <paramref name="date"/>, select it and open that event's editor panel (the day
    /// panel when the event is no longer there). Unsaved editor values ask first, as for another day.
    /// </summary>
    internal async Task OpenEventAsync(Guid id, DateOnly date)
    {
        if (busy)
        {
            pendingNavigation = date; pendingEvent = id;
            Host.Activate();
            return;
        }
        if (!TryLeaveEditor()) return;
        visibleDate = date;
        selectedDate = date;
        UpdatePeriodLabel();
        await RefreshAsync();
        if (visibleItems.FirstOrDefault(item => item.Id == id && item.Type == WorkItemType.Event) is { } found) ShowEventEditor(found, date);
        else ShowDay(date);
        Host.Activate();
    }

    /// <summary>
    /// Esc on the 캘린더 tab: editor → day panel, day panel → no selection. False when nothing was selected
    /// (the planner then closes the window).
    /// </summary>
    internal bool HandleEscape()
    {
        switch (panel)
        {
            case PanelMode.EditEvent or PanelMode.EditTodo:
                if (TryLeaveEditor() && selectedDate is DateOnly date) ShowDay(date);
                return true;
            case PanelMode.Day:
                ClearSelection();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Leaving an editor with unsaved values asks first (버리기 / 계속 편집). Used for another day, another tab,
    /// Esc and closing the window. True when there is nothing to keep or the user discards it.
    /// </summary>
    internal bool TryLeaveEditor()
    {
        if (panel == PanelMode.EditEvent && eventEditorDirty?.Invoke() == true)
        {
            var answer = ProductDialog.Show(Host, "저장 안 한 일정 변경 버리기\n'아니요'면 계속 편집", "편집 중",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return false;
        }
        if (panel == PanelMode.EditTodo && editingId is Guid id && Todos?.HasUnapplied(id) == true && !Todos.ConfirmDiscardUnapplied()) return false;
        if (panel is PanelMode.EditEvent or PanelMode.EditTodo) { panel = PanelMode.Day; editingId = null; eventEditorDirty = null; }
        return true;
    }

    /// <summary>Window closing: only an unsaved event asks here; the to-do tab's own closing step covers to-dos.</summary>
    internal void OnHostClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (panel == PanelMode.EditEvent && !TryLeaveEditor()) e.Cancel = true;
    }

    internal void ClearSelection()
    {
        selectedDate = null;
        panel = PanelMode.None; editingId = null; eventEditorDirty = null;
        DetailRequested?.Invoke(null);
        RenderItems();
    }

    private void SetStatus(StatusKind? kind, string? text, string? action = null, Action? run = null)
    {
        status = (kind, text, action, run);
        StatusChanged?.Invoke(kind, text, action, run);
    }

    private void SetSummary(string? label, string? text)
    {
        summary = (label, text);
        SummaryChanged?.Invoke(label, text);
    }

    private async void OnTodoSaved() => await RefreshAsync();

    private async void OnSettingsChanged(CalendarPreferences preferences)
    {
        showHolidays = preferences.ShowKoreanHolidays;
        await RefreshAsync();
    }

    // The to-do list was read again: an open to-do editor points at an old object, so rebuild it.
    private void OnTodosReloaded()
    {
        if (panel != PanelMode.EditTodo || editingId is not Guid id || selectedDate is not DateOnly date) return;
        if (Todos?.BuildEditor(id, TodoContext(id, date)) is FrameworkElement editor) DetailRequested?.Invoke(editor);
        else ShowDay(date);
    }

    // ---- Tool row ---------------------------------------------------------------------------------------

    private FrameworkElement BuildTools()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var rule = new Border { Width = 1, Height = 20, Margin = new Thickness(0, 0, 10, 0) };
        rule.SetResourceReference(Border.BackgroundProperty, "Theme.rule");
        row.Children.Add(rule);
        Button IconButton(string icon, string name, Func<Task> action)
        {
            var button = new Button { Width = 28, Height = 28, ToolTip = name };
            button.SetResourceReference(StyleProperty, "Ui.Button.Icon");
            UiPart.SetIcon(button, icon);
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += async (_, _) => await action();
            navigation.Add(button);
            return button;
        }
        row.Children.Add(IconButton("chevron-left", "이전", () => MovePeriodAsync(-1)));
        row.Children.Add(periodLabel);
        row.Children.Add(IconButton("chevron-right", "다음", () => MovePeriodAsync(1)));
        var todayButton = new Button { Content = "오늘", Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 12, Margin = new Thickness(6, 0, 10, 0) };
        todayButton.SetResourceReference(StyleProperty, "Ui.Button");
        todayButton.Click += async (_, _) => await GoToTodayAsync();
        navigation.Add(todayButton);
        row.Children.Add(todayButton);
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        foreach (var (value, label) in new[] { (ViewMode.Day, "일"), (ViewMode.Week, "주"), (ViewMode.Month, "월") })
        {
            var tab = new RadioButton { Content = label, GroupName = "calendar-mode-" + GetHashCode(), IsChecked = value == mode };
            tab.SetResourceReference(StyleProperty, "Ui.Tab");
            System.Windows.Automation.AutomationProperties.SetName(tab, label + " 보기");
            tab.Checked += async (_, _) => { if (!switchingMode) await ChangeModeAsync(value); };
            modeTabs[(int)value] = tab; group.Children.Add(tab);
            navigation.Add(tab);
        }
        row.Children.Add(tabs);
        return row;
    }

    private async Task ChangeModeAsync(ViewMode value)
    {
        if (busy || value == mode) { switchingMode = true; modeTabs[(int)mode].IsChecked = true; switchingMode = false; return; }
        mode = value;
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    private async Task MovePeriodAsync(int direction)
    {
        if (busy) return;
        visibleDate = mode switch
        {
            ViewMode.Month => visibleDate.AddMonths(direction),
            ViewMode.Week => visibleDate.AddDays(7 * direction),
            _ => visibleDate.AddDays(direction)
        };
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    private async Task GoToTodayAsync()
    {
        if (busy) return;
        visibleDate = today;
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    // ---- Loading ----------------------------------------------------------------------------------------

    private async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        SetBusyState();
        try
        {
            await LoadItemsAsync();
        }
        catch
        {
            visibleItems = Array.Empty<WorkItem>();
            RenderItems();
            SetStatus(StatusKind.Error, "불러오기 실패", "다시 시도", () => _ = RefreshAsync());
        }
        finally
        {
            busy = false;
            SetBusyState();
            if (pendingNavigation is DateOnly target)
            {
                pendingNavigation = null;
                if (pendingEvent is Guid eventId) { pendingEvent = null; await OpenEventAsync(eventId, target); }
                else await NavigateToAsync(target);
            }
        }
    }

    private async Task LoadItemsAsync()
    {
        await provider.InitializeAsync();
        DateOnly rangeStart = GetRangeStart();
        DateOnly rangeEndExclusive = GetRangeEndExclusive();
        var query = new WorkItemQuery
        {
            StartDate = rangeStart,
            EndDateExclusive = rangeEndExclusive,
            TimeZoneId = TimeZoneInfo.Local.Id
        };
        IReadOnlyList<WorkItem> items = await provider.ListAsync(query);
        // A deadline can be in a later month while its start is visible now.
        IReadOnlyList<WorkItem> allTodos = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Todo });
        var spanning = allTodos.Where(item => CalendarTodoBridge.StartDate(item) is DateOnly start &&
            start < rangeEndExclusive && GetTodoDueDate(item) is DateOnly end && end >= rangeStart);
        visibleItems = items.Concat(spanning).DistinctBy(item => item.Id)
            .Where(item => item.Type is WorkItemType.Event or WorkItemType.Todo && item.Status != WorkItemStatus.Cancelled)
            .OrderBy(item => item.AllDay ? 0 : 1)
            .ThenBy(GetLocalSortValue)
            .ToArray();
        RenderItems();
        if (panel == PanelMode.Day && selectedDate is DateOnly day) ShowDay(day);
        UpdateSummary();
        if (showHolidays && !KoreanHolidayCalendar.HasYear(visibleDate.Year)) SetStatus(StatusKind.Info, "이 연도 공휴일 자료 없음");
        else if (status.Kind is StatusKind.Error || status.Text == "이 연도 공휴일 자료 없음") SetStatus(null, null);
    }

    // Status line, plan B: "11월" + "일정 6 · 할 일 4" for the shown period (month view: that month only).
    private void UpdateSummary()
    {
        IEnumerable<WorkItem> counted = visibleItems;
        if (mode == ViewMode.Month)
        {
            var first = new DateOnly(visibleDate.Year, visibleDate.Month, 1);
            var last = first.AddMonths(1).AddDays(-1);
            counted = visibleItems.Where(item => Enumerable.Range(0, last.Day).Any(offset => OccursOnDate(item, first.AddDays(offset))));
        }
        var list = counted.ToList();
        string label = mode switch
        {
            ViewMode.Month => $"{visibleDate.Month}월",
            ViewMode.Week => WeekLabel(),
            _ => visibleDate.ToDateTime(TimeOnly.MinValue).ToString("M월 d일", Korean)
        };
        SetSummary(label, $"일정 {list.Count(x => x.Type == WorkItemType.Event)} · 할 일 {list.Count(x => x.Type == WorkItemType.Todo)}");
    }

    // ---- Rendering --------------------------------------------------------------------------------------

    private void RenderItems()
    {
        host.Children.Clear();
        if (mode == ViewMode.Month) host.Children.Add(RenderMonthGrid(GetRangeStart()));
        else host.Children.Add(RenderDays(GetRangeStart(), mode == ViewMode.Week ? 7 : 1));
    }

    private string? HolidayName(DateOnly date) => showHolidays ? KoreanHolidayCalendar.GetName(date) : null;

    private FrameworkElement RenderMonthGrid(DateOnly rangeStart)
    {
        string[] weekdays = ["일", "월", "화", "수", "목", "금", "토"];
        var grid = new Grid();
        for (int column = 0; column < 7; column++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int column = 0; column < 7; column++)
        {
            var label = new TextBlock { Text = weekdays[column], FontSize = 12, Margin = new Thickness(6, 0, 6, 4) };
            label.SetResourceReference(TextBlock.ForegroundProperty, column == 0 ? "Theme.danger" : "Theme.muted");
            Grid.SetColumn(label, column); grid.Children.Add(label);
        }

        var rangeItems = visibleItems.Where(HasTodoSpan).ToDictionary(item => item.Id);
        CampusRange[] ranges = rangeItems.Values.Select(item => new CampusRange(item.Id,
            CalendarTodoBridge.StartDate(item)!.Value, GetTodoDueDate(item)!.Value)).ToArray();
        var colors = CampusRangeLayout.AssignColors(ranges);
        int weeks = GetMonthGridDayCount() / 7;
        double available = Math.Max(0, host.ActualHeight - 22);
        for (int week = 0; week < weeks; week++)
        {
            DateOnly weekStart = rangeStart.AddDays(week * 7);
            var bars = CampusRangeLayout.PlaceWeek(weekStart, ranges, colors);
            int laneCount = bars.Count == 0 ? 0 : bars.Max(bar => bar.Lane) + 1;
            double minimum = 62 + laneCount * 16;
            double height = Math.Max(minimum, Math.Floor(available / weeks));
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
            int row = week + 1;
            for (int column = 0; column < 7; column++)
            {
                var cell = MonthCell(weekStart.AddDays(column), laneCount);
                Grid.SetRow(cell, row); Grid.SetColumn(cell, column); grid.Children.Add(cell);
            }
            foreach (var placement in bars)
            {
                WorkItem item = rangeItems[placement.Id];
                // Range bars (announcement periods): same layout as before; colours and corner from the tokens.
                bool even = placement.ColorIndex % 2 == 0;
                var bar = new Border { CornerRadius = new CornerRadius(6), Height = 14, BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 4, 4 + placement.Lane * 16),
                    IsHitTestVisible = false, ToolTip = item.Title };
                bar.SetResourceReference(Border.BackgroundProperty, even ? "Theme.accent-soft" : "Theme.accent-2-soft");
                bar.SetResourceReference(Border.BorderBrushProperty, even ? "Theme.accent" : "Theme.accent-2");
                var text = new TextBlock { Text = item.Title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
                text.SetResourceReference(TextBlock.ForegroundProperty, even ? "Theme.accent-text" : "Theme.accent-2-text");
                bar.Child = text;
                Grid.SetRow(bar, row);
                Grid.SetColumn(bar, placement.FirstColumn);
                Grid.SetColumnSpan(bar, placement.LastColumn - placement.FirstColumn + 1);
                grid.Children.Add(bar);
            }
        }
        return new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    // One day cell: 1px rule above only; number in Galmuri Mono 12 (today: accent circle 22px); selected day: selected
    // fill + accent 1px border; holiday name 11px; items one per line (11px) and "+N" when they do not fit.
    private FrameworkElement MonthCell(DateOnly date, int laneCount)
    {
        string? holiday = HolidayName(date);
        bool selected = date == selectedDate;
        bool outside = date.Year != visibleDate.Year || date.Month != visibleDate.Month;
        var outer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(2, 3, 2, 0) };
        outer.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        var inner = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(4, 3, 4, 3 + laneCount * 16),
            Cursor = Cursors.Hand, Focusable = true, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent };
        if (selected) { inner.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); inner.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else
        {
            inner.MouseEnter += (_, _) => inner.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
            inner.MouseLeave += (_, _) => inner.Background = Brushes.Transparent;
        }
        if (outside) inner.Opacity = 0.48;
        var content = new DockPanel();
        var number = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Left };
        var digits = new TextBlock { Text = date.Day.ToString(CultureInfo.InvariantCulture), FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle",
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (date == today)
        {
            number.SetResourceReference(Border.BackgroundProperty, "Theme.accent");
            digits.SetResourceReference(TextBlock.ForegroundProperty, "Theme.accent-ink");
        }
        else digits.SetResourceReference(TextBlock.ForegroundProperty, holiday is not null || date.DayOfWeek == DayOfWeek.Sunday ? "Theme.danger" : "Theme.ink");
        number.Child = digits;
        DockPanel.SetDock(number, Dock.Top); content.Children.Add(number);
        if (holiday is not null)
        {
            var name = new TextBlock { Text = holiday, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.danger");
            DockPanel.SetDock(name, Dock.Top); content.Children.Add(name);
        }
        var lines = new DayLinesPanel();
        foreach (var item in visibleItems.Where(item => OccursOnDate(item, date) && !HasTodoSpan(item)))
            lines.Children.Add(MonthLine(item));
        var more = new TextBlock { FontSize = 11 };
        more.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        lines.Children.Add(more);
        content.Children.Add(lines);
        inner.Child = content;
        outer.Child = inner;

        string tooltip = date.ToDateTime(TimeOnly.MinValue).ToString("yyyy년 M월 d일 dddd", Korean);
        System.Windows.Automation.AutomationProperties.SetName(inner, holiday is null ? tooltip : tooltip + " · " + holiday);
        inner.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await SelectDateAsync(date); };
        inner.KeyDown += async (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await SelectDateAsync(date); } };
        return outer;
    }

    private FrameworkElement MonthLine(WorkItem item)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
        var marker = item.Type == WorkItemType.Todo ? TodoMarker() : EventMarker();
        marker.Margin = new Thickness(0, 0, 4, 0);
        line.Children.Add(marker);
        string? time = ShortTime(item);
        var text = new TextBlock { Text = time is null ? item.Title : time + " " + item.Title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, IsDone(item) ? "Theme.muted" : "Theme.ink");
        line.Children.Add(text);
        line.ToolTip = item.Title;
        return line;
    }

    // Week and day views: the same structure as before (a section per day), drawn with the same markers, rules and type.
    private FrameworkElement RenderDays(DateOnly rangeStart, int dayCount)
    {
        var list = new StackPanel();
        for (int offset = 0; offset < dayCount; offset++)
        {
            DateOnly date = rangeStart.AddDays(offset);
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var header = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(8, 6, 8, 4), Cursor = Cursors.Hand, Focusable = true, Background = Brushes.Transparent };
            header.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
            if (date == selectedDate) header.SetResourceReference(Border.BackgroundProperty, "Theme.selected");
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            var day = new TextBlock { Text = date.ToDateTime(TimeOnly.MinValue).ToString("M월 d일 dddd", Korean), FontSize = 12, FontWeight = FontWeights.Bold };
            day.SetResourceReference(TextBlock.ForegroundProperty, date.DayOfWeek == DayOfWeek.Sunday || HolidayName(date) is not null ? "Theme.danger" : "Theme.ink");
            title.Children.Add(day);
            if (date == today)
            {
                var mark = new TextBlock { Text = "오늘", FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
                mark.SetResourceReference(TextBlock.ForegroundProperty, "Theme.accent-text");
                title.Children.Add(mark);
            }
            if (HolidayName(date) is string holiday)
            {
                var name = new TextBlock { Text = holiday, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.danger");
                title.Children.Add(name);
            }
            header.Child = title;
            header.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await SelectDateAsync(date); };
            header.KeyDown += async (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await SelectDateAsync(date); } };
            section.Children.Add(header);
            var items = visibleItems.Where(item => OccursOnDate(item, date)).ToArray();
            if (items.Length == 0)
            {
                var empty = new TextBlock { Text = "일정·할 일 없음", FontSize = 12, Margin = new Thickness(8, 4, 8, 4) };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
                section.Children.Add(empty);
            }
            foreach (var item in items) section.Children.Add(ItemRow(item, date, withCheck: false));
            list.Children.Add(section);
        }
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    // A 32px row: marker (or the to-do check in the day panel) · time (Galmuri Mono 12, 40px) · title · location.
    private FrameworkElement ItemRow(WorkItem item, DateOnly date, bool withCheck)
    {
        var row = new Border { MinHeight = 32, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Focusable = true, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        var line = new DockPanel();
        var lead = new Border { Width = 40, VerticalAlignment = VerticalAlignment.Center };
        if (withCheck && item.Type == WorkItemType.Todo)
        {
            var check = new CheckBox { IsChecked = IsDone(item), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(check, (IsDone(item) ? "완료 해제: " : "완료로 표시: ") + item.Title);
            check.Click += (_, _) =>
            {
                // Same change and save as checking it on the 할 일 tab (TodoView session).
                if (Todos?.SetCompleted(item.Id, check.IsChecked == true) != true)
                {
                    check.IsChecked = !check.IsChecked;
                    SetStatus(StatusKind.Error, "할 일 목록을 아직 읽지 못함 · 잠시 후 다시");
                }
            };
            lead.Child = check;
        }
        else
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!withCheck)
            {
                var marker = item.Type == WorkItemType.Todo ? TodoMarker() : EventMarker();
                marker.Margin = new Thickness(0, 0, 6, 0);
                head.Children.Add(marker);
            }
            var time = new TextBlock { Text = RowTime(item, date), FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };
            time.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            head.Children.Add(time);
            lead.Child = head;
            if (!withCheck) lead.Width = 56;
        }
        DockPanel.SetDock(lead, Dock.Left); line.Children.Add(lead);
        string label = string.IsNullOrWhiteSpace(item.Location) ? item.Title : $"{item.Title} · {item.Location}";
        var title = new TextBlock { Text = label, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = label };
        title.SetResourceReference(TextBlock.ForegroundProperty, IsDone(item) ? "Theme.muted" : "Theme.ink");
        if (item.Type == WorkItemType.Todo && IsDone(item)) title.TextDecorations = TextDecorations.Strikethrough;
        line.Children.Add(title);
        row.Child = line;
        System.Windows.Automation.AutomationProperties.SetName(row, label);
        row.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInButton(source, row)) return;
            e.Handled = true; await OpenItemAsync(item, date);
        };
        row.KeyDown += async (_, e) => { if (e.Key is Key.Enter or Key.Space && e.OriginalSource == row) { e.Handled = true; await OpenItemAsync(item, date); } };
        return row;
    }

    private static bool IsInButton(DependencyObject source, DependencyObject stop)
    {
        for (var node = source; node is not null && node != stop; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ButtonBase) return true;
        return false;
    }

    // ● 일정: accent filled dot 6px. □ 할 일: accent-2 hollow square 6px, 1.5px border.
    private static FrameworkElement EventMarker()
    {
        var dot = new Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Theme.accent");
        return dot;
    }
    private static FrameworkElement TodoMarker()
    {
        var square = new Rectangle { Width = 6, Height = 6, StrokeThickness = 1.5, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center };
        square.SetResourceReference(Shape.StrokeProperty, "Theme.accent-2");
        return square;
    }
    private static FrameworkElement LegendItem(FrameworkElement marker, string label)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
        marker.Margin = new Thickness(0, 0, 4, 0);
        item.Children.Add(marker);
        var text = new TextBlock { Text = label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        item.Children.Add(text);
        return item;
    }

    // ---- Detail panel: selected day -------------------------------------------------------------------

    private async Task SelectDateAsync(DateOnly date)
    {
        if (busy || !TryLeaveEditor()) return;
        selectedDate = date;
        if (mode == ViewMode.Month && (date.Year != visibleDate.Year || date.Month != visibleDate.Month))
        {
            visibleDate = date;
            UpdatePeriodLabel();
            panel = PanelMode.Day;
            await RefreshAsync();
            return;
        }
        RenderItems();
        ShowDay(date);
    }

    private void ShowDay(DateOnly date)
    {
        selectedDate = date;
        panel = PanelMode.Day; editingId = null; eventEditorDirty = null;
        var root = new DockPanel();
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

        // "11월 18일" (15 Bold) + "화요일" (12 muted) + holiday name in the danger colour.
        var head = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new TextBlock { Text = date.ToDateTime(TimeOnly.MinValue).ToString("M월 d일", Korean), FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Bottom });
        var weekday = new TextBlock { Text = date.ToDateTime(TimeOnly.MinValue).ToString("dddd", Korean), FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 1) };
        weekday.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        head.Children.Add(weekday);
        if (HolidayName(date) is string holiday)
        {
            var name = new TextBlock { Text = holiday, FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.danger");
            head.Children.Add(name);
        }
        body.Children.Add(head);

        var items = visibleItems.Where(item => OccursOnDate(item, date)).ToArray();
        var events = items.Where(x => x.Type == WorkItemType.Event).ToArray();
        var todos = items.Where(x => x.Type == WorkItemType.Todo).ToArray();
        if (events.Length > 0) { body.Children.Add(GroupHeader("일정", events.Length)); foreach (var item in events) body.Children.Add(ItemRow(item, date, withCheck: true)); }
        if (todos.Length > 0) { body.Children.Add(GroupHeader("할 일", todos.Length)); foreach (var item in todos) body.Children.Add(ItemRow(item, date, withCheck: true)); }
        if (items.Length == 0)
        {
            var empty = new TextBlock { Text = "일정·할 일 없음", FontSize = 13, Margin = new Thickness(0, 4, 0, 8) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
            body.Children.Add(empty);
        }
        body.Children.Add(AddRow(date));
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        DetailRequested?.Invoke(root);
    }

    private static FrameworkElement GroupHeader(string label, int count)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 2) };
        var name = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        var number = new TextBlock { Text = count.ToString(CultureInfo.InvariantCulture), FontFamily = AppTheme.PixelMonoFont, FontSize = 12, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };
        number.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        line.Children.Add(name); line.Children.Add(number);
        return line;
    }

    // Dashed 32px "이 날에 추가" → 일정 (event editor) / 할 일 (an input due on this day, Enter adds).
    private FrameworkElement AddRow(DateOnly date)
    {
        var slot = new ContentControl { Margin = new Thickness(0, 10, 0, 0), Focusable = false };
        var frame = new Grid { Height = 32, Cursor = Cursors.Hand, Background = Brushes.Transparent, Focusable = true };
        var dash = new Rectangle { RadiusX = 8, RadiusY = 8, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, SnapsToDevicePixels = true };
        dash.SetResourceReference(Shape.StrokeProperty, "Theme.edge");
        frame.Children.Add(dash);
        var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var plus = new LucideIcon { Kind = "plus", Margin = new Thickness(0, 0, 8, 0) };
        plus.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        var text = new TextBlock { Text = "이 날에 추가", FontSize = 13 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        label.Children.Add(plus); label.Children.Add(text);
        frame.Children.Add(label);
        System.Windows.Automation.AutomationProperties.SetName(frame, "이 날에 추가");
        slot.Content = frame;

        var menu = new ContextMenu { PlacementTarget = frame, Placement = PlacementMode.Bottom };
        var addEvent = new MenuItem { Header = "일정" };
        addEvent.Click += (_, _) => ShowEventEditor(null, date);
        var addTodo = new MenuItem { Header = "할 일" };
        addTodo.Click += (_, _) => slot.Content = TodoInput(date, () => slot.Content = frame);
        menu.Items.Add(addEvent); menu.Items.Add(addTodo);
        void Open() { menu.IsOpen = true; }
        frame.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(); };
        frame.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Open(); } };
        return slot;
    }

    private FrameworkElement TodoInput(DateOnly date, Action cancel)
    {
        var grid = new Grid();
        var input = new TextBox { MaxLength = 2000 };
        input.SetResourceReference(StyleProperty, "Ui.Input");
        System.Windows.Automation.AutomationProperties.SetName(input, "새 할 일");
        var hint = new TextBlock { Text = "할 일 입력 · Enter로 추가", FontSize = 13, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        grid.Children.Add(input); grid.Children.Add(hint);
        input.TextChanged += (_, _) => hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; cancel(); return; }
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(input.Text)) return;
            // Same session and save as the 할 일 tab; the calendar refreshes when the save lands (TodoView.Saved).
            if (Todos?.AddForDate(input.Text, date) == true) input.Clear();
            else SetStatus(StatusKind.Error, "할 일 목록을 아직 읽지 못함 · 잠시 후 다시");
        };
        input.Loaded += (_, _) => input.Focus();
        return grid;
    }

    private async Task OpenItemAsync(WorkItem item, DateOnly date)
    {
        if (busy) return;
        if (panel is PanelMode.EditEvent or PanelMode.EditTodo && editingId == item.Id) return;
        if (!TryLeaveEditor()) return;
        if (selectedDate != date) { selectedDate = date; RenderItems(); }
        if (item.Type == WorkItemType.Event) { ShowEventEditor(item, date); return; }
        await ShowTodoEditorAsync(item.Id, date);
    }

    private TodoEditorContext TodoContext(Guid id, DateOnly date) => new(
        date.ToDateTime(TimeOnly.MinValue).ToString("M월 d일", Korean),
        () => { if (TryLeaveEditor()) ShowDay(date); },
        () => { if (TryLeaveEditor()) { ClearSelection(); ShowTodos?.Invoke(id); } });

    // To-dos use the shared 7-1b panel (same fields, same session and saving as the 할 일 tab).
    private async Task ShowTodoEditorAsync(Guid id, DateOnly date)
    {
        if (Todos is null) return;
        var editor = Todos.BuildEditor(id, TodoContext(id, date));
        if (editor is null && Todos.IsListLoaded) { await Todos.ReloadAsync(); editor = Todos.BuildEditor(id, TodoContext(id, date)); }
        if (editor is null) { SetStatus(StatusKind.Error, "할 일을 찾지 못함 · 잠시 후 다시"); return; }
        panel = PanelMode.EditTodo; editingId = id; eventEditorDirty = null;
        DetailRequested?.Invoke(editor);
    }

    // ---- Detail panel: event editor (from the old CalendarEventEditorWindow, same checks) ---------------

    private void ShowEventEditor(WorkItem? existing, DateOnly date)
    {
        selectedDate = date;
        var hooks = new EventEditorHooks(date.ToDateTime(TimeOnly.MinValue).ToString("M월 d일", Korean), () => { if (TryLeaveEditor()) ShowDay(date); },
            null, null, SetStatus, shown => { selectedDate = shown; RenderItems(); ShowDay(shown); return Task.CompletedTask; });
        var (root, dirty) = BuildEventEditor(existing, date, hooks);
        panel = PanelMode.EditEvent; editingId = existing?.Id; eventEditorDirty = dirty;
        DetailRequested?.Invoke(root);
    }

    /// <summary>
    /// The event editor panel (7-1c), shared with the 타임라인 tab (7-1d). The hooks give the top button (뒤로 or
    /// 캘린더에서 보기), where status goes, and what happens after a save, delete or move (Done, with the date to show).
    /// Returns the panel and whether it holds unsaved values.
    /// </summary>
    internal (FrameworkElement Panel, Func<bool> Dirty) BuildEventEditor(WorkItem? existing, DateOnly date, EventEditorHooks hooks)
    {
        var root = new DockPanel();
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 8) };
        if (hooks.BackLabel is not null)
        {
            var back = new Button { Content = hooks.BackLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 8) };
            back.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            UiPart.SetIcon(back, "chevron-left");
            back.Click += (_, _) => hooks.Back?.Invoke();
            body.Children.Add(back);
        }
        if (hooks.TopLabel is not null)
        {
            var top = new Button { Content = hooks.TopLabel, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 8) };
            top.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            UiPart.SetIcon(top, "calendar");
            top.Click += (_, _) => hooks.TopAction?.Invoke();
            body.Children.Add(top);
        }

        TextBox Input(string name, int max)
        {
            var box = new TextBox { MaxLength = max };
            box.SetResourceReference(StyleProperty, "Ui.Input");
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        var titleInput = Input("제목", 240);
        var startDateInput = new ThemedDatePicker { Width = 150 };
        var startTimeInput = Input("시작 시각", 5); startTimeInput.Width = 86;
        var endDateInput = new ThemedDatePicker { Width = 150 };
        var endTimeInput = Input("끝 시각", 5); endTimeInput.Width = 86;
        startTimeInput.ToolTip = endTimeInput.ToolTip = "24시간제 HH:mm · " + TimeZoneInfo.Local.DisplayName;
        System.Windows.Automation.AutomationProperties.SetName(startDateInput, "시작 날짜");
        System.Windows.Automation.AutomationProperties.SetName(endDateInput, "끝 날짜");
        var allDayInput = new CheckBox { Content = "하루 종일", Margin = new Thickness(0, 0, 16, 0) };
        var noEndInput = new CheckBox { Content = "끝 시각 없음" };
        var locationInput = Input("장소", 500);
        var memoInput = new TextBox { MaxLength = 8000 };
        memoInput.SetResourceReference(StyleProperty, "Ui.TextArea");
        System.Windows.Automation.AutomationProperties.SetName(memoInput, "메모");
        var validation = new TextBlock { TextWrapping = TextWrapping.Wrap };
        validation.SetResourceReference(StyleProperty, "Ui.FieldError");
        validation.TextTrimming = TextTrimming.None;

        body.Children.Add(Field("제목", titleInput));
        var options = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        options.Children.Add(allDayInput); options.Children.Add(noEndInput);
        body.Children.Add(options);
        var startRow = new WrapPanel();
        startRow.Children.Add(Field("시작 날짜", startDateInput, new Thickness(0, 0, 8, 8)));
        startRow.Children.Add(Field("시작 시각", startTimeInput, new Thickness(0, 0, 0, 8)));
        body.Children.Add(startRow);
        var endRow = new WrapPanel();
        var endDateField = Field("끝 날짜", endDateInput, new Thickness(0, 0, 8, 8));
        endRow.Children.Add(endDateField);
        endRow.Children.Add(Field("끝 시각", endTimeInput, new Thickness(0, 0, 0, 8)));
        body.Children.Add(endRow);
        body.Children.Add(Field("장소 · 선택", locationInput));
        body.Children.Add(Field("메모", memoInput));
        body.Children.Add(validation);

        if (existing is null)
        {
            var now = DateTime.Now;
            var rounded = now.AddMinutes(30 - now.Minute % 30);
            DateTime start = date.ToDateTime(TimeOnly.FromDateTime(rounded));
            DateTime end = start.AddHours(1);
            startDateInput.SelectedDate = start.Date;
            startTimeInput.Text = start.ToString("HH:mm", CultureInfo.InvariantCulture);
            endDateInput.SelectedDate = end.Date;
            endTimeInput.Text = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else
        {
            titleInput.Text = existing.Title;
            locationInput.Text = existing.Location ?? string.Empty;
            memoInput.Text = existing.Body ?? string.Empty;
            allDayInput.IsChecked = existing.AllDay;
            noEndInput.IsChecked = !existing.AllDay && existing.EndAt is null;
            if (existing.AllDay && existing.StartDate is not null && existing.EndDateExclusive is not null)
            {
                startDateInput.SelectedDate = existing.StartDate.Value.ToDateTime(TimeOnly.MinValue);
                endDateInput.SelectedDate = existing.EndDateExclusive.Value.AddDays(-1).ToDateTime(TimeOnly.MinValue);
            }
            else if (existing.StartAt is not null)
            {
                DateTime localStart = TimeZoneInfo.ConvertTime(existing.StartAt.Value, TimeZoneInfo.Local).DateTime;
                startDateInput.SelectedDate = localStart.Date;
                startTimeInput.Text = localStart.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (existing.EndAt is not null)
                {
                    DateTime localEnd = TimeZoneInfo.ConvertTime(existing.EndAt.Value, TimeZoneInfo.Local).DateTime;
                    endDateInput.SelectedDate = localEnd.Date;
                    endTimeInput.Text = localEnd.ToString("HH:mm", CultureInfo.InvariantCulture);
                }
            }
        }
        void UpdateTimeControls()
        {
            bool allDay = allDayInput.IsChecked == true;
            bool noEnd = noEndInput.IsChecked == true;
            startTimeInput.IsEnabled = !allDay;
            endTimeInput.IsEnabled = !allDay && !noEnd;
            endDateInput.IsEnabled = !noEnd || allDay;
            noEndInput.IsEnabled = !allDay;
            ((TextBlock)((StackPanel)endDateField).Children[0]).Text = allDay ? "마지막 날" : "끝 날짜";
        }
        allDayInput.Checked += (_, _) => UpdateTimeControls(); allDayInput.Unchecked += (_, _) => UpdateTimeControls();
        noEndInput.Checked += (_, _) => UpdateTimeControls(); noEndInput.Unchecked += (_, _) => UpdateTimeControls();
        UpdateTimeControls();

        string Snapshot() => string.Join("\u001f", titleInput.Text, locationInput.Text, memoInput.Text, allDayInput.IsChecked, noEndInput.IsChecked,
            startDateInput.SelectedDate, startTimeInput.Text, endDateInput.SelectedDate, endTimeInput.Text);
        string initial = Snapshot();

        // Bottom: 저장 (primary), 삭제 (existing), 할 일로 옮기기 (existing).
        var actions = new WrapPanel { Margin = new Thickness(12, 8, 12, 12) };
        var save = new Button { Content = "저장", Margin = new Thickness(0, 0, 4, 0) };
        save.SetResourceReference(StyleProperty, "Ui.Button.Primary");
        actions.Children.Add(save);
        if (existing is not null)
        {
            var delete = new Button { Content = "삭제", Margin = new Thickness(0, 0, 4, 0) };
            delete.SetResourceReference(StyleProperty, "Ui.Button.Danger");
            UiPart.SetIcon(delete, "trash");
            delete.Click += async (_, _) => await DeleteEventAsync(existing, date, hooks);
            actions.Children.Add(delete);
            var move = new Button { Content = "할 일로 옮기기" };
            move.SetResourceReference(StyleProperty, "Ui.Button.Quiet");
            move.Click += async (_, _) => await MoveEventToTodoAsync(existing, date, hooks);
            actions.Children.Add(move);
        }
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        async Task SaveAsync()
        {
            if (busy) return;
            validation.Text = string.Empty;
            if (BuildEvent() is not WorkItem result) return;
            busy = true; SetBusyState(); save.IsEnabled = false;
            hooks.Status(StatusKind.Info, "저장 중", null, null);
            bool persisted = false;
            try
            {
                if (existing is null) await provider.CreateAsync(result);
                else if (!await provider.UpdateAsync(result))
                {
                    await LoadItemsAsync();
                    hooks.Status(StatusKind.Error, "일정이 다른 곳에서 바뀜 · 목록 새로 읽음", null, null);
                    return;
                }
                persisted = true;
                DateOnly shown = startDateInput.SelectedDate is DateTime d ? DateOnly.FromDateTime(d) : date;
                await LoadItemsAsync();
                await hooks.Done(shown);
                hooks.Status(StatusKind.Success, existing is null ? "일정 저장됨" : "일정 수정됨", null, null);
            }
            catch
            {
                // The editor stays open with the values, so nothing typed is lost.
                if (persisted) hooks.Status(StatusKind.Error, "저장됨 · 목록 새로 읽기 실패", "다시 시도", () => _ = RefreshAsync());
                else hooks.Status(StatusKind.Error, "저장 실패 · 입력 확인", "다시 시도", () => _ = SaveAsync());
            }
            finally { busy = false; SetBusyState(); save.IsEnabled = true; }
        }
        save.Click += async (_, _) => await SaveAsync();

        WorkItem? BuildEvent()
        {
            string title = titleInput.Text.Trim();
            if (title.Length == 0) { validation.Text = "일정 제목 입력"; titleInput.Focus(); return null; }
            if (startDateInput.SelectedDate is null) { validation.Text = "시작 날짜 선택"; return null; }
            bool allDay = allDayInput.IsChecked == true;
            DateOnly startDate = DateOnly.FromDateTime(startDateInput.SelectedDate.Value);
            DateTimeOffset? startAt = null, endAt = null;
            DateOnly? storedStartDate = null, endDateExclusive = null;
            if (allDay)
            {
                if (endDateInput.SelectedDate is null) { validation.Text = "마지막 날짜 선택"; return null; }
                DateOnly lastDate = DateOnly.FromDateTime(endDateInput.SelectedDate.Value);
                if (lastDate < startDate || lastDate == DateOnly.MaxValue) { validation.Text = "마지막 날짜는 시작 날짜와 같거나 그 뒤"; return null; }
                storedStartDate = startDate;
                endDateExclusive = lastDate.AddDays(1);
            }
            else
            {
                if (!TryGetLocalInstant(startDateInput.SelectedDate.Value, startTimeInput.Text, "시작", validation, out startAt)) return null;
                if (noEndInput.IsChecked != true)
                {
                    if (endDateInput.SelectedDate is null) { validation.Text = "끝 날짜 선택 · 또는 '끝 시각 없음'"; return null; }
                    if (!TryGetLocalInstant(endDateInput.SelectedDate.Value, endTimeInput.Text, "끝", validation, out endAt)) return null;
                    if (endAt <= startAt) { validation.Text = "끝 시각은 시작 시각보다 뒤"; return null; }
                }
            }
            WorkItem item = existing is null
                ? new WorkItem { Type = WorkItemType.Event, Title = title, Source = WorkItemSource.Manual, Status = WorkItemStatus.Confirmed }
                : existing with { Title = title };
            return item with
            {
                Title = title,
                Location = locationInput.Text,
                Body = string.IsNullOrWhiteSpace(memoInput.Text) ? null : memoInput.Text,
                AllDay = allDay,
                StartDate = storedStartDate,
                EndDateExclusive = endDateExclusive,
                StartAt = startAt,
                EndAt = endAt,
                TimeZoneId = TimeZoneInfo.Local.Id,
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }

        if (existing is null) titleInput.Loaded += (_, _) => titleInput.Focus();
        return (root, () => Snapshot() != initial);
    }

    private static bool TryGetLocalInstant(DateTime selectedDate, string timeText, string fieldName, TextBlock validation, out DateTimeOffset? value)
    {
        value = null;
        if (!TimeOnly.TryParseExact(timeText.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
        { validation.Text = $"{fieldName} 시각은 15:30처럼 24시간제로 입력"; return false; }
        DateTime localTime = DateTime.SpecifyKind(selectedDate.Date.Add(time.ToTimeSpan()), DateTimeKind.Unspecified);
        TimeZoneInfo zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(localTime)) { validation.Text = $"{fieldName} 시각이 시간대 변경으로 없는 시각 · 다른 시각 선택"; return false; }
        if (zone.IsAmbiguousTime(localTime)) { validation.Text = $"{fieldName} 시각이 두 번 있는 시간대 · 다른 시각 선택"; return false; }
        value = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localTime, zone));
        return true;
    }

    private static FrameworkElement Field(string label, FrameworkElement input, Thickness? margin = null)
    {
        var field = new StackPanel { Margin = margin ?? new Thickness(0, 0, 0, 8) };
        var text = new TextBlock { Text = label };
        text.SetResourceReference(StyleProperty, "Ui.FieldLabel");
        field.Children.Add(text); field.Children.Add(input);
        return field;
    }

    private async Task DeleteEventAsync(WorkItem item, DateOnly date, EventEditorHooks hooks)
    {
        if (busy) return;
        var answer = ProductDialog.Show(Host, $"‘{item.Title}’ 일정 완전히 삭제\n되돌릴 수 없음", "일정 삭제 확인",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger: true);
        if (answer != MessageBoxResult.Yes) return;
        busy = true; SetBusyState();
        bool deleted = false;
        try
        {
            if (!await provider.DeleteAsync(item.Id))
            {
                await LoadItemsAsync();
                hooks.Status(StatusKind.Warning, "이미 삭제됐거나 바뀐 일정 · 목록 새로 읽음", null, null);
            }
            else
            {
                deleted = true;
                await LoadItemsAsync();
                hooks.Status(StatusKind.Success, "일정 삭제됨", null, null);
            }
            await hooks.Done(date);
        }
        catch
        {
            hooks.Status(StatusKind.Error, deleted ? "삭제됨 · 목록 새로 읽기 실패" : "삭제 실패", "다시 시도", () => _ = RefreshAsync());
        }
        finally { busy = false; SetBusyState(); }
    }

    private async Task MoveEventToTodoAsync(WorkItem item, DateOnly date, EventEditorHooks hooks)
    {
        if (busy || item.Type != WorkItemType.Event) return;
        var answer = ProductDialog.Show(Host, $"‘{item.Title}’ 일정을 할 일로 옮기기\n캘린더에도 계속 표시",
            "할 일로 옮기기", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await ApplyTodoChangeAsync(item, current => provider.UpdateAsync(CalendarTodoBridge.ConvertEvent(current)), "할 일로 옮김 · 캘린더에도 계속 표시", hooks.Status);
        await hooks.Done(date);
    }

    // Calendar → to-do changes keep the same flush/reload boundary and staleness check as before.
    private async Task ApplyTodoChangeAsync(WorkItem original, Func<WorkItem, Task<bool>> change, string success, Action<StatusKind?, string?, string?, Action?> report)
    {
        busy = true;
        SetBusyState();
        bool persisted = false;
        try
        {
            bool stale = false;
            persisted = await TodoView.ApplyCalendarChangeAsync(async () =>
            {
                var current = await provider.GetAsync(original.Id);
                if (current is null || current.Type != original.Type || current.UpdatedAt != original.UpdatedAt)
                { stale = true; return false; }
                return await change(current);
            });
            await LoadItemsAsync();
            if (persisted) report(StatusKind.Success, success, null, null);
            else if (stale) report(StatusKind.Warning, "다른 곳에서 항목이 바뀜 · 새 목록 확인 후 다시", null, null);
            else report(StatusKind.Error, "항목 저장 실패 · 목록 새로 읽음", null, null);
        }
        catch
        {
            report(StatusKind.Error, persisted ? "변경됨 · 목록 새로 읽기 실패" : "변경 실패 · 할 일 탭의 저장 상태 확인", "다시 시도", () => _ = RefreshAsync());
        }
        finally { busy = false; SetBusyState(); }
    }

    // ---- Dates ------------------------------------------------------------------------------------------

    private static bool IsDone(WorkItem item) => item.Type == WorkItemType.Todo && item.Status == WorkItemStatus.Done;

    private static string? ShortTime(WorkItem item)
    {
        if (item.Type == WorkItemType.Todo)
            return item.DueAt is DateTimeOffset due ? TimeZoneInfo.ConvertTime(due, TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture) : null;
        if (item.AllDay || item.StartAt is null) return null;
        return TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    // Time column of a row: "14:00", "종일", or empty for a to-do without a time.
    private static string RowTime(WorkItem item, DateOnly date)
    {
        if (item.Type == WorkItemType.Todo) return ShortTime(item) ?? "";
        if (item.AllDay) return "종일";
        if (item.StartAt is null) return "";
        var start = TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local);
        return DateOnly.FromDateTime(start.DateTime) == date ? start.ToString("HH:mm", CultureInfo.InvariantCulture) : "계속";
    }

    private static DateOnly? GetTodoDueDate(WorkItem item) => item.DueDate ??
        (item.DueAt is DateTimeOffset due ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(due, TimeZoneInfo.Local).DateTime) : null);

    private static bool HasTodoSpan(WorkItem item) => item.Type == WorkItemType.Todo &&
        CalendarTodoBridge.StartDate(item) is DateOnly start && GetTodoDueDate(item) is DateOnly end && start < end;

    private static bool OccursOnDate(WorkItem item, DateOnly date)
    {
        if (item.Type == WorkItemType.Todo)
        {
            DateOnly? end = GetTodoDueDate(item);
            DateOnly? start = CalendarTodoBridge.StartDate(item);
            return end is not null && date <= end && date >= (start is not null && start < end ? start : end);
        }
        if (item.AllDay && item.StartDate is not null)
            return date >= item.StartDate.Value && item.EndDateExclusive is not null && date < item.EndDateExclusive.Value;
        if (item.StartAt is null) return false;

        DateOnly startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local).DateTime);
        if (item.EndAt is null) return date == startDate;
        DateTimeOffset localEnd = TimeZoneInfo.ConvertTime(item.EndAt.Value, TimeZoneInfo.Local);
        DateOnly lastDate = DateOnly.FromDateTime(localEnd.DateTime);
        if (localEnd.TimeOfDay == TimeSpan.Zero)
        {
            if (lastDate == DateOnly.MinValue) return false;
            lastDate = lastDate.AddDays(-1);
        }
        return date >= startDate && date <= lastDate;
    }

    private DateTimeOffset GetLocalSortValue(WorkItem item)
    {
        if (item.Type == WorkItemType.Todo)
            return item.DueAt is DateTimeOffset due
                ? TimeZoneInfo.ConvertTime(due, TimeZoneInfo.Local)
                : new DateTimeOffset(item.DueDate!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        if (item.AllDay && item.StartDate is not null)
            return new DateTimeOffset(item.StartDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return item.StartAt is null
            ? DateTimeOffset.MaxValue
            : TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local);
    }

    private DateOnly GetRangeStart()
    {
        if (mode == ViewMode.Month)
        {
            var monthStart = new DateOnly(visibleDate.Year, visibleDate.Month, 1);
            return monthStart.AddDays(-(int)monthStart.DayOfWeek);
        }
        if (mode == ViewMode.Day) return visibleDate;
        return visibleDate.AddDays(-(int)visibleDate.DayOfWeek);
    }

    private DateOnly GetRangeEndExclusive() => GetRangeStart().AddDays(mode switch
    {
        ViewMode.Month => GetMonthGridDayCount(),
        ViewMode.Week => 7,
        _ => 1
    });

    private int GetMonthGridDayCount()
    {
        var monthStart = new DateOnly(visibleDate.Year, visibleDate.Month, 1);
        int daysSinceSunday = (int)monthStart.DayOfWeek;
        int daysInMonth = DateTime.DaysInMonth(visibleDate.Year, visibleDate.Month);
        return (daysSinceSunday + daysInMonth + 6) / 7 * 7;
    }

    private string WeekLabel()
    {
        DateOnly start = GetRangeStart(), last = GetRangeEndExclusive().AddDays(-1);
        return start.Month == last.Month ? $"{start.Month}월 {start.Day}일–{last.Day}일" : $"{start.Month}월 {start.Day}일–{last.Month}월 {last.Day}일";
    }

    // '2026년 11월' · '11월 16일–22일' · '11월 18일 화요일'.
    private void UpdatePeriodLabel()
    {
        periodLabel.Text = mode switch
        {
            ViewMode.Month => visibleDate.ToDateTime(TimeOnly.MinValue).ToString("yyyy년 M월", Korean),
            ViewMode.Week => WeekLabel(),
            _ => visibleDate.ToDateTime(TimeOnly.MinValue).ToString("M월 d일 dddd", Korean)
        };
    }

    private void SetBusyState()
    {
        foreach (var control in navigation) control.IsEnabled = !busy;
        host.IsEnabled = !busy;
    }
}

/// <summary>Month-cell item lines: as many as fit, then "+N" (the last child is the "+N" text).</summary>
internal sealed class DayLinesPanel : Panel
{
    private int shown;
    public DayLinesPanel() => ClipToBounds = true;

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count - 1;
        if (count < 0) return default;
        var more = (TextBlock)InternalChildren[count];
        double width = availableSize.Width, limit = availableSize.Height, used = 0;
        var heights = new double[count];
        for (int i = 0; i < count; i++)
        {
            InternalChildren[i].Measure(new Size(width, double.PositiveInfinity));
            heights[i] = InternalChildren[i].DesiredSize.Height;
        }
        double total = heights.Sum();
        if (double.IsInfinity(limit) || total <= limit)
        {
            shown = count;
            more.Text = string.Empty;
            more.Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, total);
        }
        more.Text = "+" + count;
        more.Measure(new Size(width, double.PositiveInfinity));
        double reserve = more.DesiredSize.Height;
        shown = 0;
        while (shown < count && used + heights[shown] + reserve <= limit) used += heights[shown++];
        more.Text = $"+{count - shown}";
        more.Measure(new Size(width, double.PositiveInfinity));
        return new Size(width, Math.Min(limit, used + reserve));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = InternalChildren.Count - 1;
        double y = 0;
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            if (i < shown) { child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height)); y += child.DesiredSize.Height; }
            else child.Arrange(new Rect(0, finalSize.Height + 1000, finalSize.Width, child.DesiredSize.Height)); // clipped away
        }
        if (count >= 0)
        {
            var more = InternalChildren[count];
            more.Arrange(shown < count ? new Rect(0, y, finalSize.Width, more.DesiredSize.Height) : new Rect(0, finalSize.Height + 1000, finalSize.Width, more.DesiredSize.Height));
        }
        return finalSize;
    }
}
