using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Calendar;

public sealed class CalendarWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly IWorkItemProvider provider;
    private readonly DateOnly today = DateOnly.FromDateTime(DateTime.Today);
    private readonly StackPanel eventsPanel = new();
    private readonly TextBlock periodLabel = new() { FontSize = 16, FontWeight = FontWeights.Bold };
    private readonly TextBlock statusLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button dayButton;
    private readonly Button weekButton;
    private readonly Button monthButton;
    private readonly Button previousButton;
    private readonly Button nextButton;
    private readonly Button todayButton;
    private readonly Button addButton;
    private readonly Button retryButton;
    private readonly CheckBox holidayToggle = new() { Content = "한국 공휴일", IsChecked = true,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 5) };
    private readonly CalendarSettingsStore settings = new();
    private DateOnly visibleDate;
    private bool weekMode;
    private bool monthMode;
    private bool busy;
    private bool editingDialog;
    private DateOnly? pendingNavigation;
    private IReadOnlyList<WorkItem> visibleItems = Array.Empty<WorkItem>();

    public CalendarWindow(IWorkItemProvider provider, CharacterWindow character)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        ArgumentNullException.ThrowIfNull(character);
        visibleDate = today;
        NameScope.SetNameScope(this, new NameScope());
        Title = "캘린더";
        Width = 820;
        Height = 660;
        MinWidth = 620;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        Background = DesktopAgent.Appearance.ThemeControls.Surface;
        Foreground = DesktopAgent.Appearance.ThemeControls.Foreground;
        FontFamily = DesktopAgent.Appearance.AppTheme.Font;

        var root = new DockPanel { Margin = new Thickness(18) };
        Content = new Border
        {
            Background = DesktopAgent.Appearance.ThemeControls.Surface,
            BorderBrush = Appearance.AppTheme.Brush("edge"),
            BorderThickness = new Thickness(2),
            Child = root
        };

        var header = new StackPanel { Margin = new Thickness(14, 12, 14, 8) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(titleRow);
        addButton = MakeButton("+ 일정 추가", 132, 42, AddEventAsync, selected: true);
        DockPanel.SetDock(addButton, Dock.Right);
        titleRow.Children.Add(addButton);
        titleRow.Children.Add(new TextBlock
        {
            Text = "캘린더",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var controls = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(controls);
        dayButton = MakeButton("일", 56, 38, () => ChangeModeAsync(false, false));
        dayButton.ToolTip = "일 보기";
        weekButton = MakeButton("주", 56, 38, () => ChangeModeAsync(true, false));
        weekButton.ToolTip = "주 보기";
        monthButton = MakeButton("월", 56, 38, () => ChangeModeAsync(false, true));
        monthButton.ToolTip = "월 보기";
        previousButton = MakeButton("‹", 42, 38, () => MovePeriodAsync(-1));
        nextButton = MakeButton("›", 42, 38, () => MovePeriodAsync(1));
        todayButton = MakeButton("오늘로", 82, 38, GoToTodayAsync);
        periodLabel.Margin = new Thickness(8, 0, 8, 0);
        periodLabel.MinWidth = 180;
        periodLabel.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(dayButton);
        controls.Children.Add(weekButton);
        controls.Children.Add(monthButton);
        controls.Children.Add(previousButton);
        controls.Children.Add(periodLabel);
        controls.Children.Add(nextButton);
        controls.Children.Add(todayButton);
        controls.Children.Add(holidayToggle);
        holidayToggle.Click += async (_, _) =>
        {
            bool enabled = holidayToggle.IsChecked == true;
            try
            {
                await settings.SaveAsync(new CalendarPreferences(enabled));
                RenderItems(GetRangeStart());
                statusLabel.Text = enabled ? "한국 공휴일을 표시합니다." : "한국 공휴일을 숨깁니다.";
            }
            catch
            {
                holidayToggle.IsChecked = !enabled;
                statusLabel.Text = "공휴일 설정을 저장하지 못했어요. 이전 설정을 유지합니다.";
            }
        };

        var footer = new DockPanel { Margin = new Thickness(14, 8, 14, 12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        retryButton = MakeButton("다시 불러오기", 120, 34, RefreshAsync);
        retryButton.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(retryButton, Dock.Right);
        footer.Children.Add(retryButton);
        footer.Children.Add(statusLabel);

        var scroll = new ScrollViewer
        {
            Content = eventsPanel,
            Margin = new Thickness(14, 4, 14, 4),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        root.Children.Add(scroll);

        PersonalOrganizerWindow.Saved += OnTodoSaved;
        Closed += (_, _) => PersonalOrganizerWindow.Saved -= OnTodoSaved;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Escape)
            {
                args.Handled = true;
                Close();
            }
        };
        Loaded += async (_, _) =>
        {
            try { holidayToggle.IsChecked = (await settings.LoadAsync()).ShowKoreanHolidays; }
            catch { statusLabel.Text = "공휴일 설정을 읽지 못해 기본값을 사용합니다."; }
            await RefreshAsync();
        };
        Activated += async (_, _) => { if (IsLoaded && !busy && !editingDialog) await RefreshAsync(); };
        UpdatePeriodLabel();
        UpdateModeButtons();
    }

    public void Open()
    {
        Show();
        Activate();
    }

    internal async Task NavigateToAsync(DateOnly date)
    {
        if (busy)
        {
            pendingNavigation = date;
            Activate();
            return;
        }
        visibleDate = date;
        weekMode = false;
        monthMode = false;
        UpdatePeriodLabel();
        UpdateModeButtons();
        await RefreshAsync();
        Activate();
    }

    private async void OnTodoSaved() => await RefreshAsync();

    private Button MakeButton(string label, int width, int height, Func<Task> action, bool selected = false)
    {
        var button = DesktopAgent.Appearance.ThemeControls.Button(label, width, height, selected);
        button.FontFamily = FontFamily;
        button.Margin = new Thickness(0, 0, 6, 6);
        button.Click += async (_, _) => await action();
        return button;
    }

    private async Task ChangeModeAsync(bool showWeek, bool showMonth)
    {
        if (busy) return;
        weekMode = showWeek;
        monthMode = showMonth;
        UpdatePeriodLabel();
        UpdateModeButtons();
        await RefreshAsync();
    }

    private async Task MovePeriodAsync(int direction)
    {
        if (busy) return;
        visibleDate = monthMode
            ? visibleDate.AddMonths(direction)
            : visibleDate.AddDays(weekMode ? 7 * direction : direction);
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

    private async Task RefreshAsync()
    {
        if (busy) return;
        busy = true;
        SetBusyState();
        try
        {
            await LoadItemsAsync();
            retryButton.Visibility = Visibility.Collapsed;
        }
        catch
        {
            visibleItems = Array.Empty<WorkItem>();
            eventsPanel.Children.Clear();
            eventsPanel.Children.Add(new TextBlock
            {
                Text = "일정을 불러오지 못했습니다. 저장소 상태를 확인한 뒤 다시 시도해 주세요.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 18, 8, 8)
            });
            statusLabel.Text = "불러오기 실패";
            retryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            busy = false;
            SetBusyState();
            if (pendingNavigation is DateOnly target)
            {
                pendingNavigation = null;
                await NavigateToAsync(target);
            }
        }
    }

    private async Task LoadItemsAsync()
    {
        statusLabel.Text = "불러오는 중…";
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
        RenderItems(rangeStart);
        retryButton.Visibility = Visibility.Collapsed;
        int count = visibleItems.Count;
        statusLabel.Text = count == 0 ? "이 기간에 일정과 할 일이 없습니다." : $"일정 {visibleItems.Count(x => x.Type == WorkItemType.Event)}개 · 할 일 {visibleItems.Count(x => x.Type == WorkItemType.Todo)}개";
        if (holidayToggle.IsChecked == true && !KoreanHolidayCalendar.HasYear(visibleDate.Year))
            statusLabel.Text += " · 이 연도의 공휴일 자료는 아직 없습니다.";
    }

    private void RenderItems(DateOnly rangeStart)
    {
        eventsPanel.Children.Clear();
        if (monthMode)
        {
            RenderMonthGrid(rangeStart);
            eventsPanel.Children.Add(CreateDaySection(visibleDate,
                visibleItems.Where(item => OccursOnDate(item, visibleDate)).ToArray()));
            return;
        }

        int dayCount = weekMode ? 7 : 1;
        for (int offset = 0; offset < dayCount; offset++)
        {
            DateOnly date = rangeStart.AddDays(offset);
            var dayItems = visibleItems
                .Where(item => OccursOnDate(item, date))
                .ToArray();
            eventsPanel.Children.Add(CreateDaySection(date, dayItems));
        }
    }

    private void RenderMonthGrid(DateOnly rangeStart)
    {
        string[] weekdays = ["일", "월", "화", "수", "목", "금", "토"];
        var heading = new UniformGrid { Columns = 7, Margin = new Thickness(0, 6, 0, 2) };
        foreach (string weekday in weekdays)
        {
            heading.Children.Add(new TextBlock
            {
                Text = weekday,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(2, 4, 2, 4)
            });
        }
        eventsPanel.Children.Add(heading);

        var rangeItems = visibleItems.Where(HasTodoSpan).ToDictionary(item => item.Id);
        CampusRange[] ranges = rangeItems.Values.Select(item => new CampusRange(item.Id,
            CalendarTodoBridge.StartDate(item)!.Value, GetTodoDueDate(item)!.Value)).ToArray();
        var colors = CampusRangeLayout.AssignColors(ranges);
        int dayCount = GetMonthGridDayCount();
        for (int week = 0; week < dayCount / 7; week++)
        {
            DateOnly weekStart = rangeStart.AddDays(week * 7);
            var bars = CampusRangeLayout.PlaceWeek(weekStart, ranges, colors);
            int laneCount = bars.Count == 0 ? 0 : bars.Max(bar => bar.Lane) + 1;
            int rowHeight = Math.Max(90, 64 + laneCount * 18);
            var row = new Grid { Height = rowHeight, Margin = new Thickness(0, 0, 0, 3) };
            for (int column = 0; column < 7; column++) row.ColumnDefinitions.Add(new ColumnDefinition());
            for (int column = 0; column < 7; column++)
            {
                DateOnly date = weekStart.AddDays(column);
                WorkItem[] dayItems = visibleItems.Where(item => OccursOnDate(item, date)).ToArray();
                var button = DesktopAgent.Appearance.ThemeControls.Button(string.Empty, 80, rowHeight - 4, date == visibleDate);
                button.FontFamily = FontFamily;
                button.Width = double.NaN;
                button.Height = rowHeight - 4;
                button.Margin = new Thickness(2);
                button.Padding = new Thickness(2, 6, 2, 2);
                button.VerticalContentAlignment = VerticalAlignment.Top;
                string? holiday = holidayToggle.IsChecked == true ? KoreanHolidayCalendar.GetName(date) : null;
                string tooltip = dayItems.Length == 0
                    ? date.ToDateTime(TimeOnly.MinValue).ToString("yyyy년 M월 d일 dddd", CultureInfo.GetCultureInfo("ko-KR"))
                    : $"{date:yyyy년 M월 d일} · 일정/할 일 {dayItems.Length}개";
                button.ToolTip = holiday is null ? tooltip : tooltip + " · " + holiday;
                if (date.Year != visibleDate.Year || date.Month != visibleDate.Month) button.Opacity = 0.48;
                var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                cell.Children.Add(new TextBlock
                {
                    Text = date.Day.ToString(CultureInfo.InvariantCulture),
                    FontSize = 14, TextAlignment = TextAlignment.Center,
                    Foreground = holiday is not null || date.DayOfWeek == DayOfWeek.Sunday ? Brushes.IndianRed : Foreground
                });
                if (holiday is not null) cell.Children.Add(new TextBlock
                {
                    Text = holiday, FontSize = 9, Foreground = Brushes.IndianRed,
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 87
                });
                int points = dayItems.Count(item => !HasTodoSpan(item));
                cell.Children.Add(new TextBlock
                {
                    Text = points == 0 ? " " : $"● {points}", FontSize = 10,
                    FontWeight = FontWeights.Bold, Foreground = DesktopAgent.Appearance.ThemeControls.Accent,
                    TextAlignment = TextAlignment.Center
                });
                button.Content = cell;
                button.Click += async (_, _) => await SelectMonthDateAsync(date);
                Grid.SetColumn(button, column);
                row.Children.Add(button);
            }
            foreach (var placement in bars)
            {
                WorkItem item = rangeItems[placement.Id];
                var bar = new Border { Background = CampusBarColor(placement.ColorIndex), CornerRadius = new CornerRadius(5),
                    Height = 15, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(3, rowHeight - 22 - placement.Lane * 18, 3, 0),
                    IsHitTestVisible = false, ToolTip = item.Title };
                bar.Child = new TextBlock { Text = item.Title, Foreground = Brushes.White, FontSize = 10,
                    FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(4, 0, 4, 0) };
                Grid.SetColumn(bar, placement.FirstColumn);
                Grid.SetColumnSpan(bar, placement.LastColumn - placement.FirstColumn + 1);
                row.Children.Add(bar);
            }
            eventsPanel.Children.Add(row);
        }
    }

    private static DateOnly? GetTodoDueDate(WorkItem item) => item.DueDate ??
        (item.DueAt is DateTimeOffset due ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(due, TimeZoneInfo.Local).DateTime) : null);

    private static bool HasTodoSpan(WorkItem item) => item.Type == WorkItemType.Todo &&
        CalendarTodoBridge.StartDate(item) is DateOnly start && GetTodoDueDate(item) is DateOnly end && start < end;

    private static Brush CampusBarColor(int index)
    {
        Color[] palette = [Color.FromRgb(45, 139, 166), Color.FromRgb(179, 89, 139),
            Color.FromRgb(118, 92, 186), Color.FromRgb(58, 148, 103),
            Color.FromRgb(196, 103, 76), Color.FromRgb(78, 113, 190),
            Color.FromRgb(160, 122, 51), Color.FromRgb(74, 146, 137)];
        if (index < palette.Length) return new SolidColorBrush(palette[index]);
        double hue = (index * 137.508) % 360 / 60;
        double chroma = 0.52;
        double secondary = chroma * (1 - Math.Abs(hue % 2 - 1));
        double baseValue = 0.20;
        (double red, double green, double blue) = (int)hue switch
        {
            0 => (chroma, secondary, 0d), 1 => (secondary, chroma, 0d),
            2 => (0d, chroma, secondary), 3 => (0d, secondary, chroma),
            4 => (secondary, 0d, chroma), _ => (chroma, 0d, secondary)
        };
        return new SolidColorBrush(Color.FromRgb((byte)((red + baseValue) * 255),
            (byte)((green + baseValue) * 255), (byte)((blue + baseValue) * 255)));
    }

    private async Task SelectMonthDateAsync(DateOnly date)
    {
        if (busy) return;
        visibleDate = date;
        UpdatePeriodLabel();
        await RefreshAsync();
    }

    private FrameworkElement CreateDaySection(DateOnly date, IReadOnlyList<WorkItem> items)
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        section.Children.Add(new TextBlock
        {
            Text = date.ToDateTime(TimeOnly.MinValue).ToString("M월 d일 dddd", CultureInfo.GetCultureInfo("ko-KR")) +
                (holidayToggle.IsChecked == true && KoreanHolidayCalendar.GetName(date) is string holiday ? " · " + holiday : ""),
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 4, 2, 6)
        });

        if (items.Count == 0)
        {
            section.Children.Add(new TextBlock
            {
                Text = "일정과 할 일 없음",
                FontSize = 13,
                Opacity = 0.7,
                Margin = new Thickness(4, 0, 4, 4)
            });
            return section;
        }

        foreach (WorkItem item in items)
            section.Children.Add(CreateEventCard(item));
        return section;
    }

    private FrameworkElement CreateEventCard(WorkItem item)
    {
        var card = new Border
        {
            Background = DesktopAgent.Appearance.ThemeControls.Surface,
            BorderBrush = Appearance.AppTheme.Brush("edge"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 7)
        };
        var row = new DockPanel();
        card.Child = row;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        actions.Children.Add(MakeButton("편집", 72, 34, () => EditEventAsync(item)));
        actions.Children.Add(MakeButton("삭제", 72, 34, () => DeleteEventAsync(item)));
        actions.Children.Add(item.Type == WorkItemType.Todo
            ? MakeButton("할 일 보기", 100, 34, () => { PersonalOrganizerWindow.OpenTodos(); return Task.CompletedTask; })
            : MakeButton("할 일로 옮기기", 130, 34, () => MoveEventToTodoAsync(item)));

        var details = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        row.Children.Add(details);
        details.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        });
        string metadata = item.Type == WorkItemType.Todo ? "할 일 · " + GetTimeLabel(item) : GetTimeLabel(item);
        if (item.Type == WorkItemType.Todo && item.Status == WorkItemStatus.Done) metadata += " · 완료";
        if (!string.IsNullOrWhiteSpace(item.Location)) metadata += "  ·  " + item.Location;
        if (item.Type == WorkItemType.Event && item.Status == WorkItemStatus.Pending) metadata += "  ·  확인 전";
        if (!string.IsNullOrWhiteSpace(item.RecurrenceRule))
        {
            var start = item.StartAt ?? DateTimeOffset.UtcNow;
            bool supported = DesktopAgent.Common.Notifications.NotificationRecurrence.TryExpand(item, start, start, out _, out var reason);
            metadata += "  ·  반복 규칙 보존" + (supported ? " · 회차별 알림 지원" : " · 반복 알림 미지원: " + reason);
        }
        details.Children.Add(new TextBlock
        {
            Text = metadata,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0)
        });
        return card;
    }

    private string GetTimeLabel(WorkItem item)
    {
        if (item.Type == WorkItemType.Todo)
        {
            if (CalendarTodoBridge.StartTime(item) is string startTime && item.DueAt is DateTimeOffset dueAt)
                return $"{startTime}–{TimeZoneInfo.ConvertTime(dueAt, TimeZoneInfo.Local):HH:mm}";
            return item.DueAt is DateTimeOffset due
                ? TimeZoneInfo.ConvertTime(due, TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture)
                : "시간 미정";
        }
        if (item.AllDay && item.StartDate is not null && item.EndDateExclusive is not null)
        {
            DateOnly finalDate = item.EndDateExclusive.Value.AddDays(-1);
            return finalDate == item.StartDate.Value
                ? "종일"
                : $"종일 · {item.StartDate.Value.ToString("M/d", CultureInfo.InvariantCulture)}–{finalDate.ToString("M/d", CultureInfo.InvariantCulture)}";
        }

        if (item.StartAt is null) return "시각 미정";
        DateTimeOffset start = TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local);
        if (item.EndAt is null) return start.ToString("HH:mm", CultureInfo.InvariantCulture);
        DateTimeOffset end = TimeZoneInfo.ConvertTime(item.EndAt.Value, TimeZoneInfo.Local);
        return start.Date == end.Date
            ? $"{start:HH:mm}–{end:HH:mm}"
            : $"{start:HH:mm}–{end:M/d HH:mm}";
    }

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

    private async Task AddEventAsync()
    {
        await SaveEventAsync(null);
    }

    private async Task EditEventAsync(WorkItem item)
    {
        if (item.Type == WorkItemType.Todo)
        {
            await EditTodoAsync(item);
            return;
        }
        await SaveEventAsync(item);
    }

    private async Task EditTodoAsync(WorkItem item)
    {
        if (busy) return;
        var editor = new CalendarTodoEditorWindow(item) { Owner = this };
        bool accepted;
        editingDialog = true;
        try { accepted = editor.ShowDialog() == true; }
        finally { editingDialog = false; }
        if (!accepted || editor.Result is null) return;
        await ApplyTodoChangeAsync(item, _ => provider.UpdateAsync(editor.Result), "할 일을 수정했습니다.");
    }

    private async Task ApplyTodoChangeAsync(WorkItem original, Func<WorkItem, Task<bool>> change, string success)
    {
        busy = true;
        SetBusyState();
        bool persisted = false;
        try
        {
            bool stale = false;
            persisted = await PersonalOrganizerWindow.ApplyCalendarChangeAsync(async () =>
            {
                var current = await provider.GetAsync(original.Id);
                if (current is null || current.Type != original.Type || current.UpdatedAt != original.UpdatedAt)
                { stale = true; return false; }
                return await change(current);
            });
            await LoadItemsAsync();
            statusLabel.Text = persisted ? success : stale
                ? "다른 창에서 항목이 바뀌었어요. 새 목록을 확인한 뒤 다시 시도해 주세요."
                : "항목을 저장하지 못했어요. 목록을 새로 불러왔습니다.";
        }
        catch
        {
            statusLabel.Text = persisted
                ? "변경은 완료됐지만 목록을 새로 불러오지 못했어요. 다시 불러와 주세요."
                : "변경하지 못했어요. 할 일 창의 저장 상태와 저장소를 확인해 주세요.";
            retryButton.Visibility = Visibility.Visible;
        }
        finally { busy = false; SetBusyState(); }
    }

    private async Task MoveEventToTodoAsync(WorkItem item)
    {
        if (busy || item.Type != WorkItemType.Event) return;
        var answer = DesktopAgent.Appearance.ProductDialog.Show(this,
            $"‘{item.Title}’ 일정을 할 일로 옮길까요?\n같은 항목이 캘린더에도 계속 표시됩니다.",
            "할 일로 옮기기", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await ApplyTodoChangeAsync(item, current => provider.UpdateAsync(CalendarTodoBridge.ConvertEvent(current)),
            "할 일로 옮겼습니다. 캘린더에도 계속 표시됩니다.");
    }

    private async Task SaveEventAsync(WorkItem? existing)
    {
        if (busy) return;
        var editor = new CalendarEventEditorWindow(existing, visibleDate) { Owner = this };
        bool accepted;
        editingDialog = true;
        try { accepted = editor.ShowDialog() == true; }
        finally { editingDialog = false; }
        if (!accepted || editor.Result is null) return;

        busy = true;
        SetBusyState();
        bool persisted = false;
        try
        {
            if (existing is null)
                await provider.CreateAsync(editor.Result);
            else if (!await provider.UpdateAsync(editor.Result))
            {
                await LoadItemsAsync();
                statusLabel.Text = "일정이 변경되어 저장하지 못했습니다. 목록을 새로 불러왔습니다.";
                return;
            }

            persisted = true;
            await LoadItemsAsync();
            statusLabel.Text = existing is null ? "일정을 저장했습니다." : "일정을 수정했습니다.";
        }
        catch
        {
            statusLabel.Text = persisted
                ? "저장은 완료됐지만 목록을 새로 불러오지 못했습니다. 다시 불러와 주세요."
                : "저장하지 못했습니다. 입력을 확인한 뒤 다시 시도해 주세요.";
            retryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            busy = false;
            SetBusyState();
        }
    }

    private async Task DeleteEventAsync(WorkItem item)
    {
        if (busy) return;
        bool todo = item.Type == WorkItemType.Todo;
        MessageBoxResult answer = DesktopAgent.Appearance.ProductDialog.Show(this,
            todo ? $"‘{item.Title}’ 할 일을 휴지통으로 옮길까요?\n캘린더에서도 사라지며 할 일 휴지통에서 복원할 수 있습니다."
                : $"‘{item.Title}’ 일정을 완전히 삭제할까요?\n삭제한 일정은 복구할 수 없습니다.",
            "일정 삭제 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        if (todo)
        {
            await ApplyTodoChangeAsync(item, current => PersonalOrganizerWindow.MoveToTrashFromCalendarAsync(current.Id),
                "할 일을 휴지통으로 옮겼습니다.");
            return;
        }

        busy = true;
        SetBusyState();
        bool deleted = false;
        try
        {
            if (!await provider.DeleteAsync(item.Id))
            {
                await LoadItemsAsync();
                statusLabel.Text = "일정이 이미 삭제되었거나 변경되어 목록을 새로 불러왔습니다.";
                return;
            }

            deleted = true;
            await LoadItemsAsync();
            statusLabel.Text = "일정을 삭제했습니다.";
        }
        catch
        {
            statusLabel.Text = deleted
                ? "삭제는 완료됐지만 목록을 새로 불러오지 못했습니다. 다시 불러와 주세요."
                : "삭제하지 못했습니다. 저장소 상태를 확인한 뒤 다시 시도해 주세요.";
            retryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            busy = false;
            SetBusyState();
        }
    }

    private DateOnly GetRangeStart()
    {
        if (monthMode)
        {
            var monthStart = new DateOnly(visibleDate.Year, visibleDate.Month, 1);
            return monthStart.AddDays(-(int)monthStart.DayOfWeek);
        }
        if (!weekMode) return visibleDate;
        return visibleDate.AddDays(-(int)visibleDate.DayOfWeek);
    }

    private DateOnly GetRangeEndExclusive() => GetRangeStart().AddDays(monthMode
        ? GetMonthGridDayCount()
        : weekMode ? 7 : 1);

    private int GetMonthGridDayCount()
    {
        var monthStart = new DateOnly(visibleDate.Year, visibleDate.Month, 1);
        int daysSinceSunday = (int)monthStart.DayOfWeek;
        int daysInMonth = DateTime.DaysInMonth(visibleDate.Year, visibleDate.Month);
        return (daysSinceSunday + daysInMonth + 6) / 7 * 7;
    }

    private void UpdatePeriodLabel()
    {
        DateOnly start = GetRangeStart();
        if (monthMode)
        {
            periodLabel.Text = visibleDate.ToDateTime(TimeOnly.MinValue)
                .ToString("yyyy년 M월", CultureInfo.GetCultureInfo("ko-KR"));
            return;
        }
        if (!weekMode)
        {
            periodLabel.Text = visibleDate.ToDateTime(TimeOnly.MinValue)
                .ToString("yyyy년 M월 d일 (ddd)", CultureInfo.GetCultureInfo("ko-KR"));
            return;
        }

        DateOnly last = GetRangeEndExclusive().AddDays(-1);
        periodLabel.Text = $"{start:M/d} – {last:M/d}";
    }

    private void UpdateModeButtons()
    {
        DesktopAgent.Appearance.ThemeControls.SetSelected(dayButton, !weekMode && !monthMode);
        DesktopAgent.Appearance.ThemeControls.SetSelected(weekButton, weekMode && !monthMode);
        DesktopAgent.Appearance.ThemeControls.SetSelected(monthButton, monthMode);
    }

    private void SetBusyState()
    {
        addButton.IsEnabled = !busy;
        dayButton.IsEnabled = !busy;
        weekButton.IsEnabled = !busy;
        monthButton.IsEnabled = !busy;
        previousButton.IsEnabled = !busy;
        nextButton.IsEnabled = !busy;
        todayButton.IsEnabled = !busy;
        eventsPanel.IsEnabled = !busy;
        retryButton.IsEnabled = !busy;
    }
}
