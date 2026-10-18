using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DesktopAgent.Features.Timer;

public sealed class TimerWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly StackPanel pomodoro = new();
    private readonly StackPanel pomodoroSettings = new();
    private readonly StackPanel countdown = new();
    private readonly StackPanel countdownSettings = new();
    private readonly TextBlock countdownMessage = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBlock clock = new();
    private readonly TextBlock phase = new();
    private readonly TextBlock countHint = new();
    private readonly TextBlock progress = new() { TextAlignment = TextAlignment.Center, FontSize = 16 };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly PomodoroSession session;
    private readonly bool ownsSession;
    private readonly TextBlock storageStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 12, 0, 0) };
    public Button FocusStart { get; } = DesktopAgent.Appearance.ThemeControls.Button("집중 시작", 520, 50);
    public Button PauseResume { get; } = DesktopAgent.Appearance.ThemeControls.Button("일시정지", 250, 44);
    public Button StopSession { get; } = DesktopAgent.Appearance.ThemeControls.Button("종료", 250, 44);
    public Button TimerStart { get; } = DesktopAgent.Appearance.ThemeControls.Button("타이머 시작", 400, 50);
    public Button TimerReset { get; } = DesktopAgent.Appearance.ThemeControls.Button("초기화", 100, 50);
    public Button TimerPauseResume { get; } = DesktopAgent.Appearance.ThemeControls.Button("일시정지", 250, 44);
    public Button TimerStop { get; } = DesktopAgent.Appearance.ThemeControls.Button("종료", 250, 44);
    public Button PomodoroTab { get; private set; } = null!;
    public Button BackButton { get; private set; } = null!;
    private bool general;
    public Button GeneralTab { get; private set; } = null!;
    public TimerNumberInput FocusHours { get; } = new(99, "시간");
    public TimerNumberInput FocusMinutes { get; } = new(59, "분");
    public TimerNumberInput BreakHours { get; } = new(99, "시간");
    public TimerNumberInput BreakMinutes { get; } = new(59, "분");
    public TimerNumberInput ExtraRepeats { get; } = new(99, "회");
    public TimerNumberInput LongHours { get; } = new(99, "시간");
    public TimerNumberInput LongMinutes { get; } = new(59, "분");
    public TimerNumberInput Hours { get; } = new(99, "시", true);
    public TimerNumberInput Minutes { get; } = new(59, "분", true);
    public TimerNumberInput Seconds { get; } = new(59, "초", true);
    public CheckBox LongBreakEnabled { get; } = new() { Content = "긴 휴식", IsChecked = true, FontSize = 17 };
    public string DisplayTime => clock.Text;

    public TimerWindow(PomodoroSession? session = null)
    {
        ownsSession = session is null;
        this.session = session ?? new PomodoroSession();
        Headerless = true;
        Title = "포모도로 & 타이머";
        Width = 420; Height = 620; MinWidth = 320; MinHeight = 360;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = DesktopAgent.Appearance.ThemeControls.Surface; Foreground = DesktopAgent.Appearance.ThemeControls.Foreground;
        FontFamily = DesktopAgent.Appearance.AppTheme.Font;
        var body = new StackPanel { Width = 534, Margin = new Thickness(20) };
        Content = new Border { BorderBrush = Appearance.AppTheme.Brush("edge"), BorderThickness = new Thickness(3),
            Child = new ScrollViewer {
                Content = new Viewbox { Child = body, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                    VerticalAlignment = VerticalAlignment.Top },
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        PreviewKeyDown += (_, e) => {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        var back = DesktopAgent.Appearance.ThemeControls.Button("‹ 뒤로", 520, 48); back.Width = double.NaN;
        BackButton = back;
        back.Click += (_, _) => { Close(); this.session.GoBack?.Invoke(); }; body.Children.Add(back);
        var heading = new TextBlock { Text = "포모도로 & 타이머", FontSize = 27,
            FontWeight = FontWeights.Bold, Margin = new Thickness(0, 20, 0, 20),
            Cursor = Cursors.SizeAll, ToolTip = "드래그해서 이동" };
        heading.MouseLeftButtonDown += (_, e) => {
            if (e.ButtonState == MouseButtonState.Pressed) { DragMove(); e.Handled = true; }
        };
        body.Children.Add(heading);
        var tabs = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var pomoTab = DesktopAgent.Appearance.ThemeControls.Button("포모도로", 260, 48, true);
        var timerTab = DesktopAgent.Appearance.ThemeControls.Button("일반 타이머", 260, 48);
        GeneralTab = timerTab;
        PomodoroTab = pomoTab;
        pomoTab.Width = timerTab.Width = double.NaN;
        tabs.Children.Add(pomoTab); tabs.Children.Add(timerTab); body.Children.Add(tabs);
        void Select(bool timer) {
            if (timer && this.session.Engine.State is PomodoroState.Running or PomodoroState.Paused) return;
            if (!timer && this.session.Countdown.IsActive) return;
            general = timer;
            pomodoro.Visibility = timer ? Visibility.Collapsed : Visibility.Visible;
            countdown.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
            DesktopAgent.Appearance.ThemeControls.SetSelected(pomoTab, !timer); DesktopAgent.Appearance.ThemeControls.SetSelected(timerTab, timer);
            Refresh();
        }
        pomoTab.Click += (_, _) => Select(false); timerTab.Click += (_, _) => Select(true);
        phase.FontSize = 23; phase.FontWeight = FontWeights.Bold;
        phase.TextAlignment = TextAlignment.Center; phase.Margin = new Thickness(0, 25, 0, 0);
        clock.FontSize = 60; clock.FontWeight = FontWeights.Bold; clock.TextAlignment = TextAlignment.Center;
        clock.FontFamily = DesktopAgent.Appearance.AppTheme.Font; clock.Margin = new Thickness(0, 8, 0, 22);
        body.Children.Add(phase); body.Children.Add(clock); body.Children.Add(progress);
        body.Children.Add(pomodoro); body.Children.Add(countdown);
        pomodoro.Children.Add(pomodoroSettings);
        AddRow("집중 시간", FocusHours, FocusMinutes);
        AddRow("휴식 시간", BreakHours, BreakMinutes);
        AddRow("추가 반복", ExtraRepeats);
        countHint.Margin = new Thickness(10, 0, 0, 10); countHint.FontSize = 12;
        pomodoroSettings.Children.Add(countHint);
        var longInputs = new StackPanel { Orientation = Orientation.Horizontal };
        longInputs.Children.Add(LongHours); longInputs.Children.Add(LongMinutes);
        var longRow = Row(LongBreakEnabled, longInputs); pomodoroSettings.Children.Add(longRow);
        LongBreakEnabled.Checked += (_, _) => longInputs.IsEnabled = true;
        LongBreakEnabled.Unchecked += (_, _) => longInputs.IsEnabled = false;
        FocusStart.Width = double.NaN;
        FocusStart.Click += (_, _) => {
            foreach (var input in new[] { FocusHours, FocusMinutes, BreakHours, BreakMinutes,
                ExtraRepeats, LongHours, LongMinutes }) input.Commit();
            message.Text = "";
            if (!this.session.Engine.Start(new PomodoroOptions(FocusHours.Value * 60 + FocusMinutes.Value,
                BreakHours.Value * 60 + BreakMinutes.Value, ExtraRepeats.Value,
                LongBreakEnabled.IsChecked == true, LongHours.Value * 60 + LongMinutes.Value)))
                message.Text = "집중 시간을 1분 이상 설정해 주세요.";
        };
        PauseResume.Click += (_, _) => {
            if (this.session.Engine.State == PomodoroState.Paused) this.session.Engine.Resume();
            else this.session.Engine.Pause();
        };
        StopSession.Click += (_, _) => { message.Text = ""; this.session.Engine.Stop(); };
        pomodoro.Children.Add(message);
        pomodoro.Children.Add(FocusStart);
        var runningActions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        PauseResume.Width = StopSession.Width = double.NaN;
        runningActions.Children.Add(PauseResume); runningActions.Children.Add(StopSession);
        pomodoro.Children.Add(runningActions);
        var fields = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 15) };
        countdown.Children.Add(countdownSettings);
        fields.Children.Add(Hours); fields.Children.Add(Minutes); fields.Children.Add(Seconds); countdownSettings.Children.Add(fields);
        var quick = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 16) };
        foreach (var item in new[] { ("+1시간", 3600), ("+10분", 600), ("+5분", 300), ("+1분", 60) }) {
            var button = DesktopAgent.Appearance.ThemeControls.Button(item.Item1, 120, 44); button.Width = double.NaN;
            button.Margin = new Thickness(3); button.Click += (_, _) => AddSeconds(item.Item2); quick.Children.Add(button);
        }
        countdownSettings.Children.Add(quick);
        countdown.Children.Add(countdownMessage);
        var actions = new Grid(); actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
        TimerStart.Width = double.NaN;
        TimerStart.Click += (_, _) => {
            Hours.Commit(); Minutes.Commit(); Seconds.Commit();
            countdownMessage.Text = "";
            if (!this.session.Countdown.Start(Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value))
                countdownMessage.Text = "시간을 1초 이상 설정해 주세요. 다른 타이머 실행 중에는 시작할 수 없습니다.";
        };
        TimerReset.Click += (_, _) => {
            if (this.session.Countdown.IsActive || this.session.Engine.IsActive) return;
            countdownMessage.Text = "";
            this.session.Countdown.Stop();
            Hours.SetValue(0); Minutes.SetValue(0); Seconds.SetValue(0);
        };
        actions.Children.Add(TimerStart);
        Grid.SetColumn(TimerReset, 1); actions.Children.Add(TimerReset); countdown.Children.Add(actions);
        var timerControls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        TimerPauseResume.Width = TimerStop.Width = double.NaN;
        TimerPauseResume.Click += (_, _) => {
            if (this.session.Countdown.State == CountdownState.Paused) this.session.Countdown.Resume();
            else this.session.Countdown.Pause();
        };
        TimerStop.Click += (_, _) => { countdownMessage.Text = ""; this.session.Countdown.Stop(); };
        timerControls.Children.Add(TimerPauseResume); timerControls.Children.Add(TimerStop);
        countdown.Children.Add(timerControls);
        body.Children.Add(storageStatus);
        var saved = this.session.Preferences;
        FocusHours.SetValue(saved.FocusMinutes / 60); FocusMinutes.SetValue(saved.FocusMinutes % 60);
        BreakHours.SetValue(saved.BreakMinutes / 60); BreakMinutes.SetValue(saved.BreakMinutes % 60);
        ExtraRepeats.SetValue(saved.ExtraRepeats); LongBreakEnabled.IsChecked = saved.LongBreakEnabled;
        LongHours.SetValue(saved.LongBreakMinutes / 60); LongMinutes.SetValue(saved.LongBreakMinutes % 60);
        Hours.SetValue(saved.CountdownSeconds / 3600); Minutes.SetValue(saved.CountdownSeconds / 60 % 60);
        Seconds.SetValue(saved.CountdownSeconds % 60);
        storageStatus.Text = this.session.StorageError ?? "";
        foreach (var input in new[] { FocusHours, FocusMinutes, BreakHours, BreakMinutes, ExtraRepeats,
            LongHours, LongMinutes, Hours, Minutes, Seconds }) input.ValueChanged += SettingsChanged;
        LongBreakEnabled.Checked += (_, _) => SettingsChanged();
        LongBreakEnabled.Unchecked += (_, _) => SettingsChanged();
        Select(false);
        IsVisibleChanged += (_, _) => {
            this.session.Engine.Updated -= Refresh;
            this.session.Countdown.Updated -= Refresh;
            if (IsVisible) {
                this.session.Engine.Updated += Refresh; this.session.Countdown.Updated += Refresh;
                this.session.Engine.Advance(); this.session.Countdown.Advance(); Refresh();
            }
        };
        Closing += (_, e) => {
            foreach (var input in new[] { FocusHours, FocusMinutes, BreakHours, BreakMinutes, ExtraRepeats,
                LongHours, LongMinutes, Hours, Minutes, Seconds }) input.Commit();
            if (!ownsSession && !this.session.IsDisposed) { e.Cancel = true; Hide(); }
        };
        Closed += (_, _) => {
            this.session.Engine.Updated -= Refresh;
            this.session.Countdown.Updated -= Refresh;
            if (ownsSession) this.session.Dispose();
        };
    }

    private async void SettingsChanged()
    {
        Refresh();
        await session.SavePreferencesAsync(new TimerPreferences(FocusHours.Value * 60 + FocusMinutes.Value,
            BreakHours.Value * 60 + BreakMinutes.Value, ExtraRepeats.Value, LongBreakEnabled.IsChecked == true,
            LongHours.Value * 60 + LongMinutes.Value, Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value));
        storageStatus.Text = session.StorageError ?? "";
    }

    private void AddRow(string title, params TimerNumberInput[] inputs) {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var input in inputs) panel.Children.Add(input);
        pomodoroSettings.Children.Add(Row(new TextBlock { Text = title, FontSize = 17,
            FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center }, panel));
    }
    private static Border Row(UIElement label, UIElement input) {
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(label); Grid.SetColumn(input, 1); grid.Children.Add(input);
        return new Border { Child = grid, Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 7),
            Background = DesktopAgent.Appearance.AppTheme.Brush("hover") };
    }
    public void AddSeconds(int amount) {
        if (session.Countdown.IsActive || session.Engine.IsActive) return;
        Hours.Commit(); Minutes.Commit(); Seconds.Commit();
        int total = Math.Clamp(Hours.Value * 3600 + Minutes.Value * 60 + Seconds.Value + amount, 0, 359999);
        Hours.SetValue(total / 3600); Minutes.SetValue(total / 60 % 60); Seconds.SetValue(total % 60);
    }
    private void Refresh() {
        var engine = session.Engine;
        var timer = session.Countdown;
        bool timerActive = timer.IsActive;
        bool active = engine.State is PomodoroState.Running or PomodoroState.Paused;
        pomodoroSettings.IsEnabled = !active && !timerActive;
        GeneralTab.IsEnabled = !active;
        PomodoroTab.IsEnabled = !timerActive;
        FocusStart.IsEnabled = !timerActive;
        countdownSettings.IsEnabled = !timerActive && !active;
        TimerReset.IsEnabled = !timerActive && !active;
        TimerStart.IsEnabled = !active;
        TimerStart.Visibility = timerActive ? Visibility.Collapsed : Visibility.Visible;
        TimerStart.Content = timer.State == CountdownState.Completed ? "다시 시작" : "타이머 시작";
        TimerPauseResume.Visibility = TimerStop.Visibility = timerActive ? Visibility.Visible : Visibility.Collapsed;
        TimerPauseResume.Content = timer.State == CountdownState.Paused ? "재개" : "일시정지";
        FocusStart.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        FocusStart.Content = engine.State == PomodoroState.Completed ? "다시 시작" : "집중 시작";
        PauseResume.Visibility = StopSession.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PauseResume.Content = engine.State == PomodoroState.Paused ? "재개" : "일시정지";
        phase.Text = general ? "타이머 · 준비" : "집중 · 준비";
        clock.Text = general ? $"{Hours.Value:D2}:{Minutes.Value:D2}:{Seconds.Value:D2}"
            : $"{FocusHours.Value:D2}:{FocusMinutes.Value:D2}:00";
        countHint.Text = $"추가 반복 {ExtraRepeats.Value}회 · 집중 총 {ExtraRepeats.Value + 1}회 (0회면 한 번만 진행)";
        progress.Text = "";
        if (general && timer.State != CountdownState.Ready) {
            var seconds = (long)Math.Ceiling(timer.RemainingMilliseconds / 1000d);
            clock.Text = $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
            phase.Text = timer.State switch { CountdownState.Completed => "타이머 완료",
                CountdownState.Paused => "타이머 · 일시정지", _ => "타이머 실행 중" };
        }
        if (!general && engine.State != PomodoroState.Ready) {
            var seconds = (long)Math.Ceiling(engine.RemainingMilliseconds / 1000d);
            clock.Text = $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
            var label = engine.Phase switch { PomodoroPhase.Focus => "집중", PomodoroPhase.Break => "휴식", _ => "긴 휴식" };
            phase.Text = engine.State == PomodoroState.Completed ? "포모도로 완료"
                : label + (engine.State == PomodoroState.Paused ? " · 일시정지" : " 중");
            progress.Text = engine.State == PomodoroState.Completed
                ? $"집중 {engine.CompletedFocusCount} / {engine.TotalFocusCount} 완료"
                : $"집중 {engine.FocusNumber} / {engine.TotalFocusCount}회";
        }
    }
}
