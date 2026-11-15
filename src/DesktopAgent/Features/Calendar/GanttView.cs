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
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.Calendar;

// The 타임라인 tab of the planner window (docs/features/menu-redesign.md 7-1a, 7-1d). The code keeps the name Gantt.
// 7-1d: the whole period fits without horizontal scrolling (title column 190px, the rest split by day), bars and markers
// match the calendar's pair (event = accent, to-do = accent-2), and a row opens the shared event / to-do editor panel.
// Period rules (GanttTimeline) and storage are unchanged.
internal sealed class GanttView : UserControl
{
    private const double LabelWidth = 190;
    private const double RowHeight = 32;
    private enum Span { TwoWeeks, Month }
    private enum PanelMode { None, EditEvent, EditTodo }

    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    private readonly IWorkItemProvider provider;
    private readonly CalendarSettingsStore settings = new();
    private readonly Canvas shading = new() { IsHitTestVisible = false };
    private readonly Canvas header = new() { Height = 24, ClipToBounds = true };
    private readonly Canvas todayMark = new() { IsHitTestVisible = false };
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll;
    private readonly TextBlock periodLabel = new() { FontSize = 15, FontWeight = FontWeights.Bold, MinWidth = 92, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    private readonly RadioButton[] spanTabs = new RadioButton[2];
    private readonly List<Control> navigation = new();
    private Span span = Span.Month;
    private DateOnly anchor;
    private bool showHolidays = true;
    private bool loading;
    private bool switchingSpan;
    private double renderedDayWidth;
    private IReadOnlyList<GanttPeriod> periods = Array.Empty<GanttPeriod>();
    private Guid? selectedId;
    private PanelMode panel = PanelMode.None;
    private Func<bool>? eventEditorDirty;
    private (StatusKind? Kind, string? Text, string? Action, Action? Run) status;
    private (string? Label, string? Text) summary;

    /// <summary>Tool-row content for the planner: ‹ period › · 오늘 · 2주 | 한 달.</summary>
    internal FrameworkElement Tools { get; }
    /// <summary>"캘린더에서 보기": the planner's 캘린더 tab on that day (the old bar click).</summary>
    internal Func<DateOnly, Task>? ShowInCalendar { get; set; }
    /// <summary>The 캘린더 tab, whose event editor panel is shared here.</summary>
    internal CalendarView? Calendar { get; set; }
    internal TodoView? Todos { get; private set; }
    internal Action<Guid?>? ShowTodos { get; set; }
    internal Action<UIElement?>? DetailRequested { get; set; }
    internal Action<StatusKind?, string?, string?, Action?>? StatusChanged { get; set; }
    internal Action<string?, string?>? SummaryChanged { get; set; }

    private Window Host => Window.GetWindow(this) ?? Application.Current.MainWindow;
    private DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    internal GanttView()
    {
        provider = ((App)Application.Current).WorkItems;
        anchor = MonthStart(Today);
        Tools = BuildTools();

        // Header (dates) and rows share one day width; the weekend shading and the today line span both.
        var body = new Grid { Margin = new Thickness(16, 12, 16, 8) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        Grid.SetRowSpan(shading, 2); body.Children.Add(shading);
        body.Children.Add(header);
        scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1); body.Children.Add(scroll);
        Grid.SetRowSpan(todayMark, 2); body.Children.Add(todayMark);
        Content = body;
        scroll.SizeChanged += (_, _) => { if (Math.Abs(DayWidth() - renderedDayWidth) > 0.5) Render(); };

        TodoView.Saved += OnTodoSaved;
        CalendarSettingsStore.Changed += OnSettingsChanged;
        Loaded += async (_, _) =>
        {
            try { showHolidays = (await settings.LoadAsync()).ShowKoreanHolidays; } catch { /* defaults; the calendar tab reports it */ }
            await RefreshAsync();
        };
        UpdatePeriodLabel();
    }

    internal void AttachTodos(TodoView todos)
    {
        Todos = todos;
        todos.ListReloaded += OnTodosReloaded;
    }

    internal void OnHostClosed()
    {
        TodoView.Saved -= OnTodoSaved;
        CalendarSettingsStore.Changed -= OnSettingsChanged;
        if (Todos is not null) Todos.ListReloaded -= OnTodosReloaded;
    }

    /// <summary>Old window Activated: the planner calls it when this tab is shown or the window activates on it.</summary>
    internal async void OnShown() { if (IsLoaded && !loading) await RefreshAsync(); }

    internal void ReplayStatus()
    {
        StatusChanged?.Invoke(status.Kind, status.Text, status.Action, status.Run);
        SummaryChanged?.Invoke(summary.Label, summary.Text);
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
    private async void OnSettingsChanged(CalendarPreferences preferences) { showHolidays = preferences.ShowKoreanHolidays; await RefreshAsync(); }

    // ---- Editing panel (same rules as the 캘린더 tab: leave checks, Esc steps) ---------------------------

    /// <summary>Esc: an open editor closes (after the unsaved check); false when nothing is open.</summary>
    internal bool HandleEscape()
    {
        if (panel == PanelMode.None) return false;
        if (TryLeaveEditor()) ClearSelection();
        return true;
    }

    internal bool TryLeaveEditor()
    {
        if (panel == PanelMode.EditEvent && eventEditorDirty?.Invoke() == true)
        {
            var answer = ProductDialog.Show(Host, "저장 안 한 일정 변경 버리기 · '아니요'면 계속 편집", "편집 중",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return false;
        }
        if (panel == PanelMode.EditTodo && selectedId is Guid id && Todos?.HasUnapplied(id) == true && !Todos.ConfirmDiscardUnapplied()) return false;
        panel = PanelMode.None; eventEditorDirty = null;
        return true;
    }

    internal void OnHostClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (panel == PanelMode.EditEvent && !TryLeaveEditor()) e.Cancel = true;
    }

    internal void ClearSelection()
    {
        selectedId = null;
        panel = PanelMode.None; eventEditorDirty = null;
        DetailRequested?.Invoke(null);
        RenderRows();
    }

    private static DateOnly AnchorDate(GanttPeriod period) => period.DeadlineOnly ? period.End : period.Start;

    private async Task OpenAsync(GanttPeriod period)
    {
        if (selectedId == period.Item.Id && panel != PanelMode.None) return;
        if (!TryLeaveEditor()) return;
        selectedId = period.Item.Id;
        RenderRows();
        DateOnly date = AnchorDate(period);
        if (period.Item.Type == WorkItemType.Event && Calendar is not null)
        {
            var hooks = new EventEditorHooks(null, null, "캘린더에서 보기", () => _ = ShowInCalendarFromEditorAsync(date), SetStatus,
                async _ => { ClearSelection(); await RefreshAsync(); });
            var (editor, dirty) = Calendar.BuildEventEditor(period.Item, date, hooks);
            panel = PanelMode.EditEvent; eventEditorDirty = dirty;
            DetailRequested?.Invoke(editor);
            return;
        }
        if (Todos is null) return;
        var built = Todos.BuildEditor(period.Item.Id, TodoContext(period.Item.Id, date));
        if (built is null && Todos.IsListLoaded) { await Todos.ReloadAsync(); built = Todos.BuildEditor(period.Item.Id, TodoContext(period.Item.Id, date)); }
        if (built is null) { SetStatus(StatusKind.Error, "할 일을 찾지 못함 · 잠시 후 다시"); return; }
        panel = PanelMode.EditTodo; eventEditorDirty = null;
        DetailRequested?.Invoke(built);
    }

    // The shared 7-1b panel; no back button here (the panel just closes), plus 캘린더에서 보기.
    private TodoEditorContext TodoContext(Guid id, DateOnly date) => new(null,
        () => ClearSelection(),
        () => { if (TryLeaveEditor()) { ClearSelection(); ShowTodos?.Invoke(id); } },
        "캘린더에서 보기", () => _ = ShowInCalendarFromEditorAsync(date));

    private async Task ShowInCalendarFromEditorAsync(DateOnly date)
    {
        if (!TryLeaveEditor()) return;
        ClearSelection();
        if (ShowInCalendar is not null) await ShowInCalendar(date);
    }

    private void OnTodosReloaded()
    {
        if (panel != PanelMode.EditTodo || selectedId is not Guid id) return;
        var period = periods.FirstOrDefault(p => p.Item.Id == id);
        if (period is not null && Todos?.BuildEditor(id, TodoContext(id, AnchorDate(period))) is FrameworkElement editor) DetailRequested?.Invoke(editor);
        else ClearSelection();
    }

    // ---- Tool row (same parts and spacing as the 캘린더 tab) ---------------------------------------------

    private FrameworkElement BuildTools()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var rule = new Border { Width = 1, Height = 20, Margin = new Thickness(0, 0, 10, 0) };
        rule.SetResourceReference(Border.BackgroundProperty, "Theme.rule");
        row.Children.Add(rule);
        Button IconButton(string icon, string name, int direction)
        {
            var button = new Button { Width = 28, Height = 28, ToolTip = name };
            button.SetResourceReference(StyleProperty, "Ui.Button.Icon");
            UiPart.SetIcon(button, icon);
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += async (_, _) => await MoveAsync(direction);
            navigation.Add(button);
            return button;
        }
        row.Children.Add(IconButton("chevron-left", "이전", -1));
        row.Children.Add(periodLabel);
        row.Children.Add(IconButton("chevron-right", "다음", 1));
        var todayButton = new Button { Content = "오늘", Height = 28, Padding = new Thickness(10, 0, 10, 0), FontSize = 12, Margin = new Thickness(6, 0, 10, 0) };
        todayButton.SetResourceReference(StyleProperty, "Ui.Button");
        todayButton.Click += async (_, _) => { if (loading) return; anchor = span == Span.Month ? MonthStart(Today) : WeekStart(Today); UpdatePeriodLabel(); await RefreshAsync(); };
        navigation.Add(todayButton);
        row.Children.Add(todayButton);
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabs = new Border { Child = group };
        tabs.SetResourceReference(StyleProperty, "Ui.TabGroup");
        foreach (var (value, label) in new[] { (Span.TwoWeeks, "2주"), (Span.Month, "한 달") })
        {
            var tab = new RadioButton { Content = label, GroupName = "timeline-span-" + GetHashCode(), IsChecked = value == span };
            tab.SetResourceReference(StyleProperty, "Ui.Tab");
            System.Windows.Automation.AutomationProperties.SetName(tab, label + " 보기");
            tab.Checked += async (_, _) => { if (!switchingSpan) await ChangeSpanAsync(value); };
            spanTabs[(int)value] = tab; group.Children.Add(tab); navigation.Add(tab);
        }
        row.Children.Add(tabs);
        return row;
    }

    private async Task ChangeSpanAsync(Span value)
    {
        if (loading || value == span) { switchingSpan = true; spanTabs[(int)span].IsChecked = true; switchingSpan = false; return; }
        // Two weeks start on the Sunday of the week holding today (or of the shown period's first day when today is elsewhere).
        DateOnly focus = Today >= anchor && Today <= RangeLast() ? Today : anchor;
        span = value;
        anchor = span == Span.Month ? MonthStart(focus) : WeekStart(focus);
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    private async Task MoveAsync(int direction)
    {
        if (loading) return;
        anchor = span == Span.Month ? anchor.AddMonths(direction) : anchor.AddDays(14 * direction);
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    private static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);
    private static DateOnly WeekStart(DateOnly date) => date.AddDays(-(int)date.DayOfWeek);
    private DateOnly RangeLast() => span == Span.Month ? anchor.AddMonths(1).AddDays(-1) : anchor.AddDays(13);
    private int DayCount => RangeLast().DayNumber - anchor.DayNumber + 1;

    private string RangeLabel()
    {
        DateOnly last = RangeLast();
        if (span == Span.Month) return anchor.ToDateTime(TimeOnly.MinValue).ToString("yyyy년 M월", Korean);
        return anchor.Month == last.Month ? $"{anchor.Month}월 {anchor.Day}일–{last.Day}일" : $"{anchor.Month}월 {anchor.Day}일–{last.Month}월 {last.Day}일";
    }

    private void UpdatePeriodLabel() => periodLabel.Text = RangeLabel();

    // ---- Loading ----------------------------------------------------------------------------------------

    private async Task RefreshAsync()
    {
        if (loading) return;
        loading = true;
        foreach (var control in navigation) control.IsEnabled = false;
        try
        {
            var items = await provider.ListAsync();
            periods = GanttTimeline.ForRange(items, anchor, RangeLast());
            Render();
            SetSummary(span == Span.Month ? $"{anchor.Month}월" : RangeLabel(),
                $"일정 {periods.Count(p => p.Item.Type == WorkItemType.Event)} · 할 일 {periods.Count(p => p.Item.Type == WorkItemType.Todo)}");
            if (status.Kind is StatusKind.Error && status.Text == "불러오기 실패") SetStatus(null, null);
        }
        catch
        {
            periods = Array.Empty<GanttPeriod>();
            Render();
            SetStatus(StatusKind.Error, "불러오기 실패", "다시 시도", () => _ = RefreshAsync());
        }
        finally
        {
            loading = false;
            foreach (var control in navigation) control.IsEnabled = true;
        }
    }

    // ---- Rendering --------------------------------------------------------------------------------------

    // Day width: what is left after the 190px title column, split evenly (no horizontal scrolling).
    private double DayWidth()
    {
        double width = scroll.ViewportWidth > 0 ? scroll.ViewportWidth : scroll.ActualWidth;
        return Math.Max(1, (width - LabelWidth) / DayCount);
    }

    private void Render()
    {
        renderedDayWidth = DayWidth();
        RenderGrid();
        RenderRows();
    }

    private string? HolidayName(DateOnly date) => showHolidays ? KoreanHolidayCalendar.GetName(date) : null;

    // Header (24px, Galmuri Mono 11; Sunday/holiday danger, today accent), weekend shading, today line.
    private void RenderGrid()
    {
        double dw = renderedDayWidth;
        shading.Children.Clear(); header.Children.Clear(); todayMark.Children.Clear();
        // Narrow days (a month at the 720px minimum): only odd day numbers, the columns stay one day each.
        bool thin = dw < 16;
        for (int i = 0; i < DayCount; i++)
        {
            DateOnly date = anchor.AddDays(i);
            double left = LabelWidth + i * dw;
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                var weekend = new Rectangle { Width = dw };
                weekend.SetResourceReference(Shape.FillProperty, "Theme.hover");
                weekend.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(ActualHeight)) { Source = shading });
                Canvas.SetLeft(weekend, left); shading.Children.Add(weekend);
            }
            if (thin && date.Day % 2 == 0) continue;
            var label = new TextBlock { Text = date.Day.ToString(CultureInfo.InvariantCulture), Width = Math.Max(dw, 16), FontFamily = AppTheme.PixelMonoFont, FontSize = 11,
                Tag = "ThemeTitle", TextAlignment = TextAlignment.Center, Height = 24, Padding = new Thickness(0, 6, 0, 0) };
            label.SetResourceReference(TextBlock.ForegroundProperty, date == Today ? "Theme.accent-text"
                : date.DayOfWeek == DayOfWeek.Sunday || HolidayName(date) is not null ? "Theme.danger" : "Theme.muted");
            if (HolidayName(date) is string holiday) label.ToolTip = holiday;
            Canvas.SetLeft(label, left - (label.Width - dw) / 2); header.Children.Add(label);
        }
        int todayIndex = Today.DayNumber - anchor.DayNumber;
        if (todayIndex < 0 || todayIndex >= DayCount) return;
        double x = LabelWidth + (todayIndex + 0.5) * dw;
        var line = new Rectangle { Width = 1 };
        line.SetResourceReference(Shape.FillProperty, "Theme.accent-2");
        line.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(ActualHeight)) { Source = todayMark, Converter = new OffsetConverter(-20) });
        Canvas.SetLeft(line, Math.Round(x)); Canvas.SetTop(line, 20); todayMark.Children.Add(line);
        var mark = new TextBlock { Text = "오늘", FontFamily = AppTheme.PixelMonoFont, FontSize = 11, Tag = "ThemeTitle", Width = 30, TextAlignment = TextAlignment.Center, Padding = new Thickness(2, 0, 2, 0) };
        mark.SetResourceReference(TextBlock.ForegroundProperty, "Theme.accent-2");
        mark.SetResourceReference(TextBlock.BackgroundProperty, "Theme.solid");
        Canvas.SetLeft(mark, x - 15); Canvas.SetTop(mark, 2); todayMark.Children.Add(mark);
    }

    private void RenderRows()
    {
        rows.Children.Clear();
        if (periods.Count == 0)
        {
            rows.Children.Add(new EmptyState { Icon = "chart-gantt", Title = "이 기간 일정·할 일 없음", Text = "캘린더나 할 일에서 날짜를 정하면 여기에 막대로 표시", Margin = new Thickness(LabelWidth, 0, 0, 0) });
            return;
        }
        foreach (var period in periods) rows.Children.Add(Row(period));
    }

    // One 32px row (2px apart): icon 14 + title in the 190px column, then the bar on the day grid.
    private FrameworkElement Row(GanttPeriod period)
    {
        var item = period.Item;
        bool selected = item.Id == selectedId;
        bool todo = item.Type == WorkItemType.Todo;
        var row = new Border { Height = RowHeight, Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, Focusable = true, SnapsToDevicePixels = true };
        if (selected) { row.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); row.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else { row.Background = Brushes.Transparent; row.BorderBrush = Brushes.Transparent; }
        var hover = new Border { CornerRadius = new CornerRadius(5), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var grid = new Grid();
        grid.Children.Add(hover);

        var label = new StackPanel { Orientation = Orientation.Horizontal, Width = LabelWidth - 10, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new LucideIcon { Kind = todo ? "list-todo" : "calendar", Size = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        bool done = todo && item.Status == WorkItemStatus.Done;
        var title = new TextBlock { Text = item.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Width = LabelWidth - 40 };
        title.SetResourceReference(TextBlock.ForegroundProperty, done ? "Theme.muted" : "Theme.ink");
        if (done) title.TextDecorations = TextDecorations.Strikethrough;
        label.Children.Add(icon); label.Children.Add(title);
        grid.Children.Add(label);

        var track = new Canvas { Margin = new Thickness(LabelWidth - 1, 0, 0, 0), ClipToBounds = false };
        track.Children.Add(Bar(period));
        grid.Children.Add(track);
        row.Child = grid;
        string range = period.Start == period.End ? $"{period.Start:yyyy-MM-dd}" : $"{period.Start:yyyy-MM-dd} ~ {period.End:yyyy-MM-dd}";
        row.ToolTip = $"{item.Title}\n{range}";
        System.Windows.Automation.AutomationProperties.SetName(row, $"{(todo ? "할 일" : "일정")} {item.Title} {range}");

        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; return; }
            hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(false);
        row.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await OpenAsync(period); };
        row.KeyDown += async (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await OpenAsync(period); } };
        return row;
    }

    // Bars: 14px, corner 4, vertically centred. Event = accent fill (slightly see-through) + accent 1.5px border;
    // to-do = no fill + accent-2 1.5px border. A deadline-only to-do is a 12px hollow square on its day; a one-day
    // event is a 14px square. A bar running past the shown period has square corners on that side.
    private FrameworkElement Bar(GanttPeriod period)
    {
        double dw = renderedDayWidth;
        bool todo = period.Item.Type == WorkItemType.Todo;
        int first = Math.Max(0, period.Start.DayNumber - anchor.DayNumber);
        int last = Math.Min(DayCount - 1, period.End.DayNumber - anchor.DayNumber);
        bool cutStart = period.Start < anchor, cutEnd = period.End > RangeLast();
        double size, left, width;
        if (period.DeadlineOnly) { size = 12; width = 12; left = first * dw + (dw - 12) / 2; }
        else if (first == last && !cutStart && !cutEnd) { size = 14; width = 14; left = first * dw + (dw - 14) / 2; }
        else { size = 14; left = first * dw + (cutStart ? 0 : 2); width = Math.Max(4, (last - first + 1) * dw - (cutStart ? 0 : 2) - (cutEnd ? 0 : 2)); }
        double radius = period.DeadlineOnly ? 3 : 4;
        var corners = new CornerRadius(cutStart ? 0 : radius, cutEnd ? 0 : radius, cutEnd ? 0 : radius, cutStart ? 0 : radius);
        var outline = new Border { Width = width, Height = size, CornerRadius = corners, BorderThickness = new Thickness(1.5), SnapsToDevicePixels = true };
        outline.SetResourceReference(Border.BorderBrushProperty, todo ? "Theme.accent-2" : "Theme.accent");
        var shape = new Grid { Width = width, Height = size };
        if (!todo)
        {
            var fill = new Border { CornerRadius = corners, Opacity = 0.85 };
            fill.SetResourceReference(Border.BackgroundProperty, "Theme.accent");
            shape.Children.Add(fill);
        }
        shape.Children.Add(outline);
        Canvas.SetLeft(shape, Math.Round(left));
        Canvas.SetTop(shape, Math.Round((RowHeight - 2 - size) / 2));
        return shape;
    }

    private sealed class OffsetConverter(double offset) : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Math.Max(0, (double)value + offset);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
