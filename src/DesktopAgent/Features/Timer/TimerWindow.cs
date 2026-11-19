using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopAgent.Appearance;

namespace DesktopAgent.Features.Timer;

// 타이머 (docs/features/menu-redesign.md 7-5a). Only the screen changed: the two engines, the pomodoro session,
// saved preferences, the character badge and notifications work as before.
// Frame: title bar (pin · minimize · close, fixed 380×560), tool row `포모도로 | 일반`, then a mono status line,
// the clock (Hada Sans 56 tabular — the one font-size exception of chapter 2), settings rows or the running view,
// and the primary button at the bottom. Messages use the frame's status line (plan B).
public sealed class TimerWindow : ProductWindow
{
    private const double TotalWidth = 380, TotalHeight = 560;
    private readonly PomodoroSession session;
    private readonly bool ownsSession;
    private readonly WorkspaceFrame frame = new([("포모도로", null), ("일반", null)]);
    private readonly TextBlock phase = new() { FontSize = 12, Tag = "ThemeTitle", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock clock = new() { FontSize = 56, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), LineHeight = 60 };
    private readonly TextBlock next = new() { FontSize = 12, Tag = "ThemeTitle", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel pomodoroSettings = new(), countdownSettings = new(), running = new();
    private readonly Border progressTrack = new() { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 14, 0, 0) };
    private readonly Border progressFill = new() { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel longInputs = new() { Orientation = Orientation.Horizontal };
    private string? notice;      // the last start problem (cleared by the next action)
    private bool general;

    public Button FocusStart { get; } = Primary("집중 시작", "play");
    public Button TimerStart { get; } = Primary("타이머 시작", "play");
    public Button PauseResume { get; } = Styled("일시정지", "Ui.Button", "pause");
    public Button StopSession { get; } = Styled("종료", "Ui.Button.Quiet", "square");
    public Button TimerPauseResume { get; } = Styled("일시정지", "Ui.Button", "pause");
    public Button TimerStop { get; } = Styled("종료", "Ui.Button.Quiet", "square");
    public Button TimerReset { get; } = Styled("초기화", "Ui.Button.Quiet", "rotate-ccw");
    public TimerNumberInput FocusHours { get; } = new(99, "시간");
    public TimerNumberInput FocusMinutes { get; } = new(59, "분");
    public TimerNumberInput BreakHours { get; } = new(99, "시간");
    public TimerNumberInput BreakMinutes { get; } = new(59, "분");
    public TimerNumberInput ExtraRepeats { get; } = new(99, "회");
    public TimerNumberInput LongHours { get; } = new(99, "시간");
    public TimerNumberInput LongMinutes { get; } = new(59, "분");
    public TimerNumberInput Hours { get; } = new(99, "시");
    public TimerNumberInput Minutes { get; } = new(59, "분");
    public TimerNumberInput Seconds { get; } = new(59, "초");
    public CheckBox LongBreakEnabled { get; } = new() { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    public string DisplayTime => clock.Text;
    public bool ShowingGeneral => general;

    public TimerWindow(PomodoroSession? session = null)
    {
        ownsSession = session is null;
        this.session = session ?? new PomodoroSession();
        Title = "타이머";
        // Title bar (48 + 1px rule) is added by the frame; the window is 380×560 in total.
        Width = TotalWidth; Height = TotalHeight - TitlebarHeight - 1;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanMinimize;
        ShowPinButton = true;
        ShowInTaskbar = false;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };

        // Top: mono status line + clock (+ 'next' while running).
        var body = new DockPanel { Margin = new Thickness(20, 20, 20, 16), LastChildFill = false };
        phase.FontFamily = AppTheme.PixelMonoFont; next.FontFamily = AppTheme.PixelMonoFont;
        next.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        clock.FontFamily = AppTheme.Font;
        System.Windows.Documents.Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular);
        clock.Tag = "ThemeTitle";
        var top = new StackPanel { Margin = new Thickness(0, 6, 0, 10), Children = { phase, clock } };
        DockPanel.SetDock(top, Dock.Top); body.Children.Add(top);

        // Bottom: primary start, or pause/resume + stop.
        foreach (var start in new[] { FocusStart, TimerStart }) { start.HorizontalAlignment = HorizontalAlignment.Stretch; DockPanel.SetDock(start, Dock.Bottom); }
        var pomodoroControls = RunningControls(PauseResume, StopSession);
        var timerControls = RunningControls(TimerPauseResume, TimerStop);
        foreach (var element in new UIElement[] { FocusStart, TimerStart, pomodoroControls, timerControls }) { DockPanel.SetDock(element, Dock.Bottom); body.Children.Add(element); }
        pomodoroControls.Tag = "pomodoro"; timerControls.Tag = "timer";

        // Settings rows (ready) — pomodoro.
        pomodoroSettings.Children.Add(Row("집중", Pair(FocusHours, FocusMinutes)));
        pomodoroSettings.Children.Add(Row("휴식", Pair(BreakHours, BreakMinutes)));
        pomodoroSettings.Children.Add(Row("추가 반복", ExtraRepeats));
        longInputs.Children.Add(LongHours); longInputs.Children.Add(LongMinutes);
        System.Windows.Automation.AutomationProperties.SetName(LongBreakEnabled, "긴 휴식 사용");
        pomodoroSettings.Children.Add(Row("긴 휴식", longInputs, LongBreakEnabled));
        LongBreakEnabled.Checked += (_, _) => longInputs.IsEnabled = true;
        LongBreakEnabled.Unchecked += (_, _) => longInputs.IsEnabled = false;
        // Settings rows — general timer, then the quick chips and 초기화.
        var hms = new StackPanel { Orientation = Orientation.Horizontal, Children = { Hours, Minutes, Seconds } };
        countdownSettings.Children.Add(Row("시간", hms));
        var chips = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        TimerReset.Height = 24; TimerReset.FontSize = 12; TimerReset.Padding = new Thickness(8, 0, 8, 0);
        DockPanel.SetDock(TimerReset, Dock.Right); chips.Children.Add(TimerReset);
        foreach (var (label, amount) in new[] { ("+1시간", 3600), ("+10분", 600), ("+5분", 300), ("+1분", 60) })
        {
            var chip = Styled(label, "Ui.Button", null);
            chip.Height = 24; chip.FontSize = 12; chip.Padding = new Thickness(8, 0, 8, 0); chip.Margin = new Thickness(0, 0, 6, 0);
            chip.FontFamily = AppTheme.PixelMonoFont;
            chip.Click += (_, _) => AddSeconds(amount);
            DockPanel.SetDock(chip, Dock.Left); chips.Children.Add(chip);
        }
        countdownSettings.Children.Add(chips);

        // Running: next phase, 4px progress, focus dots.
        progressTrack.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        progressFill.SetResourceReference(Border.BackgroundProperty, "Theme.accent");
        progressTrack.Child = progressFill;
        running.Children.Add(next); running.Children.Add(progressTrack); running.Children.Add(dots);
        foreach (var part in new FrameworkElement[] { pomodoroSettings, countdownSettings, running }) { DockPanel.SetDock(part, Dock.Top); body.Children.Add(part); }

        frame.Body = body;
        frame.TabRequested += index => Select(index == 1);
        Content = frame;

        FocusStart.Click += (_, _) => StartFocus();
        PauseResume.Click += (_, _) => { if (this.session.Engine.State == PomodoroState.Paused) this.session.Engine.Resume(); else this.session.Engine.Pause(); };
        StopSession.Click += (_, _) => { notice = null; this.session.Engine.Stop(); };
        TimerStart.Click += (_, _) => StartTimer();
        TimerReset.Click += (_, _) =>
        {
            if (this.session.Countdown.IsActive || this.session.Engine.IsActive) return;
            notice = null;
            this.session.Countdown.Stop();
            Hours.SetValue(0); Minutes.SetValue(0); Seconds.SetValue(0);
        };
        TimerPauseResume.Click += (_, _) => { if (this.session.Countdown.State == CountdownState.Paused) this.session.Countdown.Resume(); else this.session.Countdown.Pause(); };
        TimerStop.Click += (_, _) => { notice = null; this.session.Countdown.Stop(); };

        var saved = this.session.Preferences;
        FocusHours.SetValue(saved.FocusMinutes / 60); FocusMinutes.SetValue(saved.FocusMinutes % 60);
        BreakHours.SetValue(saved.BreakMinutes / 60); BreakMinutes.SetValue(saved.BreakMinutes % 60);
        ExtraRepeats.SetValue(saved.ExtraRepeats); LongBreakEnabled.IsChecked = saved.LongBreakEnabled;
        longInputs.IsEnabled = saved.LongBreakEnabled;
        LongHours.SetValue(saved.LongBreakMinutes / 60); LongMinutes.SetValue(saved.LongBreakMinutes % 60);
        Hours.SetValue(saved.CountdownSeconds / 3600); Minutes.SetValue(saved.CountdownSeconds / 60 % 60);
        Seconds.SetValue(saved.CountdownSeconds % 60);
        foreach (var input in Inputs) input.ValueChanged += SettingsChanged;
        LongBreakEnabled.Checked += (_, _) => SettingsChanged();
        LongBreakEnabled.Unchecked += (_, _) => SettingsChanged();
        Select(this.session.Countdown.IsActive);
        IsVisibleChanged += (_, _) =>
        {
            this.session.Engine.Updated -= Refresh;
            this.session.Countdown.Updated -= Refresh;
            if (IsVisible)
            {
                this.session.Engine.Updated += Refresh; this.session.Countdown.Updated += Refresh;
                this.session.Engine.Advance(); this.session.Countdown.Advance();
                // The running timer's tab comes first when the window opens.
                if (this.session.Countdown.IsActive && !general) Select(true);
                else if (this.session.Engine.IsActive && general) Select(false);
                Refresh();
            }
        };
        Closing += (_, e) =>
        {
            foreach (var input in Inputs) input.Commit();
            if (!ownsSession && !this.session.IsDisposed) { e.Cancel = true; HideClean(); } // no old frame on reopen
        };
        Closed += (_, _) =>
        {
            this.session.Engine.Updated -= Refresh;
            this.session.Countdown.Updated -= Refresh;
            if (ownsSession) this.session.Dispose();
        };
    }

