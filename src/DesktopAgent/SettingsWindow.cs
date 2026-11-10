using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent;

public sealed partial class SettingsWindow : DesktopAgent.Appearance.ProductWindow
{
    public SettingsWindow(CharacterWindow character, Action exit)
    {
        this.character = character;
        BuildSettings(exit);
    }
    private void AddThemes(Panel list)
    {
        list.Children.Add(new TextBlock {Text="테마",FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,6,0,8)});
        var status = Description("");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status,System.Windows.Automation.AutomationLiveSetting.Polite);
        var options=new System.Windows.Controls.Primitives.UniformGrid {Columns=2};list.Children.Add(options);
        var radios=new System.Collections.Generic.List<(RadioButton Radio,string Id)>();
        bool updating=false;
        foreach(var theme in Appearance.AppTheme.Palettes) {
            var content=new StackPanel();content.Children.Add(new TextBlock {Text=theme.Name,FontSize=12,Margin=new Thickness(0,0,0,6)});
            var swatches=new System.Windows.Controls.Primitives.UniformGrid {Columns=5,Height=7};content.Children.Add(swatches);
            foreach(var color in theme.Colors)swatches.Children.Add(new Border {Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color[1])),Tag="ThemeSwatch",ToolTip=color[0]+" "+color[1]});
            var radio=new RadioButton {Style=(Style)FindResource("SettingsThemeChoice"),Content=content,GroupName="AppearanceTheme",IsChecked=theme.Id==Appearance.AppTheme.Current.Id,Margin=new Thickness(0,4,10,4),Padding=new Thickness(6),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            System.Windows.Automation.AutomationProperties.SetName(radio,theme.Name);
            radios.Add((radio,theme.Id));options.Children.Add(radio);
            radio.Checked+=async(_,_)=> {
                if(updating||theme.Id==Appearance.AppTheme.Current.Id)return;
                bool restoreFocus=radio.IsKeyboardFocusWithin;
                foreach(var item in radios)item.Radio.IsEnabled=false;
                status.Text="저장 중…";
                try {await Appearance.AppTheme.SaveAsync(theme.Id);status.Text="저장됨";}
                catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException) {
                    status.Text="테마를 저장하지 못했습니다. 저장 위치를 확인한 뒤 다시 선택해 주세요.";
                    updating=true;foreach(var item in radios)item.Radio.IsChecked=item.Id==Appearance.AppTheme.Current.Id;updating=false;
                }
                finally {foreach(var item in radios)item.Radio.IsEnabled=true;if(restoreFocus&&IsActive)radio.Focus();}
            };
        }
        void Changed() {updating=true;foreach(var item in radios)item.Radio.IsChecked=item.Id==Appearance.AppTheme.Current.Id;updating=false;status.Text="";}
        Appearance.AppTheme.Changed+=Changed;Closed+=(_,_)=>Appearance.AppTheme.Changed-=Changed;
        list.Children.Add(status);
    }

    private readonly CharacterWindow character;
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
