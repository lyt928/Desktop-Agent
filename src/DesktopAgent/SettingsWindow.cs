using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent;

public sealed class SettingsWindow : Window
{
    public SettingsWindow(CharacterWindow character, Action exit)
    {
        NameScope.SetNameScope(this, new NameScope());
        Title = "설정";
        Width = Math.Min(720, SystemParameters.WorkArea.Width);
        Height = Math.Min(600, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = UiSkin.Surface;
        Foreground = UiSkin.Foreground;
        FontFamily = new FontFamily("Malgun Gothic");
        ShowInTaskbar = false;
        Topmost = true;
        var grid = new DockPanel { Margin = new Thickness(18) };
        Content = new Border { BorderBrush = UiSkin.Foreground, BorderThickness = new Thickness(3), Child = grid };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(header, Dock.Top);
        grid.Children.Add(header);
        var close = AddButton("CloseSettings", "닫기", Close);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var title = new TextBlock { Text = "설정 · 기능 준비 상태", FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        title.MouseLeftButtonDown += (_, _) => DragMove();
        header.Children.Add(title);
        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        grid.Children.Add(footer);
        var quiet = AddButton("Quiet", "", () => { });
        void RefreshQuiet() { quiet.Content = character.DoNotDisturb ? "✓ 방해 금지" : "방해 금지";
            UiSkin.SetSelected(quiet, character.DoNotDisturb); }
        quiet.Click += (_, _) => { character.ToggleDoNotDisturb(); RefreshQuiet(); };
        RefreshQuiet();
        footer.Children.Add(quiet);
        footer.Children.Add(AddButton("ExitApp", "앱 종료", () => { Close(); exit(); }));
        var list = new StackPanel();
        grid.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        list.Children.Add(Note("미구현 기능은 준비 중으로 표시됩니다. 메뉴를 여는 것만으로 녹음·영상 수집·외부 연결을 시작하지 않습니다."));
        foreach (var group in FeatureCatalog.Groups)
        {
            list.Children.Add(new TextBlock { Text = group.Label, FontSize = 17, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 14, 0, 8) });
            foreach (var feature in group.Entries) AddFeature(feature);
        }
        list.Children.Add(new TextBlock { Text = "캐릭터", FontSize = 17, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 14, 0, 8) });
        AddFeature(FeatureCatalog.CharacterInteraction);
        var storageEffects = new CheckBox { Name = "StorageEffects", Content = "펫 창고 반응 표시 (이번 실행)",
            IsChecked = character.StorageEffectsEnabled, Margin = new Thickness(0, 8, 0, 8) };
        RegisterName("StorageEffects", storageEffects);
        storageEffects.Checked += (_, _) => character.SetStorageEffectsEnabled(true);
        storageEffects.Unchecked += (_, _) => character.SetStorageEffectsEnabled(false);
        list.Children.Add(storageEffects);
        list.Children.Add(Note("작업 속도 · 개별 배회/연출 설정 · 준비 중\n메뉴 표시 방식은 원형·세로 메뉴의 전환 버튼에서 변경합니다.\n숨김은 작업 취소나 앱 종료와 다릅니다."));
        void AddFeature(FeatureEntry feature)
        {
            var row = new Border { BorderBrush = UiSkin.Foreground, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(6, 9, 6, 9), Child = new TextBlock { Name = "Setting_" + feature.Id,
                    Text = feature.Label + " · " + feature.Status, TextWrapping = TextWrapping.Wrap } };
            RegisterName("Setting_" + feature.Id, row.Child);
            list.Children.Add(row);
        }
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) => character.SetMenuOpen(false);
        Loaded += (_, _) => close.Focus();
        this.character = character;
    }

    private readonly CharacterWindow character;
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        FontSize = 12, Margin = new Thickness(0, 4, 0, 8) };
    private Button AddButton(string name, string label, Action action)
    {
        var button = UiSkin.Button(label, 140, 40);
        button.Name = name;
        button.Margin = new Thickness(0, 0, 8, 0);
        button.Click += (_, _) => action();
        RegisterName(name, button);
        return button;
    }
    public void Open() { character.SetMenuOpen(true); Show(); Activate(); }
}
