using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Services;
using DesktopAgent.Services;

namespace DesktopAgent;

// Pages of 설정 (7-5b). Rows are 40px with a 1px rule; switches are the 2-1 toggle (Ui.Toggle, accent when on).
public sealed partial class SettingsWindow
{
    private Action? leavePage;

    // ---- Parts -------------------------------------------------------------------------------------------

    private static TextBlock Section(string text, double top = 0) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.Bold, Margin = new Thickness(0, top, 0, 8) };

    private static TextBlock Note(string text, double top = 8)
    {
        var block = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        return block;
    }

    private static TextBlock Mono(string text, string color = "Theme.muted")
    {
        var block = new TextBlock { Text = text, FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }

    // Row: title (13) with an optional second line (12, muted) at the left, the control at the right.
    private static Border Row(string title, UIElement? right, string? sub = null, string? help = null, UIElement? subElement = null)
    {
        var row = new DockPanel { LastChildFill = true };
        if (right is not null)
        {
            if (right is FrameworkElement element) { element.VerticalAlignment = VerticalAlignment.Center; element.Margin = new Thickness(12, 0, 0, 0); }
            DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        }
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (sub is not null) { var line = Note(sub, 2); label.Children.Add(line); }
        if (subElement is not null) label.Children.Add(subElement);
        row.Children.Add(label);
        var border = new Border { MinHeight = 40, Padding = new Thickness(0, 4, 0, 4), BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
        border.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        if (help is not null) { border.ToolTip = help; AutomationProperties.SetHelpText(border, help); }
        return border;
    }

    private static CheckBox Toggle(string name, bool on)
    {
        var toggle = new CheckBox { IsChecked = on };
        toggle.SetResourceReference(StyleProperty, "Ui.Toggle");
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    private static Button SmallButton(string text, string? icon = null, string style = "Ui.Button")
    {
        var button = new Button { Content = text, Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0) };
        button.SetResourceReference(StyleProperty, style);
        if (icon is not null) UiPart.SetIcon(button, icon);
        AutomationProperties.SetName(button, text);
        return button;
    }

    // ---- 모양 --------------------------------------------------------------------------------------------

    private FrameworkElement AppearancePage()
    {
        var panel = new StackPanel();
        foreach (bool dark in new[] { false, true })
        {
            panel.Children.Add(Section(dark ? "다크" : "화이트", dark ? 6 : 0));
            var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -8, 2) };
            foreach (var theme in AppTheme.Palettes.Where(p => p.Dark == dark)) grid.Children.Add(ThemeCard(theme));
            panel.Children.Add(grid);
        }

        // 움직임 줄이기: shows the effective value; choosing saves it (absent = follow Windows).
        var motion = Toggle("움직임 줄이기", AppTheme.ReducedMotion);
        motion.Checked += async (_, _) => await SaveMotion(true);
        motion.Unchecked += async (_, _) => await SaveMotion(false);
        async Task SaveMotion(bool reduced)
        {
            if (AppTheme.MotionOverride == reduced && AppTheme.ReducedMotion == reduced) return;
            Saving(); motion.IsEnabled = false;
            try { await AppTheme.SaveMotionAsync(reduced); Saved(reduced ? "움직임 줄이기 켜짐" : "움직임 줄이기 꺼짐"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveFailed(e.Message); }
            finally { motion.IsEnabled = true; }
        }
        var rows = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        rows.Children.Add(Row("움직임 줄이기", motion, sub: AppTheme.MotionOverride is null ? "지금 Windows 애니메이션 설정 따름" : "앱 설정 사용", help: "기본은 Windows 애니메이션 설정 따름"));
        rows.Children.Add(Row("고대비", Mono(SystemParameters.HighContrast ? "켜짐" : "꺼짐"), sub: "Windows 설정 따름", help: "Windows 설정 › 접근성 › 대비 테마"));
        panel.Children.Add(rows);

        void Changed() { if (current != "Appearance") return; leavePage?.Invoke(); page.Content = AppearancePage(); }
        AppTheme.Changed += Changed;
        leavePage = () => AppTheme.Changed -= Changed;
        return panel;
    }

    // Theme card: name (12 Medium) + 8px palette strip; the chosen one: --selected + accent 1px + check.
    private FrameworkElement ThemeCard(ThemePalette theme)
    {
        bool chosen = theme.Id == AppTheme.Current.Id;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (chosen)
        {
            var check = new LucideIcon { Kind = "check", Size = 16, VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
            DockPanel.SetDock(check, Dock.Right); head.Children.Add(check);
        }
        head.Children.Add(new TextBlock { Text = theme.Name, FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var strip = new UniformGrid { Columns = theme.Colors.Length, Height = 8 };
        foreach (var color in theme.Colors)
            strip.Children.Add(new Border { Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color[1])), Tag = "ThemeSwatch", ToolTip = color[0] + " " + color[1] });
        var stripBox = new Border { CornerRadius = new CornerRadius(4), Child = strip, Tag = "ThemeSwatch" };
        stripBox.Loaded += (_, _) => stripBox.Clip = new RectangleGeometry(new Rect(0, 0, stripBox.ActualWidth, stripBox.ActualHeight), 4, 4);
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 8), Focusable = true, FocusVisualStyle = null, Cursor = Cursors.Hand,
            Child = new Grid { Children = { hover, new StackPanel { Margin = new Thickness(10, 8, 10, 10), Children = { head, stripBox } } } } };
        if (chosen) { card.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); card.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
        else { card.Background = Brushes.Transparent; card.SetResourceReference(Border.BorderBrushProperty, "Theme.rule"); }
        AutomationProperties.SetName(card, theme.Name + (chosen ? " · 사용 중" : ""));
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        card.MouseEnter += (_, _) => Hover(true);
        card.MouseLeave += (_, _) => Hover(false);
        async Task Choose()
        {
            if (chosen) return;
            Saving();
            try { await AppTheme.SaveAsync(theme.Id); Saved("테마 저장됨"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveFailed(e.Message); }
        }
        card.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await Choose(); };
        card.KeyDown += async (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await Choose(); } };
        return card;
    }

    // ---- 메뉴 표시 ----------------------------------------------------------------------------------------

    private FrameworkElement MenusPage()
    {
        var panel = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var reset = SmallButton("모두 표시", "check");
        DockPanel.SetDock(reset, Dock.Right); head.Children.Add(reset);
        head.Children.Add(new TextBlock { Text = "메뉴에 보일 항목", FontSize = 13, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(head);
        if (MenuVisibility.LoadError is not null)
            panel.Children.Add(new StatusLine { Kind = StatusKind.Warning, Text = "메뉴 설정 읽기 실패 · 모두 표시 중", Margin = new Thickness(0, 0, 0, 8) });
        var options = new List<(string Id, CheckBox Toggle)>();
        bool updating = false, saving = false;
        foreach (var group in FeatureCatalog.Groups)
        {
            panel.Children.Add(Section(group.Label, 12));
            foreach (var feature in group.Entries)
            {
                string label = feature.Id switch { "Translation" => "음성 자막", "Chat" => "채팅", "StorageOpen" => "펫 창고", _ => feature.Label };
                var toggle = Toggle(label + " 메뉴에 표시", MenuVisibility.IsVisible(feature.Id));
                toggle.Name = "Setting_" + feature.Id;
                options.Add((feature.Id, toggle));
                panel.Children.Add(Row(label, toggle));
                async void Save(object? sender, RoutedEventArgs args)
                {
                    if (updating || saving) return;
                    saving = true; foreach (var item in options) item.Toggle.IsEnabled = false; reset.IsEnabled = false;
                    Saving();
                    try { await MenuVisibility.SetVisibleAsync(feature.Id, toggle.IsChecked == true); Saved(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { updating = true; toggle.IsChecked = MenuVisibility.IsVisible(feature.Id); updating = false; SaveFailed(e.Message); }
                    finally { saving = false; foreach (var item in options) item.Toggle.IsEnabled = true; reset.IsEnabled = true; }
                }
                toggle.Checked += Save; toggle.Unchecked += Save;
            }
        }
        void Sync() { updating = true; foreach (var item in options) item.Toggle.IsChecked = MenuVisibility.IsVisible(item.Id); updating = false; }
        MenuVisibility.Changed += Sync;
        leavePage = () => MenuVisibility.Changed -= Sync;
        reset.Click += async (_, _) =>
        {
            if (saving) return;
            saving = true; reset.IsEnabled = false; foreach (var item in options) item.Toggle.IsEnabled = false;
            Saving();
            try { await MenuVisibility.ShowAllAsync(); Saved("모두 표시 · 저장됨"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveFailed(e.Message); }
            finally { saving = false; reset.IsEnabled = true; foreach (var item in options) item.Toggle.IsEnabled = true; }
        };
        return panel;
    }

    // ---- 캐릭터·집중 --------------------------------------------------------------------------------------

    private FrameworkElement CharacterPage()
    {
        var panel = new StackPanel();
        // '집중 모드' (was a button at the bottom of the old window): same toggle on the character.
        var focus = Toggle("집중 모드", character.Mode == Character.CompanionMode.Focus);
        void SetFocus(bool on)
        {
            if ((character.Mode == Character.CompanionMode.Focus) != on) character.ToggleMode(Character.CompanionMode.Focus);
            SetStatus(StatusKind.Info, character.Mode == Character.CompanionMode.Focus ? "집중 모드 켜짐" : "집중 모드 꺼짐");
        }
        focus.Checked += (_, _) => SetFocus(true);
        focus.Unchecked += (_, _) => SetFocus(false);
        panel.Children.Add(Row("집중 모드", focus, sub: "자동 배회와 알림 잠시 멈춤", help: "자동 배회와 알림 잠시 멈춤"));
        var effects = Toggle("펫 창고 반응 표시", character.StorageEffectsEnabled);
        effects.Name = "StorageEffects";
        effects.Checked += (_, _) => character.SetStorageEffectsEnabled(true);
        effects.Unchecked += (_, _) => character.SetStorageEffectsEnabled(false);
        panel.Children.Add(Row("펫 창고 반응 표시", effects, sub: "이번 실행에 적용"));

        // duck-motion §8: a short sound only for the timer end and calendar reminders; never in focus mode.
        var prefs = Character.DuckSound.Preferences;
        var sound = Toggle("알림음", prefs.Enabled);
        sound.Name = "DuckSound";
        int[] levels = [Character.DuckSound.Low, Character.DuckSound.Medium, Character.DuckSound.High];
        var volume = new ComboBox { Width = 90, ItemsSource = new[] { "작게", "보통", "크게" },
            SelectedIndex = Math.Max(0, Array.IndexOf(levels, prefs.Volume)), IsEnabled = prefs.Enabled };
        volume.SetResourceReference(StyleProperty, "Ui.Select");
        AutomationProperties.SetName(volume, "알림음 크기");
        var listen = SmallButton("들어 보기", "play");
        listen.Margin = new Thickness(0, 0, 8, 0);
        listen.Click += (_, _) => Character.DuckSound.Play(Character.DuckReaction.TimerDone, force: true);
        bool savingSound = false;
        async Task SaveSound()
        {
            if (savingSound) return;
            var next = new Character.DuckSoundPreferences(sound.IsChecked == true, levels[Math.Max(0, volume.SelectedIndex)]);
            if (next == Character.DuckSound.Preferences) return;
            savingSound = true; Saving();
            try { await Character.DuckSound.SaveAsync(next); Saved(next.Enabled ? "알림음 켜짐" : "알림음 꺼짐"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SaveFailed(e.Message); }
            finally { savingSound = false; volume.IsEnabled = sound.IsChecked == true; }
        }
        sound.Checked += async (_, _) => await SaveSound();
        sound.Unchecked += async (_, _) => await SaveSound();
        volume.SelectionChanged += async (_, _) => await SaveSound();
        panel.Children.Add(Row("알림음", sound, sub: "타이머 종료 · 일정 알림만 · 집중 모드에서는 소리 없음"));
        var volumeLine = new StackPanel { Orientation = Orientation.Horizontal };
        volumeLine.Children.Add(listen);
        volumeLine.Children.Add(volume);
        panel.Children.Add(Row("알림음 크기", volumeLine));
        panel.Children.Add(Note("캐릭터 클릭으로 인사 · 방향키로 직접 이동 · Esc로 끝", 12));
        return panel;
    }

    // ---- 캘린더 (moved from 모양) --------------------------------------------------------------------------

    private FrameworkElement CalendarPage()
    {
        var panel = new StackPanel();
        var toggle = Toggle("한국 공휴일 표시", true);
        toggle.Name = "CalendarHolidays"; toggle.IsEnabled = false;
        panel.Children.Add(Row("한국 공휴일 표시", toggle, sub: "캘린더 · 타임라인에 공휴일 이름 표시"));
        var store = new Features.Calendar.CalendarSettingsStore();
        bool updating = false;
        toggle.Loaded += async (_, _) =>
        {
            try { updating = true; toggle.IsChecked = (await store.LoadAsync()).ShowKoreanHolidays; }
            catch { SetStatus(StatusKind.Warning, "공휴일 설정 읽기 실패 · 기본값 사용"); }
            finally { updating = false; toggle.IsEnabled = true; }
        };
        async void Save(object? sender, RoutedEventArgs args)
        {
            if (updating) return;
            bool enabled = toggle.IsChecked == true; toggle.IsEnabled = false;
            Saving();
            try { await store.SaveAsync(new Features.Calendar.CalendarPreferences(enabled)); Saved(); }
            catch (Exception e) { updating = true; toggle.IsChecked = !enabled; updating = false; SaveFailed(e.Message); }
            finally { toggle.IsEnabled = true; }
        }
        toggle.Checked += Save; toggle.Unchecked += Save;
        return panel;
    }

    // ---- 날씨 안내 (same service and store as the weather window) ----------------------------------------

    private FrameworkElement WeatherPage()
    {
        var panel = new StackPanel();
        var service = (Application.Current as App)?.Weather;
        if (service is null) { panel.Children.Add(Note("날씨 기능 준비 안 됨", 0)); return panel; }
        var region = new ComboBox { Width = 120, ItemsSource = Features.Weather.WeatherRegion.All.Select(x => x.Id).ToArray(), IsEnabled = false };
        region.SetResourceReference(StyleProperty, "Ui.Select");
        AutomationProperties.SetName(region, "날씨 지역");
        var daily = Toggle("매일 날씨 안내", false); daily.IsEnabled = false;
        var time = new TextBox { Width = 80, MaxLength = 5, IsEnabled = false, FontFamily = AppTheme.PixelMonoFont };
        time.SetResourceReference(StyleProperty, "Ui.Input");
        AutomationProperties.SetName(time, "매일 안내 시각 HH:mm");
        panel.Children.Add(Row("지역", region, sub: "선택 지역 대표 지점의 기상청 단기예보"));
        panel.Children.Add(Row("매일 안내", daily, sub: "정한 시각에 오리가 오늘 날씨 안내"));
        panel.Children.Add(Row("안내 시각", time, sub: "24시간 · HH:mm"));
        panel.Children.Add(Note("앱 실행 중 · 숨김·집중 중에는 보류", 12));
        bool updating = true, saving = false;
        void Fill()
        {
            updating = true;
            region.SelectedItem = service.Preferences.Region; daily.IsChecked = service.Preferences.Daily; time.Text = service.Preferences.Time;
            updating = false;
        }
        panel.Loaded += async (_, _) =>
        {
            await service.Ready;
            Fill();
            region.IsEnabled = daily.IsEnabled = time.IsEnabled = true;
        };
        async Task Save()
        {
            if (updating || saving) return;
            string chosenRegion = region.SelectedItem as string ?? "", chosenTime = time.Text.Trim();
            bool chosenDaily = daily.IsChecked == true;
            var p = service.Preferences;
            if (p.Region == chosenRegion && p.Daily == chosenDaily && p.Time == chosenTime) return;
            saving = true; Saving();
            try
            {
                bool valid = new Features.Weather.WeatherPreferences(chosenRegion, chosenDaily, chosenTime, chosenDaily ? DateTimeOffset.Now : null).Valid;
                if (await service.SavePreferencesAsync(chosenRegion, chosenDaily, chosenTime))
                    Saved(chosenDaily ? "저장됨 · 시각이 지났으면 내일부터" : "저장됨");
                else if (!valid) SetStatus(StatusKind.Error, "지역·안내 시각(HH:mm) 확인 · 이전 설정 유지");
                else SaveFailed(service.Message);
            }
            finally { saving = false; Fill(); }
        }
        region.SelectionChanged += async (_, _) => await Save();
        daily.Checked += async (_, _) => await Save();
        daily.Unchecked += async (_, _) => await Save();
        time.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await Save(); } };
        time.LostKeyboardFocus += async (_, _) => await Save();
        return panel;
    }

    // ---- 음성 자막 (model file, as in the subtitle window) ------------------------------------------------

    private FrameworkElement SubtitlesPage()
    {
        var panel = new StackPanel();
        string path = FeatureCatalog.Subtitle?.ModelPath ?? SpeechService.PreferredModelPath ?? SpeechService.DefaultModelPath;
        bool exists;
        try { exists = new FileInfo(path) is { Exists: true, Length: > 0 }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { exists = false; }
        var choose = SmallButton("모델 파일 선택", "folder-open");
        var pathText = Mono(path);
        pathText.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(Row("Whisper 모델 파일", choose, subElement: pathText));
        panel.Children.Add(Row("모델 상태", Mono(exists ? "있음" : "없음", exists ? "Theme.success" : "Theme.warning")));
        panel.Children.Add(Note("고른 파일은 이번 실행 동안 사용 · 자막 듣는 중에는 바꿀 수 없음", 12));
        choose.Click += async (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "음성 인식 모델 선택", Filter = "Whisper 모델 (*.bin)|*.bin", CheckFileExists = true, Multiselect = false };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                if (FeatureCatalog.Subtitle is { } window && !await window.UseModelAsync(dialog.FileName))
                { SetStatus(StatusKind.Warning, "자막 듣는 중 · 중지 후 선택"); return; }
                SpeechService.PreferredModelPath = Path.GetFullPath(dialog.FileName);
                page.Content = SubtitlesPage();
                Saved("모델 파일 바뀜 · 이번 실행 동안");
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException) { SetStatus(StatusKind.Error, "모델 경로 확인 실패 · 다시 선택", tip: e.Message); }
        };
        return panel;
    }

    // ---- AI 사용 ----------------------------------------------------------------------------------------

    private FrameworkElement AiPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(Section("AI 사용"));
        var now = DateTimeOffset.UtcNow;
        // 회의록: same numbers as the 회의록 tool row (ledger + RecordingAiPolicy).
        var recordingUsage = Mono("확인 중");
        bool recordingEnded = now >= RecordingAiPolicy.ExpiresAt;
        panel.Children.Add(Row("회의록 전사·요약", recordingEnded ? new StatusLine { Kind = StatusKind.Info, Text = "사용 기간 끝남" } : recordingUsage,
            sub: $"{RecordingAiPolicy.LastDay.ToLocalTime():M월 d일}까지 · OpenAI {RecordingAiPolicy.AudioModel}, {RecordingAiPolicy.SummaryModel}"));
        if (!recordingEnded)
            panel.Loaded += async (_, _) =>
            {
                try
                {
                    var used = await RecordingAiUsage.ReadAsync();
                    recordingUsage.Text = $"{used.Requests} / {RecordingAiPolicy.RequestLimit}회 · {RecordingAiUsage.Dollars(used.MicroUsd)} / {RecordingAiUsage.Dollars(RecordingAiPolicy.TotalMicroUsd)}";
                }
                catch (Exception e) { System.Diagnostics.Trace.WriteLine("AI usage read failed: " + e); recordingUsage.Text = "AI 사용량 확인 불가"; }
            };
        // 채팅 AI 초안: the chat trial grant (TaskAiContract); it ends at 00:00 KST of that day.
        bool chatEnded = now >= TaskAiContract.ExpiresAt;
        string chatDay = TaskAiContract.ExpiresAt.ToOffset(TimeSpan.FromHours(9)).ToString("M월 d일", CultureInfo.InvariantCulture);
        panel.Children.Add(Row("채팅 AI 초안", chatEnded ? new StatusLine { Kind = StatusKind.Info, Text = "사용 기간 끝남" } : Mono("사용 가능"),
            sub: chatEnded ? chatDay + "에 끝남" : chatDay + " 0시까지"));
        // API key: presence of the relay's key file only (never opened or shown).
        bool key = RecordingAiUsage.KeyConfigured;
        panel.Children.Add(Row("API 키", Mono(key ? "설정됨" : "없음", key ? "Theme.success" : "Theme.muted"), sub: "변경은 scripts/set-ai-key.ps1", help: "키 값과 파일 내용은 읽지 않고 있는지만 확인"));
        var history = SmallButton("기록 보기");
        history.Click += async (_, _) => await ShowUsageHistoryAsync();
        panel.Children.Add(Row("사용 기록", history, sub: "회의록 AI 요청 · 최근 90일"));
        return panel;
    }

    // '기록 보기' (decision): a short list in a dialog — time · kind · settled cost — instead of opening the relay
    // folder, which also holds the key files.
    private async Task ShowUsageHistoryAsync()
    {
        try
        {
            var rows = await RecordingAiUsage.EntriesAsync();
            string text = rows.Length == 0 ? "사용 기록 없음" : $"AI 사용 {rows.Length}건\n" + string.Join("\n", rows.Take(30).Select(x =>
                $"{x.IssuedAt.ToLocalTime():MM.dd HH:mm} · {(x.Operation == "recording.summary" ? "요약" : x.Operation == "recording.transcribe" ? "전사" : x.Operation)} · " +
                (x.SettledMicroUsd is long settled ? RecordingAiUsage.Dollars(settled, "0.0000") : "정산 전 " + RecordingAiUsage.Dollars(x.ReservedMicroUsd, "0.0000"))))
                + (rows.Length > 30 ? $"\n외 {rows.Length - 30}개" : "");
            ProductDialog.Show(this, text, "AI 사용 기록");
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine("AI usage list failed: " + e); SetStatus(StatusKind.Error, "사용 기록 읽기 실패", tip: e.Message); }
    }

    // ---- 정보 --------------------------------------------------------------------------------------------

    private FrameworkElement AboutPage()
    {
        var panel = new StackPanel();
        var version = typeof(SettingsWindow).Assembly.GetName().Version;
        panel.Children.Add(Row("Desktop Agent", Mono(version is null ? "-" : $"{version.Major}.{version.Minor}.{version.Build}"), sub: "앱 이름 · 버전"));
        panel.Children.Add(Section("라이선스", 14));
        foreach (var (name, sub, file) in new[] {
            ("Hada Sans", "본문 글꼴 · SIL OFL 1.1", @"Assets\Fonts\LICENSE-HadaSans.txt"),
            ("Galmuri", "제목 · 숫자 글꼴 · SIL OFL 1.1", @"Assets\Fonts\LICENSE-Galmuri.txt"),
            ("Pretendard", "대체 글꼴 · SIL OFL 1.1", @"Assets\Fonts\LICENSE-Pretendard.txt"),
            ("Lucide", "아이콘 · ISC", @"Assets\Icons\LICENSE-Lucide.txt") })
        {
            var view = SmallButton("라이선스 보기");
            view.Click += (_, _) => OpenPath(Path.Combine(AppContext.BaseDirectory, file), "라이선스 파일 열기 실패");
            panel.Children.Add(Row(name, view, sub: sub));
        }
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent");
        var open = SmallButton("데이터 폴더 열기", "folder-open");
        open.Click += (_, _) => OpenPath(data, "데이터 폴더 열기 실패");
        var where = Mono(data); where.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(Section("데이터", 14));
        panel.Children.Add(Row("데이터 폴더", open, subElement: where));
        return panel;
    }

    private void OpenPath(string path, string failure)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) { SetStatus(StatusKind.Warning, "파일·폴더 없음", tip: path); return; }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { SetStatus(StatusKind.Error, failure, tip: e.Message); }
    }
}
