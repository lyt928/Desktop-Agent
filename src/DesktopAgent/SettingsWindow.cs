using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Character;

namespace DesktopAgent;

public sealed class SettingsWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Func<bool> isLinear;
    private readonly Action<bool> setLinear;
    private readonly Action exit;

    public SettingsWindow(CharacterWindow character, Func<bool> isLinear, Action<bool> setLinear, Action exit)
    {
        this.character = character;
        this.isLinear = isLinear;
        this.setLinear = setLinear;
        this.exit = exit;
        NameScope.SetNameScope(this, new NameScope());
        Title = "오리 설정";
        Width = 318; Height = 355;
        MinWidth = Width; MinHeight = Height;
        MaxWidth = Width; MaxHeight = Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiSkin.Surface;
        Foreground = UiSkin.Foreground;
        FontFamily = new FontFamily("Consolas");
        ShowInTaskbar = false;
        Topmost = true;
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        Content = root;
        var title = new TextBlock { Text = "⚙ 오리 설정", FontSize = 18, FontWeight = FontWeights.Bold,
            Foreground = UiSkin.Foreground, Margin = new Thickness(0, 0, 0, 13) };
        root.Children.Add(title);
        Section("메뉴 방식");
        var layout = Row();
        Add("RadialLayout", "◉ 원형 메뉴", layout, () => setLinear(false));
        Add("LinearLayout", "☷ 세로 메뉴", layout, () => setLinear(true));
        Section("동반 모드");
        var modes = Row();
        Add("NormalMode", "기본", modes, () => character.SetMode(CompanionMode.Normal));
        Add("WatchMode", "같이 보기", modes, () => character.SetMode(CompanionMode.WatchTogether));
        Add("FocusMode", "집중", modes, () => character.SetMode(CompanionMode.Focus));
        Section("동작과 표시");
        var actions = Row();
        Add("Quiet", "방해 금지", actions, character.ToggleDoNotDisturb);
        Add("Visibility", "숨기기", actions, () => { if (character.IsVisible) character.Hide(); else character.Show(); });
        var other = Row();
        Add("Primary", "주 화면으로", other, () => { character.Show(); character.ReturnToPrimaryScreen(); });
        Add("ExitApp", "앱 종료", other, () => { Close(); exit(); });
        Refresh();

        void Section(string label)
        {
            root.Children.Add(new TextBlock { Text = label, Foreground = UiSkin.Foreground,
                FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 9, 0, 5) });
        }
        StackPanel Row()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            root.Children.Add(row);
            return row;
        }
        void Add(string name, string label, StackPanel row, Action action)
        {
            var width = name is "NormalMode" or "WatchMode" or "FocusMode" ? 87 : 132;
            var button = UiSkin.Button(label, width, 39);
            button.Name = name;
            button.Margin = new Thickness(0, 0, 5, 0);
            button.Click += (_, _) => { action(); if (IsVisible) Refresh(); };
            row.Children.Add(button);
            RegisterName(name, button);
        }
        Closed += (_, _) => character.SetMenuOpen(false);
    }

    private void Refresh()
    {
        UiSkin.SetSelected((Button)FindName("RadialLayout"), !isLinear());
        UiSkin.SetSelected((Button)FindName("LinearLayout"), isLinear());
        UiSkin.SetSelected((Button)FindName("NormalMode"), character.Mode == CompanionMode.Normal);
        UiSkin.SetSelected((Button)FindName("WatchMode"), character.Mode == CompanionMode.WatchTogether);
        UiSkin.SetSelected((Button)FindName("FocusMode"), character.Mode == CompanionMode.Focus);
        UiSkin.SetSelected((Button)FindName("Quiet"), character.DoNotDisturb);
        ((Button)FindName("RadialLayout")).Content = UiSkin.IconLabel("icon-to-ring-mask.png",
            isLinear() ? "원형 메뉴" : "✓ 원형 메뉴", !isLinear());
        ((Button)FindName("LinearLayout")).Content = UiSkin.IconLabel("icon-to-list-mask.png",
            isLinear() ? "✓ 세로 메뉴" : "세로 메뉴", isLinear());
        Label("NormalMode", character.Mode == CompanionMode.Normal ? "✓ 기본" : "기본");
        Label("WatchMode", character.Mode == CompanionMode.WatchTogether ? "✓ 같이 보기" : "같이 보기");
        Label("FocusMode", character.Mode == CompanionMode.Focus ? "✓ 집중" : "집중");
        Label("Quiet", character.DoNotDisturb ? "✓ 방해 금지" : "방해 금지");
        Label("Visibility", character.IsVisible ? "숨기기" : "다시 표시");
    }

    private void Label(string name, string value) => ((Button)FindName(name)).Content = value;
    public void Open() { character.SetMenuOpen(true); Show(); Activate(); }
}
