using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.Weather;

// '날씨' (docs/features/menu-redesign.md 7-6a): the former '날씨 안내' forecast window in one 560px window.
// Tool row: region · 매일 안내 time · toggle (saved at once, same store as 설정 › 날씨 안내); body: 오늘 · 내일 · 모레
// cards; status line: source/issue time at the left, plan-B state at the right. WeatherService and its store,
// key handling and request rules are unchanged (the key is never read here).
public sealed class WeatherWindow : ProductWindow
{
    private readonly WeatherService service;
    private readonly ComboBox region = new() { ItemsSource = WeatherRegion.All.Select(x => x.Id).ToArray(), Width = 96, Height = 28, IsEnabled = false };
    private readonly TextBox time = new() { Width = 64, Height = 28, MaxLength = 5, IsEnabled = false };
    private readonly CheckBox daily = new() { IsEnabled = false };
    private readonly Grid cards = new();
    private readonly TextBlock source = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly StatusLine status = new() { VerticalAlignment = VerticalAlignment.Center };
    private Action? statusAction;
    private bool closed, updating = true, saving;
    public Task Ready { get; }

    public WeatherWindow(WeatherService service)
    {
        this.service = service;
        Title = "날씨";
        Width = 560; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize; ShowPinButton = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel();
        // Tool row (48px): map-pin · region ▾ · … · 매일 안내 · HH:mm · toggle · ⓘ
        var toolbar = new DockPanel { Height = 48, Margin = new Thickness(16, 0, 12, 0), LastChildFill = false };
        var toolRule = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = toolbar };
        toolRule.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        DockPanel.SetDock(toolRule, Dock.Top); root.Children.Add(toolRule);
        var pin = new LucideIcon { Kind = "map-pin", Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        pin.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        region.SetResourceReference(StyleProperty, "Ui.Select");
        region.Height = 28; region.FontSize = 12; region.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(region, "날씨 지역");
        foreach (var left in new FrameworkElement[] { pin, region }) { DockPanel.SetDock(left, Dock.Left); toolbar.Children.Add(left); }

        var info = new LucideIcon { Kind = "info", Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Help,
            ToolTip = "하늘은 시간대 중 가장 흐린 상태, 강수는 예보된 종류와 최대 확률\n" +
                      "최저 · 최고는 기상청 일 최저 · 최고, 없으면 제공 시간대 기온(괄호)\n" +
                      "기상특보는 따로 다루지 않음\n" +
                      "자료 준비 시간을 고려해 발표 20분 뒤 회차를 조회" };
        info.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        AutomationProperties.SetName(info, "날씨 표시 기준");
        daily.SetResourceReference(StyleProperty, "Ui.Toggle");
        daily.VerticalAlignment = VerticalAlignment.Center; daily.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(daily, "매일 날씨 안내 켜기");
        daily.ToolTip = "앱 실행 중 한국시간 기준 · 숨김·집중 중 보류";
        time.SetResourceReference(StyleProperty, "Ui.Input");
        time.Height = 28; time.FontSize = 12; time.FontFamily = AppTheme.PixelMonoFont; time.TextAlignment = TextAlignment.Center;
        time.VerticalAlignment = VerticalAlignment.Center; time.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(time, "매일 날씨 안내 시각 HH:mm");
        var dailyLabel = new TextBlock { Text = "매일 안내", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        dailyLabel.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        foreach (var right in new FrameworkElement[] { info, daily, time, dailyLabel }) { DockPanel.SetDock(right, Dock.Right); toolbar.Children.Add(right); }

        // Status line: '기상청 · 발표 11.16 05:00' at the left, the plan-B state at the right.
        var statusRow = new DockPanel { LastChildFill = false };
        source.FontFamily = AppTheme.PixelMonoFont;
        source.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        DockPanel.SetDock(source, Dock.Left); statusRow.Children.Add(source);
        DockPanel.SetDock(status, Dock.Right); statusRow.Children.Add(status);
        status.ActionClick += (_, _) => statusAction?.Invoke();
        var statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 32, Padding = new Thickness(16, 0, 16, 0), Child = statusRow };
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        DockPanel.SetDock(statusBar, Dock.Bottom); root.Children.Add(statusBar);

        // Body: three day cards in one row.
        for (int i = 0; i < 3; i++) cards.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(new Border { Padding = new Thickness(16), Child = cards });
        Content = root;

        region.SelectionChanged += async (_, _) => await SaveAsync(query: true);
        daily.Checked += async (_, _) => await SaveAsync(query: false);
        daily.Unchecked += async (_, _) => await SaveAsync(query: false);
        time.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SaveAsync(query: false); } };
        time.LostKeyboardFocus += async (_, _) => await SaveAsync(query: false);

        service.Changed += Render;
        Closed += (_, _) => { closed = true; service.Changed -= Render; service.Cancel(); };
        // Esc: cancel a running query first, otherwise close (as before).
        PreviewKeyDown += (_, e) => { if (e.Key != Key.Escape) return; if (service.Busy) service.Cancel(); else Close(); e.Handled = true; };
        Ready = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await service.Ready; if (closed) return;
        Fill(); Render();
    }

    private void Fill()
    {
        updating = true;
        region.SelectedItem = service.Preferences.Region; daily.IsChecked = service.Preferences.Daily; time.Text = service.Preferences.Time;
        updating = false;
    }

    // Each change is saved at once (no separate save button). A new region is queried right away, as before.
    private async Task SaveAsync(bool query)
    {
        if (updating || saving || closed) return;
        string chosenRegion = region.SelectedItem as string ?? "", chosenTime = time.Text.Trim();
        bool chosenDaily = daily.IsChecked == true;
        var p = service.Preferences;
        bool regionChanged = p.Region != chosenRegion;
        if (!regionChanged && p.Daily == chosenDaily && p.Time == chosenTime) return;
        saving = true;
        try
        {
            if (await service.SavePreferencesAsync(chosenRegion, chosenDaily, chosenTime))
            {
                if (query && regionChanged) await service.RefreshAsync();
            }
            else SetStatus(StatusKind.Error, "지역·안내 시각(HH:mm) 확인 · 이전 설정 유지", tip: service.Message);
        }
        finally { saving = false; if (!closed) Fill(); }
    }

    private void SetStatus(StatusKind kind, string text, string? action = null, Action? run = null, string? tip = null)
    {
        status.Kind = kind; status.Text = text; status.ActionText = run is null ? null : action; statusAction = run;
        status.ToolTip = tip;
    }

    private void Render()
    {
        if (closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Render); return; }
        bool busy = service.Busy;
        region.IsEnabled = daily.IsEnabled = time.IsEnabled = !busy && service.ErrorCode != "store_unavailable";
        var batch = service.Batch;
        source.Text = batch is null ? "" : $"기상청 · 발표 {batch.IssuedAt.ToOffset(WeatherForecast.Korea):MM.dd HH:mm}";
        source.ToolTip = batch is null ? null : $"{batch.Region} 대표 지점 · 조회 {batch.CollectedAt.ToOffset(WeatherForecast.Korea):MM.dd HH:mm} (한국시간)";
        RenderStatus(batch);
        RenderCards();
    }

    // Plan B from the service state; its own (longer) message stays in the tooltip.
    private void RenderStatus(WeatherBatch? batch)
    {
        string tip = service.Message;
        if (service.Busy) SetStatus(StatusKind.Info, "조회 중", "취소", service.Cancel, tip);
        else if (service.ErrorCode == "key_missing") SetStatus(StatusKind.Warning, "API 키 필요", tip: "weather-api.local.json의 일반 인증키(Decoding) 확인");
        else if (service.ErrorCode == "store_unavailable") SetStatus(StatusKind.Error, "날씨 저장소 사용 불가", tip: tip);
        else if (service.ErrorCode == "cancelled") SetStatus(StatusKind.Info, "조회 취소됨 · 이전 예보 유지", "새로 조회", Refresh, tip);
        else if (service.ErrorCode is not null) SetStatus(StatusKind.Error, "조회 실패", "다시 시도", Refresh, tip);
        else if (batch is null) SetStatus(StatusKind.Info, "예보 없음", "조회", Refresh, tip);
        else if (service.Stale) SetStatus(StatusKind.Warning, "예보가 오래됨", "새로 조회", Refresh, tip);
        else SetStatus(StatusKind.Info, "숨김·집중 중에는 안내 보류", tip: "매일 안내는 앱 실행 중 정한 시각에 · 숨김·집중 중에는 보류");
    }

    private void Refresh() => _ = service.RefreshAsync();

    private static readonly string[] DayNames = ["오늘", "내일", "모레"];

    private void RenderCards()
    {
        cards.Children.Clear();
        var days = service.Days;
        for (int i = 0; i < 3; i++)
        {
            var card = Card(i, i < days.Length ? days[i] : null);
            card.Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4, 0);
            Grid.SetColumn(card, i); cards.Children.Add(card);
        }
    }

    // Card: day name · 오전/오후 sky icons · 'min° / max°' · '비 N%'. Today: --selected + accent 1px.
    private static Border Card(int index, WeatherDay? day)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = DayNames[index], FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
        bool none = day is null || (day.Morning == "예보 없음" && day.Afternoon == "예보 없음" && day.Minimum is null && day.RangeMinimum is null);
        if (none)
        {
            panel.Children.Add(Muted("예보 없음", 12));
        }
        else
        {
            var halves = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            halves.Children.Add(Half("오전", day!.Morning));
            halves.Children.Add(Half("오후", day.Afternoon));
            panel.Children.Add(halves);
            panel.Children.Add(Mono(Temperatures(day), "Theme.ink"));
            if (MaxChance(day) is int chance)
            {
                var rain = Mono($"비 {chance}%", "Theme.accent-2-text");
                rain.Margin = new Thickness(0, 6, 0, 0);
                panel.Children.Add(rain);
            }
        }
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Child = panel };
        if (index == 0) { card.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); card.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else card.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        if (day is not null)
        {
            string date = day.Date.ToString("M월 d일 (ddd)", CultureInfo.GetCultureInfo("ko-KR"));
            card.ToolTip = $"{date}\n오전 {day.Morning}\n오후 {day.Afternoon}\n{day.OfficialTemperatures}" + (day.HourlyRange == "" ? "" : "\n" + day.HourlyRange);
            AutomationProperties.SetName(card, $"{DayNames[index]} {date} · 오전 {day.Morning} · 오후 {day.Afternoon} · {Temperatures(day)}");
        }
        return card;
    }

    private static FrameworkElement Half(string label, string period)
    {
        var half = new StackPanel { Margin = new Thickness(0, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Center, ToolTip = label + " " + period };
        var name = Muted(label, 11); name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(0, 0, 0, 4);
        half.Children.Add(name);
        if (SkyIcon(period) is { } icon)
        {
            var glyph = new LucideIcon { Kind = icon, Size = 20, HorizontalAlignment = HorizontalAlignment.Center };
            glyph.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
            half.Children.Add(glyph);
        }
        else { var none = Muted("없음", 11); none.HorizontalAlignment = HorizontalAlignment.Center; half.Children.Add(none); }
        AutomationProperties.SetName(half, label + " " + period);
        return half;
    }

    // Icon from the period text WeatherForecast already produced (shared with the morning duck notice, 7-7a).
    internal static string? SkyIcon(string period) => WeatherForecast.PeriodIcon(period);

    private static string Temperatures(WeatherDay day)
    {
        static string T(double? n) => n is double v ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) + "°" : "–";
        if (day.Minimum.HasValue || day.Maximum.HasValue) return $"{T(day.Minimum)} / {T(day.Maximum)}";
        if (day.RangeMinimum.HasValue) return $"({T(day.RangeMinimum)} / {T(day.RangeMaximum)})";
        return "기온 없음";
    }

    private static int? MaxChance(WeatherDay day) => WeatherForecast.MaxChance(day);

    private static TextBlock Muted(string text, double size)
    {
        var block = new TextBlock { Text = text, FontSize = size };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        return block;
    }

    private static TextBlock Mono(string text, string color)
    {
        var block = new TextBlock { Text = text, FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle" };
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }
}
