using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed partial class ResourceMonitorWindow
{
    private readonly TextBlock headline = Label("상태를 확인하고 있어요", 21, "ink", true);
    private readonly TextBlock updated = Label("첫 측정을 기다리는 중", 12);
    private readonly TextBlock ramCaption = Label("현재 사용할 수 있는 RAM", 12);
    private readonly TextBlock forecastCaption = Label("5분 뒤 사용 가능한 RAM", 12);
    private readonly TextBlock cpuForecastCaption = Label("CPU 예측 준비 중", 12, "accent-text", true);
    private readonly ProgressBar cpuGauge = Gauge();
    private readonly ProgressBar ramGauge = Gauge();
    private readonly Border stateBadge = new();
    private readonly Border adviceCard = Card();
    private readonly List<(Grid Grid, Border[] Cards, double Breakpoint)> adaptiveGrids = new();
    private long totalRamBytes;

    private void BuildDashboard()
    {
        var root = new DockPanel { Margin = new Thickness(22, 0, 22, 18), LastChildFill = true };
        Content = root;

        var top = new Grid { Margin = new Thickness(2, 4, 2, 16) };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var intro = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        intro.Children.Add(Label("내 PC의 작업 여유를 한눈에", 23, "ink", true));
        var subtitle = Label("CPU와 RAM 상태를 확인하고, 필요한 조치만 살펴보세요.", 13);
        subtitle.Margin = new Thickness(0, 6, 0, 10);
        intro.Children.Add(subtitle);
        state.FontSize = 12;
        stateBadge.Child = state;
        stateBadge.CornerRadius = new CornerRadius(12);
        stateBadge.Background = AppTheme.Brush("hover");
        stateBadge.Padding = new Thickness(10, 5, 10, 5);
        stateBadge.HorizontalAlignment = HorizontalAlignment.Left;
        intro.Children.Add(stateBadge);
        top.Children.Add(intro);
        toggle.MinWidth = 122;
        toggle.MinHeight = 38;
        toggle.VerticalAlignment = VerticalAlignment.Top;
        toggle.Click += async (_, _) => await ToggleAsync();
        Grid.SetColumn(toggle, 1);
        top.Children.Add(toggle);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var body = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 6, 0)
        };
        root.Children.Add(scroll);

        var summary = new StackPanel();
        summary.Children.Add(Label("현재 상태", 12));
        headline.Margin = new Thickness(0, 5, 0, 6);
        summary.Children.Add(headline);
        summary.Children.Add(updated);
        var summaryCard = Card(); summaryCard.Child = summary;
        body.Children.Add(summaryCard);

        cpuValue.FontSize = current.FontSize = forecast.FontSize = 29;
        cpuValue.FontWeight = current.FontWeight = forecast.FontWeight = FontWeights.SemiBold;
        cpuValue.Foreground = current.Foreground = forecast.Foreground = AppTheme.Brush("accent-text");
        cpuDetail.FontSize = 12;
        var cpuMetric = Metric("CPU 사용률", "M 3,6 L 3,14 L 17,14 L 17,6 Z M 7,2 L 7,6 M 13,2 L 13,6 M 7,14 L 7,18 M 13,14 L 13,18", cpuValue, cpuGauge, cpuDetail);
        cpuForecastCaption.Margin = new Thickness(0, 9, 0, 0);
        ((StackPanel)cpuMetric.Child).Children.Add(cpuForecastCaption);
        var ramMetric = Metric("RAM 여유", "M 2,6 L 18,6 L 18,14 L 2,14 Z M 5,9 L 7,9 M 10,9 L 12,9 M 5,14 L 5,17 M 10,14 L 10,17 M 15,14 L 15,17", current, ramGauge, ramCaption);
        var futureMetric = Metric("5분 뒤 RAM 여유", "M 10,2 A 8,8 0 1 1 3,6 M 2,2 L 2,7 L 7,7 M 10,5 L 10,10 L 14,12", forecast, null, forecastCaption);
        AddAdaptive(body, new[] { cpuMetric, ramMetric, futureMetric }, 690);

        var adviceBody = new StackPanel();
        adviceBody.Children.Add(Label("지금 할 수 있는 조치", 16, "ink", true));
        advice.Margin = new Thickness(0, 9, 0, 14);
        advice.LineHeight = 22;
        adviceBody.Children.Add(advice);
        var taskManager = new Button { Content = "작업 관리자 열기", Padding = new Thickness(12, 7, 12, 7), HorizontalAlignment = HorizontalAlignment.Left };
        taskManager.Click += (_, _) => OpenTaskManager();
        adviceBody.Children.Add(taskManager);
        actionStatus.Margin = new Thickness(0, 7, 0, 0);
        actionStatus.Foreground = AppTheme.Brush("muted");
        adviceBody.Children.Add(actionStatus);
        adviceCard.Child = adviceBody;
        body.Children.Add(adviceCard);

        var listTitle = Label("어떤 프로세스가 많이 쓰고 있나요?", 17, "ink", true);
        listTitle.Margin = new Thickness(2, 8, 0, 10);
        body.Children.Add(listTitle);
        AddAdaptive(body, new[]
        {
            ProcessCard("CPU 사용량", "최근 측정 구간 · PC 전체 기준", cpuProcesses),
            ProcessCard("RAM 사용량", "현재 프로세스 작업 집합", processes)
        }, 690);

        var detailsBody = new StackPanel();
        detail.LineHeight = 21;
        detailsBody.Children.Add(detail);
        detailsBody.Children.Add(Label("CPU는 최근 약 10초 구간을 측정해요. 90% 이상이 30초 지속되면 알리고, 75% 미만으로 60초 회복하면 다음 위험을 다시 알려요.", 12));
        detailsBody.Children.Add(Label("CPU AI는 최근 약 2분 기록으로 앞으로 1분 평균 사용률을 예측해요. 작은 자료로 학습한 초기 모델이며, 예측 90% 이상이 3회 이어지면 사전 안내해요.", 12));
        detailsBody.Children.Add(Label("같은 이름의 프로세스는 합산해요. RAM 작업 집합에는 공유 메모리가 중복될 수 있고, 권한에 따라 일부 프로세스가 빠질 수 있어요.", 12));
        body.Children.Add(Fold("측정 기준과 RAM 예측 상세", detailsBody));

        var footnote = Label("10초마다 갱신 · 기록은 이 PC에 7일 보관\n창을 닫아도 모니터링은 계속되며, 앱 종료 시 멈춰요.", 12);
        footnote.Margin = new Thickness(2, 8, 0, 2);
        body.Children.Add(footnote);
        SizeChanged += (_, _) => ArrangeDashboard();
        Loaded += (_, _) => ArrangeDashboard();
        ArrangeDashboard();
    }

    private static TextBlock Label(string text, double size, string role = "muted", bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = AppTheme.Brush(role), TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 3, 0, 3)
    };

    private static Border Card() => new()
    {
        Background = AppTheme.Brush("field"), BorderBrush = AppTheme.Brush("edge"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
        Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 12)
    };

    private static ProgressBar Gauge() => new()
    {
        Minimum = 0, Maximum = 100, Height = 5, BorderThickness = new Thickness(0),
        Foreground = AppTheme.Brush("accent"), Background = AppTheme.Brush("hover-strong"), Margin = new Thickness(0, 12, 0, 9)
    };

    private static Border Metric(string title, string iconPath, TextBlock value, ProgressBar? gauge, TextBlock caption)
    {
        var body = new StackPanel();
        var titleRow = new DockPanel();
        var icon = ProductWindow.DrawIcon(iconPath); icon.Margin = new Thickness(0, 0, 8, 0); icon.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(icon); titleRow.Children.Add(Label(title, 12)); body.Children.Add(titleRow);
        value.Margin = new Thickness(0, 10, 0, 0); value.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(value);
        if (gauge is not null) body.Children.Add(gauge);
        else caption.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(caption);
        var card = Card(); card.Child = body; return card;
    }

    private static Border ProcessCard(string title, string subtitle, StackPanel rows)
    {
        var body = new StackPanel();
        body.Children.Add(Label(title, 15, "ink", true)); body.Children.Add(Label(subtitle, 12)); body.Children.Add(rows);
        var card = Card(); card.Child = body; return card;
    }

    private static Border Fold(string title, StackPanel body)
    {
        body.Margin = new Thickness(0, 12, 0, 0);
        var card = Card();
        card.Padding = new Thickness(16, 10, 16, 10);
        card.Background = AppTheme.Brush("hover");
        card.Child = new Expander { Header = title, Content = body, IsExpanded = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        return card;
    }

    private void AddAdaptive(Panel parent, Border[] cards, double breakpoint)
    {
        var grid = new Grid();
        foreach (var card in cards) grid.Children.Add(card);
        adaptiveGrids.Add((grid, cards, breakpoint)); parent.Children.Add(grid);
    }

    private void ArrangeDashboard()
    {
        foreach (var (grid, cards, breakpoint) in adaptiveGrids)
        {
            bool narrow = ActualWidth < breakpoint;
            int columns = narrow ? 1 : cards.Length;
            if (grid.ColumnDefinitions.Count == columns && grid.RowDefinitions.Count > 0) continue;
            grid.ColumnDefinitions.Clear(); grid.RowDefinitions.Clear();
            for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < (narrow ? cards.Length : 1); i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < cards.Length; i++)
            {
                Grid.SetRow(cards[i], narrow ? i : 0); Grid.SetColumn(cards[i], narrow ? 0 : i);
                cards[i].Margin = new Thickness(0, 0, !narrow && i < cards.Length - 1 ? 12 : 0, 12);
            }
        }
    }

    private void RenderDashboardState(ResourceMonitorSnapshot snapshot)
    {
        bool predictedCpuRisk = snapshot.CpuPrediction is { Method: CpuForecastMethod.Ai, PredictedMeanPercent: >= 90 };
        bool risk = snapshot.Forecast.Status == MemoryForecastStatus.Risk || snapshot.Cpu.Status == CpuLoadStatus.SustainedHigh || predictedCpuRisk;
        bool ready = snapshot.Forecast.Status == MemoryForecastStatus.Normal && snapshot.Cpu.UsagePercent is not null;
        headline.Text = !snapshot.IsEnabled ? snapshot.Error is null ? "모니터링을 켜고 상태를 확인해 보세요" : "모니터링을 시작하지 못했어요"
            : snapshot.Error is not null ? "측정 상태를 확인해 주세요"
            : risk ? "작업 여유를 확인할 때예요"
            : snapshot.Cpu.Status == CpuLoadStatus.Elevated ? "CPU 부하가 잠시 높아졌어요"
            : ready ? "현재 측정에서 위험이 감지되지 않았어요" : "작업 상태를 살펴보고 있어요";
        headline.Foreground = AppTheme.Brush(risk || snapshot.Error is not null ? "danger" : "ink");
        state.Foreground = AppTheme.Brush(snapshot.Error is not null ? "danger" : snapshot.IsEnabled ? "accent-text" : "muted");
        stateBadge.Background = AppTheme.Brush(snapshot.IsEnabled ? "accent-soft" : "hover");
        ThemeControls.SetSelected(toggle, !snapshot.IsEnabled);
        updated.Text = snapshot.IsEnabled && snapshot.LatestSample is { } latest
            ? "마지막 측정 " + latest.CapturedAtUtc.ToOffset(TimeSpan.FromHours(9)).ToString("HH:mm:ss") + "  ·  10초마다 갱신"
            : "켜두면 창을 닫아도 앱 실행 중 계속 살펴봐요";
        if (snapshot.LearningDataError is not null) updated.Text += "\n" + snapshot.LearningDataError;
        totalRamBytes = snapshot.IsEnabled ? snapshot.LatestSample?.TotalPhysicalBytes ?? 0 : 0;
        double used = totalRamBytes > 0 ? Math.Clamp(100 * (1 - (snapshot.LatestSample?.AvailablePhysicalBytes ?? 0) / (double)totalRamBytes), 0, 100) : 0;
        ramCaption.Text = totalRamBytes > 0 ? $"전체 {FormatBytes(totalRamBytes)} · {used:0}% 사용 중" : "현재 사용할 수 있는 RAM";
        ramGauge.Value = used;
        ramGauge.Visibility = totalRamBytes > 0 ? Visibility.Visible : Visibility.Hidden;
        ramGauge.Foreground = AppTheme.Brush(snapshot.Forecast.Status == MemoryForecastStatus.Risk ? "danger" : "accent");
        cpuGauge.Value = snapshot.IsEnabled ? snapshot.Cpu.UsagePercent ?? 0 : 0;
        cpuGauge.Visibility = snapshot.IsEnabled && snapshot.Cpu.UsagePercent is not null ? Visibility.Visible : Visibility.Hidden;
        cpuGauge.Foreground = AppTheme.Brush(snapshot.Cpu.Status == CpuLoadStatus.SustainedHigh ? "danger" : "accent");
        cpuForecastCaption.Text = !snapshot.IsEnabled ? "켜면 CPU 예측도 자동으로 시작해요"
            : snapshot.CpuPrediction.PredictedMeanPercent is { } predicted
                ? $"1분 평균 예상 {predicted:0.0}% · " + (snapshot.CpuPrediction.Method == CpuForecastMethod.Ai ? "AI 초기 예측" : "기본 예측")
                : "CPU 예측 기록 준비 중";
        cpuForecastCaption.ToolTip = snapshot.CpuPrediction.Message;
        cpuForecastCaption.Foreground = AppTheme.Brush(predictedCpuRisk ? "danger" : "accent-text");
        forecastCaption.Text = snapshot.Forecast.PredictedAvailableBytes is null ? "측정 기록을 모으고 있어요" : snapshot.Forecast.Method switch
        {
            MemoryForecastMethod.AiExperimental => "AI가 분석한 예상 여유",
            MemoryForecastMethod.TrendFallback => "기본 예측으로 확인 중",
            _ => "최근 RAM 변화 흐름으로 예측"
        };
        forecast.Foreground = AppTheme.Brush(snapshot.Forecast.Status == MemoryForecastStatus.Risk ? "danger" : "accent-text");
        adviceCard.BorderBrush = AppTheme.Brush(risk ? "danger" : "edge");
        adviceCard.Background = AppTheme.Brush(risk ? "accent-soft" : "field");
    }

    private Border ProcessRow(ResourceProcessUsage item, bool cpu)
    {
        var body = new StackPanel();
        var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Label(item.Name + (item.ProcessCount > 1 ? $" ({item.ProcessCount}개)" : ""), 13, "ink");
        name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = item.Name; name.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(name);
        var value = Label(cpu ? $"{item.CpuUsagePercent:0.0}%" : FormatBytes(item.WorkingSetBytes), 13, "accent-text", true);
        value.TextWrapping = TextWrapping.NoWrap; Grid.SetColumn(value, 1); row.Children.Add(value);
        body.Children.Add(row);
        var bar = Gauge();
        bar.Margin = new Thickness(0, 7, 0, 0); bar.Height = 3;
        bar.Value = Math.Clamp(cpu ? item.CpuUsagePercent ?? 0 : totalRamBytes > 0 ? 100d * item.WorkingSetBytes / totalRamBytes : 0, 0, 100);
        body.Children.Add(bar);
        return new Border { Padding = new Thickness(0, 9, 0, 9), Child = body };
    }
}
