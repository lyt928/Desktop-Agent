using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent.Features.Calendar;

internal sealed class GanttWindow : Appearance.ProductWindow
{
    private const int DayWidth = 29;
    private const int LabelWidth = 235;
    private static GanttWindow? current;
    private readonly IWorkItemProvider provider;
    private readonly TextBlock monthLabel = new() { FontSize = 18, FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly StackPanel rows = new();
    private readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private DateOnly month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private bool loading;

    private GanttWindow()
    {
        provider = ((App)Application.Current).WorkItems;
        Title = "간트 차트";
        Width = 1060; Height = 610; MinWidth = 600; MinHeight = 390;
        ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;

        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "간트 차트", FontSize = 23, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 5) });
        header.Children.Add(new TextBlock { Text = "캘린더와 같은 일정·할 일을 보여줍니다. 막대를 누르면 해당 날짜의 캘린더가 열려요.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var controls = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        header.Children.Add(controls);
        AddButton(controls, "‹ 이전 달", async () => { month = month.AddMonths(-1); await RefreshAsync(); });
        controls.Children.Add(monthLabel);
        AddButton(controls, "다음 달 ›", async () => { month = month.AddMonths(1); await RefreshAsync(); });
        AddButton(controls, "이번 달", async () =>
        { month = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1); await RefreshAsync(); });

        DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows };
        root.Children.Add(scroll);
        Loaded += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => { if (IsLoaded && !loading) await RefreshAsync(); };
        Closed += (_, _) => { if (ReferenceEquals(current, this)) current = null; };
    }

    internal static void Open()
    {
        if (current is null) { current = new GanttWindow(); current.Show(); }
        else
        {
            if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
            current.Show(); current.Activate();
        }
    }

    private static void AddButton(Panel panel, string label, Func<Task> action)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 5, 0) };
        button.Click += async (_, _) => await action();
        panel.Children.Add(button);
    }

    private async Task RefreshAsync()
    {
        if (loading) return;
        loading = true;
        monthLabel.Text = $"{month.Year}년 {month.Month}월";
        try
        {
            var items = await provider.ListAsync();
            Render(GanttTimeline.ForMonth(items, month.Year, month.Month));
        }
        catch
        {
            rows.Children.Clear();
            status.Text = "일정을 불러오지 못했어요. 창을 다시 열어 주세요.";
        }
        finally { loading = false; }
    }

    private void Render(IReadOnlyList<GanttPeriod> periods)
    {
        rows.Children.Clear();
        int days = DateTime.DaysInMonth(month.Year, month.Month);
        rows.Children.Add(MakeHeader(days));
        foreach (var period in periods) rows.Children.Add(MakeRow(period, days));
        status.Text = periods.Count == 0 ? "이 달에 날짜가 있는 일정과 할 일이 없어요." :
            $"{periods.Count}개 항목 · 기간은 막대, 마감일만 있는 할 일은 ◆로 표시";
    }

    private FrameworkElement MakeHeader(int days)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = "일정 / 할 일", Width = LabelWidth,
            FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        for (int day = 1; day <= days; day++)
        {
            var date = new DateOnly(month.Year, month.Month, day);
            line.Children.Add(new Border { Width = DayWidth, Height = 34,
                Background = date.DayOfWeek == DayOfWeek.Sunday ? Appearance.AppTheme.Brush("selected") : Brushes.Transparent,
                Child = new TextBlock { Text = day.ToString(), TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center } });
        }
        return line;
    }

    private FrameworkElement MakeRow(GanttPeriod period, int days)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var title = new TextBlock { Text = (period.Item.Type == WorkItemType.Todo ? "☑ " : "◷ ") + period.Item.Title,
            Width = LabelWidth - 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = period.Item.Title };
        line.Children.Add(title);
        var track = new Canvas { Width = days * DayWidth, Height = 35 };
        for (int day = 1; day <= days; day++)
        {
            var date = new DateOnly(month.Year, month.Month, day);
            var cell = new Border { Width = DayWidth, Height = 35,
                BorderBrush = Appearance.AppTheme.Brush("edge"), BorderThickness = new Thickness(0, 0, 1, 1),
                Background = date.DayOfWeek == DayOfWeek.Sunday ? Appearance.AppTheme.Brush("selected") : Brushes.Transparent };
            Canvas.SetLeft(cell, (day - 1) * DayWidth); track.Children.Add(cell);
        }
        int first = Math.Max(1, period.Start.Year == month.Year && period.Start.Month == month.Month ? period.Start.Day : 1);
        int last = Math.Min(days, period.End.Year == month.Year && period.End.Month == month.Month ? period.End.Day : days);
        var bar = new Button { Content = period.DeadlineOnly ? "◆" : string.Empty,
            Height = 22, Width = period.DeadlineOnly ? DayWidth - 4 : (last - first + 1) * DayWidth - 4,
            Background = period.Item.Type == WorkItemType.Todo ? Appearance.AppTheme.Brush("accent") :
                Appearance.AppTheme.Brush("selected"),
            ToolTip = $"{period.Item.Title}\n{period.Start:yyyy-MM-dd} ~ {period.End:yyyy-MM-dd}\n캘린더에서 보기",
            Padding = new Thickness(0), BorderThickness = new Thickness(0) };
        bar.Click += async (_, _) => await OpenCalendarAsync(period);
        Canvas.SetLeft(bar, (first - 1) * DayWidth + 2); Canvas.SetTop(bar, 6);
        track.Children.Add(bar);
        line.Children.Add(track);
        return line;
    }

    private static async Task OpenCalendarAsync(GanttPeriod period)
    {
        FeatureCatalog.Groups.SelectMany(group => group.Entries).First(entry => entry.Id == "Calendar").Open?.Invoke();
        if (Application.Current.Windows.OfType<CalendarWindow>().FirstOrDefault() is { } calendar)
            await calendar.NavigateToAsync(period.DeadlineOnly ? period.End : period.Start);
    }
}
