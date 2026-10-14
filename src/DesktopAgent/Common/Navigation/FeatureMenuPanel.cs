using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Character;

namespace DesktopAgent.Common.Navigation;

internal sealed class FeatureMenuPanel : Border
{
    private readonly Window owner;
    private readonly List<string> names = new();
    private readonly StackPanel items = new();
    private readonly TextBlock heading = new();
    private readonly Button back;

    public FeatureMenuPanel(Window owner, Action goBack)
    {
        this.owner = owner;
        Background = UiSkin.Surface;
        BorderBrush = UiSkin.Foreground;
        BorderThickness = new Thickness(3);
        Padding = new Thickness(12);
        var grid = new DockPanel();
        Child = grid;
        back = MakeButton("MenuBack", "‹ 뒤로", goBack);
        DockPanel.SetDock(back, Dock.Top);
        grid.Children.Add(back);
        heading.Foreground = UiSkin.Foreground;
        heading.FontSize = 17;
        heading.FontWeight = FontWeights.Bold;
        heading.Margin = new Thickness(3, 8, 0, 12);
        DockPanel.SetDock(heading, Dock.Top);
        grid.Children.Add(heading);
        grid.Children.Add(new ScrollViewer { Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
    }

    public void ShowGroup(FeatureGroup group, Action close)
    {
        Reset(group.Label);
        foreach (var feature in group.Entries) AddFeature(feature, close);
        Note("준비 중 기능은 아직 실행할 수 없습니다.");
        back.Focus();
    }

    public void ShowCharacter(CharacterWindow character, Action close)
    {
        Reset("캐릭터 · 동반 모드");
        Add("WatchMode", (character.Mode == CompanionMode.WatchTogether ? "✓ " : "") + "같이 보기 (기존)",
            () => { character.ToggleMode(CompanionMode.WatchTogether); close(); });
        Add("FocusMode", (character.Mode == CompanionMode.Focus ? "✓ " : "") + "집중",
            () => { character.ToggleMode(CompanionMode.Focus); close(); });
        Note("선택한 모드를 다시 누르면 기본 모드로 돌아갑니다. 기존 같이 보기는 영상 수집 없이 조용히 함께 있는 모드입니다.");
        AddFeature(FeatureCatalog.CharacterInteraction, close);
        Note("개별 연출 끄기 · 준비 중. 숨김은 실행 취소나 앱 종료와 다릅니다.");
        back.Focus();
    }

    private void Reset(string title)
    {
        foreach (var name in names) owner.UnregisterName(name);
        names.Clear();
        items.Children.Clear();
        heading.Text = title;
    }

    private void AddFeature(FeatureEntry feature, Action close)
    {
        var button = Add("Feature_" + feature.Id, feature.CanOpen ? feature.Label : feature.Label + " · " + feature.Status,
            () => { if (feature.CanOpen) { close(); feature.Open!(); } });
        button.IsEnabled = feature.CanOpen;
        button.ToolTip = feature.Label + " · " + feature.Status;
    }

    private Button Add(string name, string label, Action action)
    {
        var button = MakeButton(name, label, action);
        owner.RegisterName(name, button);
        names.Add(name);
        items.Children.Add(button);
        return button;
    }

    private static Button MakeButton(string name, string label, Action action)
    {
        var button = UiSkin.Button(label, 220, 44);
        button.Name = name;
        button.Width = double.NaN;
        button.Margin = new Thickness(0, 0, 0, 6);
        button.FontFamily = new FontFamily("Malgun Gothic");
        button.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    private void Note(string text) => items.Children.Add(new TextBlock { Text = text,
        TextWrapping = TextWrapping.Wrap, Foreground = UiSkin.Foreground, FontSize = 12,
        Margin = new Thickness(2, 8, 2, 12) });

    public void RegisterBack() => owner.RegisterName("MenuBack", back);
}
