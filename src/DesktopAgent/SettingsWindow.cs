using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent;

public sealed class SettingsWindow : DesktopAgent.Appearance.ProductWindow
{
    public SettingsWindow(CharacterWindow character, Action exit)
    {
        NameScope.SetNameScope(this, new NameScope());
        Headerless = true;
        Title = "설정";
        Width = Math.Min(520, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = DesktopAgent.Appearance.ThemeControls.Surface;
        Foreground = DesktopAgent.Appearance.ThemeControls.Foreground;
        FontFamily = DesktopAgent.Appearance.AppTheme.Font;
        ShowInTaskbar = false;
        Topmost = true;
        var grid = new DockPanel { Margin = new Thickness(18) };
        Content = new Border { BorderBrush = Appearance.AppTheme.Brush("edge"), BorderThickness = new Thickness(3), Child = grid };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(header, Dock.Top);
        grid.Children.Add(header);
        var close = AddButton("CloseSettings", "닫기", Close);
        close.Width=36;close.Height=34;close.Content=Appearance.ProductWindow.DrawIcon("M 4,4 L 16,16 M 16,4 L 4,16");
        System.Windows.Automation.AutomationProperties.SetName(close,"닫기");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var title = new TextBlock { Text = "설정", FontSize = 21, FontWeight=FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.MouseLeftButtonDown += (_, _) => DragMove();
        header.Children.Add(title);
        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        grid.Children.Add(footer);
        var focus = AddButton("Focus", "", () => { });
        void RefreshFocus() { focus.Content = character.Mode == Character.CompanionMode.Focus ? "✓ 집중 모드" : "집중 모드";
            DesktopAgent.Appearance.ThemeControls.SetSelected(focus, character.Mode == Character.CompanionMode.Focus); }
        focus.Click += (_, _) => { character.ToggleMode(Character.CompanionMode.Focus); RefreshFocus(); };
        RefreshFocus();
        footer.Children.Add(focus);
        footer.Children.Add(AddButton("ExitApp", "앱 종료", () => { Close(); exit(); }));
        var list = new StackPanel();
        grid.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        AddThemes(list);
        list.Children.Add(Note("미구현 기능은 준비 중으로 표시됩니다. 메뉴를 여는 것만으로 녹음·영상 수집·외부 연결을 시작하지 않습니다."));
        foreach (var group in FeatureCatalog.Groups)
        {
            list.Children.Add(new TextBlock { Text = group.Label, FontSize = 17, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 14, 0, 8) });
            foreach (var feature in group.Entries) AddFeature(feature);
        }
        list.Children.Add(new TextBlock { Text = "캐릭터", FontSize = 17, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 14, 0, 8) });
        var interaction = Note("직접 조작 · 클릭 인사 · Dance 사용 가능\n캐릭터 메뉴에서 직접 조작과 10초 춤을 시작합니다.\n집중 모드는 자동 배회와 알림을 잠시 멈춥니다.");
        RegisterName("Setting_CharacterInteraction", interaction);
        list.Children.Add(interaction);
        var storageEffects = new CheckBox { Name = "StorageEffects", Content = "펫 창고 반응 표시 (이번 실행)",
            IsChecked = character.StorageEffectsEnabled, Margin = new Thickness(0, 8, 0, 8) };
        RegisterName("StorageEffects", storageEffects);
        storageEffects.Checked += (_, _) => character.SetStorageEffectsEnabled(true);
        storageEffects.Unchecked += (_, _) => character.SetStorageEffectsEnabled(false);
        list.Children.Add(storageEffects);
        list.Children.Add(Note("작업 속도 · 개별 배회/연출 설정 · 준비 중\n메뉴 표시 방식은 원형·세로 메뉴의 전환 버튼에서 변경합니다.\n숨김은 작업 취소나 앱 종료와 다릅니다."));
        void AddFeature(FeatureEntry feature)
        {
            var row = new Border { BorderBrush = Appearance.AppTheme.Brush("edge"), BorderThickness = new Thickness(0, 0, 0, 1),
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

    private void AddThemes(Panel list)
    {
        list.Children.Add(new TextBlock {Text="테마",FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,6,0,8)});
        list.Children.Add(Note("선택한 색을 모든 창에 적용하고 이 PC에 저장합니다."));
        var status = new TextBlock {Text="현재 테마 · "+Appearance.AppTheme.Current.Name,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,8,0,18)};
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status,System.Windows.Automation.AutomationLiveSetting.Polite);
        var options=new System.Windows.Controls.Primitives.UniformGrid {Columns=2};list.Children.Add(options);
        var radios=new System.Collections.Generic.List<(RadioButton Radio,string Id)>();
        bool updating=false;
        foreach(var theme in Appearance.AppTheme.Palettes) {
            var content=new StackPanel();content.Children.Add(new TextBlock {Text=theme.Name,FontSize=12,Margin=new Thickness(0,0,0,6)});
            var swatches=new System.Windows.Controls.Primitives.UniformGrid {Columns=5,Height=7};content.Children.Add(swatches);
            foreach(var color in theme.Colors)swatches.Children.Add(new Border {Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color[1])),Tag="ThemeSwatch",ToolTip=color[0]+" "+color[1]});
            var radio=new RadioButton {Content=content,GroupName="AppearanceTheme",IsChecked=theme.Id==Appearance.AppTheme.Current.Id,Margin=new Thickness(0,4,10,4),Padding=new Thickness(6),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetName(radio,theme.Name);
            radios.Add((radio,theme.Id));options.Children.Add(radio);
            radio.Checked+=async(_,_)=> {
                if(updating||theme.Id==Appearance.AppTheme.Current.Id)return;
                bool restoreFocus=radio.IsKeyboardFocusWithin;
                foreach(var item in radios)item.Radio.IsEnabled=false;
                status.Text="테마를 저장하는 중…";
                try {await Appearance.AppTheme.SaveAsync(theme.Id);status.Text=theme.Name+" · 이 PC에 저장됨";}
                catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException) {
                    status.Text="테마를 저장하지 못했습니다. 저장 위치를 확인한 뒤 다시 선택해 주세요.";
                    updating=true;foreach(var item in radios)item.Radio.IsChecked=item.Id==Appearance.AppTheme.Current.Id;updating=false;
                }
                finally {foreach(var item in radios)item.Radio.IsEnabled=true;if(restoreFocus&&IsActive)radio.Focus();}
            };
        }
        void Changed() {updating=true;foreach(var item in radios)item.Radio.IsChecked=item.Id==Appearance.AppTheme.Current.Id;updating=false;status.Text=Appearance.AppTheme.Current.Name+(Appearance.AppTheme.HasSavedSelection?" · 이 PC에 저장됨":" · 기본 테마");}
        Appearance.AppTheme.Changed+=Changed;Closed+=(_,_)=>Appearance.AppTheme.Changed-=Changed;
        list.Children.Add(status);
    }

    private readonly CharacterWindow character;
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        FontSize = 12, Margin = new Thickness(0, 4, 0, 8) };
    private Button AddButton(string name, string label, Action action)
    {
        var button = DesktopAgent.Appearance.ThemeControls.Button(label, 140, 40);
        button.Name = name;
        button.Margin = new Thickness(0, 0, 8, 0);
        button.Click += (_, _) => action();
        RegisterName(name, button);
        return button;
    }
    public void Open() { character.SetMenuOpen(true); Show(); Activate(); }
}