    private TimerNumberInput[] Inputs => [FocusHours, FocusMinutes, BreakHours, BreakMinutes, ExtraRepeats, LongHours, LongMinutes, Hours, Minutes, Seconds];

    private static Button Styled(string text, string style, string? icon)
    {
        var button = new Button { Content = text };
        button.SetResourceReference(StyleProperty, style);
        if (icon is not null) UiPart.SetIcon(button, icon);
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        return button;
    }
    private static Button Primary(string text, string icon) => Styled(text, "Ui.Button.Primary", icon);

    private static Grid RunningControls(Button pause, Button stop)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pause.HorizontalAlignment = HorizontalAlignment.Stretch;
        stop.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(stop, 1);
        grid.Children.Add(pause); grid.Children.Add(stop);
        return grid;
    }

    private static StackPanel Pair(params UIElement[] inputs) { var panel = new StackPanel { Orientation = Orientation.Horizontal }; foreach (var input in inputs) panel.Children.Add(input); return panel; }

    // 40px row with a 1px rule below: name (13) on the left, the number boxes on the right.
    private static Border Row(string title, UIElement inputs, CheckBox? check = null)
    {
        var row = new DockPanel { LastChildFill = true };
        if (check is not null) { DockPanel.SetDock(check, Dock.Left); row.Children.Add(check); }
        DockPanel.SetDock(inputs, Dock.Right); row.Children.Add(inputs);
        row.Children.Add(new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        var border = new Border { MinHeight = 40, BorderThickness = new Thickness(0, 0, 0, 1), Child = row, Padding = new Thickness(0, 4, 0, 4) };
        border.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        return border;
    }

    /// <summary>Switches the tab; the tab of a running timer stays (the other one asks to stop first).</summary>
    internal void Select(bool timer)
    {
        if (timer && session.Engine.IsActive) { frame.CheckTab(0); notice = "포모도로 실행 중 · 종료 후 일반 타이머"; Refresh(); return; }
        if (!timer && session.Countdown.IsActive) { frame.CheckTab(1); notice = "타이머 실행 중 · 종료 후 포모도로"; Refresh(); return; }
        if (general != timer) notice = null;
        general = timer;
        frame.CheckTab(timer ? 1 : 0);
        Refresh();
    }

    /// <summary>Shows the 일반 tab (the chat's '타이머로 설정').</summary>
    internal void ShowGeneral() => Select(true);

    private void StartFocus()
    {
        foreach (var input in new[] { FocusHours, FocusMinutes, BreakHours, BreakMinutes, ExtraRepeats, LongHours, LongMinutes }) input.Commit();
        notice = null;
        int focus = FocusHours.Value * 60 + FocusMinutes.Value;
        if (!session.Engine.Start(new PomodoroOptions(focus, BreakHours.Value * 60 + BreakMinutes.Value, ExtraRepeats.Value,
                LongBreakEnabled.IsChecked == true, LongHours.Value * 60 + LongMinutes.Value)))
            notice = session.Countdown.IsActive ? "다른 타이머 실행 중" : focus < 1 ? "집중 시간 1분 이상" : "시간 설정 확인";
        Refresh();
    }

    private void StartTimer()
    {
        Hours.Commit(); Minutes.Commit(); Seconds.Commit();
        notice = null;
        int total = Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value;
        if (!session.Countdown.Start(total))
            notice = session.Engine.IsActive ? "다른 타이머 실행 중" : total < 1 ? "시간 1초 이상" : "시간 설정 확인";
        Refresh();
    }

    private async void SettingsChanged()
    {
        Refresh();
        await session.SavePreferencesAsync(new TimerPreferences(FocusHours.Value * 60 + FocusMinutes.Value,
            BreakHours.Value * 60 + BreakMinutes.Value, ExtraRepeats.Value, LongBreakEnabled.IsChecked == true,
            LongHours.Value * 60 + LongMinutes.Value, Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value));
        Refresh();
    }

    public void AddSeconds(int amount)
    {
        if (session.Countdown.IsActive || session.Engine.IsActive) return;
        Hours.Commit(); Minutes.Commit(); Seconds.Commit();
        int total = Math.Clamp(Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value + amount, 0, 359999);
        Hours.SetValue(total / 3600); Minutes.SetValue(total / 60 % 60); Seconds.SetValue(total % 60);
    }

    private static string Clock(long seconds) => $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
    private static string Short(long seconds) => seconds >= 3600 ? Clock(seconds) : $"{seconds / 60:D2}:{seconds % 60:D2}";
    private static string Duration(int minutes) => minutes >= 60 ? (minutes % 60 == 0 ? $"{minutes / 60}시간" : $"{minutes / 60}시간 {minutes % 60}분") : $"{minutes}분";

    private void Refresh()
    {
        var engine = session.Engine;
        var timer = session.Countdown;
        bool pomodoroActive = engine.IsActive, timerActive = timer.IsActive;
        bool runningView = general ? timerActive : pomodoroActive;
        pomodoroSettings.Visibility = !general && !pomodoroActive ? Visibility.Visible : Visibility.Collapsed;
        countdownSettings.Visibility = general && !timerActive ? Visibility.Visible : Visibility.Collapsed;
        running.Visibility = runningView ? Visibility.Visible : Visibility.Collapsed;
        FocusStart.Visibility = !general && !pomodoroActive ? Visibility.Visible : Visibility.Collapsed;
        TimerStart.Visibility = general && !timerActive ? Visibility.Visible : Visibility.Collapsed;
        foreach (var child in ((DockPanel)frame.Body!).Children)
            if (child is Grid { Tag: string kind } controls)
                controls.Visibility = (kind == "pomodoro" ? !general && pomodoroActive : general && timerActive) ? Visibility.Visible : Visibility.Collapsed;
        FocusStart.IsEnabled = !timerActive;
        TimerStart.IsEnabled = !pomodoroActive;
        countdownSettings.IsEnabled = !pomodoroActive;
        TimerReset.IsEnabled = !timerActive && !pomodoroActive;
        FocusStart.Content = engine.State == PomodoroState.Completed ? "다시 시작" : "집중 시작";
        TimerStart.Content = timer.State == CountdownState.Completed ? "다시 시작" : "타이머 시작";
        PauseResume.Content = engine.State == PomodoroState.Paused ? "재개" : "일시정지";
        UiPart.SetIcon(PauseResume, engine.State == PomodoroState.Paused ? "play" : "pause");
        TimerPauseResume.Content = timer.State == CountdownState.Paused ? "재개" : "일시정지";
        UiPart.SetIcon(TimerPauseResume, timer.State == CountdownState.Paused ? "play" : "pause");
        System.Windows.Automation.AutomationProperties.SetHelpText(ExtraRepeats, $"집중 총 {ExtraRepeats.Value + 1}회");

        bool accent = false;
        double progress = 0;
        if (general)
        {
            if (timer.State == CountdownState.Ready)
            {
                phase.Text = "타이머 · 준비";
                clock.Text = Clock(Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value);
            }
            else
            {
                long seconds = (long)Math.Ceiling(timer.RemainingMilliseconds / 1000d);
                clock.Text = Short(seconds);
                phase.Text = timer.State switch { CountdownState.Completed => "타이머 끝", CountdownState.Paused => "타이머 · 일시정지", _ => "타이머 · 실행 중" };
                accent = timer.State == CountdownState.Running;
                if (timer.DurationSeconds > 0) progress = 1 - timer.RemainingMilliseconds / (timer.DurationSeconds * 1000d);
                next.Text = $"전체 {Short(timer.DurationSeconds)}";
            }
            dots.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (engine.State == PomodoroState.Ready)
            {
                phase.Text = $"집중 · 준비 · 총 {ExtraRepeats.Value + 1}회";
                clock.Text = $"{FocusHours.Value:D2}:{FocusMinutes.Value:D2}:00";
            }
            else
            {
                long seconds = (long)Math.Ceiling(engine.RemainingMilliseconds / 1000d);
                clock.Text = Short(seconds);
                string count = $"{engine.FocusNumber} / {engine.TotalFocusCount}";
                string now = engine.Phase switch { PomodoroPhase.Focus => "집중 " + count, PomodoroPhase.Break => "휴식 · 집중 " + count + " 끝", _ => "긴 휴식 · 집중 " + count + " 끝" };
                phase.Text = engine.State switch
                {
                    PomodoroState.Completed => $"포모도로 완료 · 집중 {engine.CompletedFocusCount} / {engine.TotalFocusCount}",
                    PomodoroState.Paused => "일시정지 · " + now,
                    _ => now
                };
                accent = engine.State == PomodoroState.Running && engine.Phase == PomodoroPhase.Focus;
                var options = engine.Options;
                int length = engine.Phase switch { PomodoroPhase.Focus => options.FocusMinutes, PomodoroPhase.Break => options.BreakMinutes, _ => options.LongBreakMinutes };
                if (length > 0) progress = 1 - engine.RemainingMilliseconds / (length * 60000d);
                next.Text = NextText(engine);
                RenderDots(engine);
            }
            dots.Visibility = Visibility.Visible;
        }
        if (accent) phase.SetResourceReference(TextBlock.ForegroundProperty, "Theme.accent-text");
        else phase.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        progressFill.Width = Math.Max(0, progressTrack.ActualWidth > 0 ? progressTrack.ActualWidth * Math.Clamp(progress, 0, 1) : 0);
        if (progressTrack.ActualWidth <= 0) Dispatcher.InvokeAsync(() => progressFill.Width = progressTrack.ActualWidth * Math.Clamp(progress, 0, 1), System.Windows.Threading.DispatcherPriority.Loaded);

        // Status line: a start problem, a storage problem, or (while running) that closing keeps it going.
        if (notice is not null) frame.SetStatus(StatusKind.Warning, notice);
        else if (session.StorageError is { } error) { frame.SetStatus(StatusKind.Error, "타이머 설정 저장 실패"); frame.SetStatusToolTip(error); return; }
        else if (runningView && (general ? timer.State != CountdownState.Completed : engine.State != PomodoroState.Completed))
            frame.SetStatus(StatusKind.Info, "창을 닫아도 계속 · 끝나면 오리가 알림");
        else frame.SetStatus(null, null);
        frame.SetStatusToolTip(null);
    }

    // Mirrors PomodoroEngine.Advance: what comes after the current phase.
    private static string NextText(PomodoroEngine engine)
    {
        var o = engine.Options;
        if (engine.State == PomodoroState.Completed) return "다음 · 없음";
        if (engine.Phase == PomodoroPhase.Focus)
        {
            if (engine.FocusNumber == engine.TotalFocusCount)
                return o.LongBreakEnabled && o.LongBreakMinutes > 0 ? "다음 · 긴 휴식 " + Duration(o.LongBreakMinutes) : "다음 · 끝";
            return o.BreakMinutes > 0 ? "다음 · 휴식 " + Duration(o.BreakMinutes) : $"다음 · 집중 {engine.FocusNumber + 1} / {engine.TotalFocusCount}";
        }
        if (engine.Phase == PomodoroPhase.Break) return $"다음 · 집중 {engine.FocusNumber + 1} / {engine.TotalFocusCount}";
        return "다음 · 끝";
    }

    // Focus dots: done and current ones in the accent, the rest in the hover tint.
    private void RenderDots(PomodoroEngine engine)
    {
        int total = Math.Min(engine.TotalFocusCount, 20);
        if (dots.Children.Count != total) { dots.Children.Clear(); for (int i = 0; i < total; i++) dots.Children.Add(new Ellipse { Width = 8, Height = 8, Margin = new Thickness(3, 0, 3, 0) }); }
        for (int i = 0; i < total; i++)
            ((Ellipse)dots.Children[i]).SetResourceReference(Shape.FillProperty, i < Math.Max(engine.FocusNumber, engine.CompletedFocusCount) ? "Theme.accent" : "Theme.hover");
        dots.ToolTip = $"집중 {engine.CompletedFocusCount} / {engine.TotalFocusCount} 완료";
    }
}
