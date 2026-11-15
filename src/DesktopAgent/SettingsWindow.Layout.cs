using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent;

public sealed partial class SettingsWindow
{
    private void BuildSettings(Action exit)
    {
        NameScope.SetNameScope(this, new NameScope());
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/DesktopAgent;component/SettingsStyles.xaml", UriKind.Relative) });
        Headerless = true; Title = "설정";
        Width = Math.Min(560, SystemParameters.WorkArea.Width); Height = Math.Min(760, SystemParameters.WorkArea.Height);
        MinWidth = 380; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        var root = new DockPanel { Margin = new Thickness(26, 22, 26, 22), LastChildFill = true }; Content = root;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20) }; DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var close = AddButton("CloseSettings", "닫기", Close);close.Width = 34;close.Height = 34;close.Margin = new Thickness(12, 0, 0, 0);
        close.Content = ProductWindow.DrawIcon("M 4,4 L 16,16 M 16,4 L 4,16");AutomationProperties.SetName(close, "닫기");DockPanel.SetDock(close, Dock.Right);header.Children.Add(close);
        header.Children.Add(Heading("설정", 27));
        header.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is TextBlock) DragMove(); };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        DockPanel.SetDock(navigation, Dock.Top);root.Children.Add(navigation);
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };DockPanel.SetDock(footer, Dock.Bottom);root.Children.Add(footer);
        var quit = AddButton("ExitApp", "앱 종료", () => { Close();exit(); });quit.Width = 96;quit.Margin = new Thickness(0);DockPanel.SetDock(quit, Dock.Right);footer.Children.Add(quit);
        var focus = AddButton("Focus", "집중 모드", () => { });focus.Width = 132;footer.Children.Add(focus);
        void RefreshFocus(){focus.Content=character.Mode==Character.CompanionMode.Focus?"집중 모드 켜짐":"집중 모드";ThemeControls.SetSelected(focus,character.Mode==Character.CompanionMode.Focus);}
        focus.Click += (_, _) => {character.ToggleMode(Character.CompanionMode.Focus);RefreshFocus();};RefreshFocus();
        var pages = new Grid();root.Children.Add(pages);
        var appearance = new StackPanel();AddThemePreview(appearance);AddThemes(appearance);AddCalendarSettings(appearance);
        var menus = new StackPanel();AddMenuSettings(menus);
        var companion = new StackPanel();companion.Children.Add(Heading("캐릭터와 집중", 21));
        AutomationProperties.SetHelpText(companion, "캐릭터 클릭으로 인사, 방향키로 직접 이동, Esc로 종료합니다.");
        var effects = new CheckBox { Name = "StorageEffects", IsChecked = character.StorageEffectsEnabled, Style = (Style)FindResource("SettingsSwitch") };
        RegisterName("StorageEffects", effects);AutomationProperties.SetName(effects,"펫 창고 반응 표시");
        effects.Checked += (_,_) => character.SetStorageEffectsEnabled(true);effects.Unchecked += (_,_) => character.SetStorageEffectsEnabled(false);
        AutomationProperties.SetHelpText(effects, "이번 실행에 적용됩니다.");
        AutomationProperties.SetHelpText(focus, "자동 배회와 알림을 잠시 멈춥니다.");
        companion.Children.Add(SwitchRow("펫 창고 반응 표시", effects));
        var tabs = new List<(Button Button, ScrollViewer Page)>();
        foreach (var (id, title, body) in new[] { ("Appearance", "모양", appearance), ("Menus", "메뉴 표시", menus), ("Character", "캐릭터", companion) })
        {
            var page = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
            pages.Children.Add(page);
            var button = AddButton("SettingsTab_"+id, title, () => { });button.Width = id=="Menus"?112:88;button.Height=38;navigation.Children.Add(button);tabs.Add((button,page));
            button.Click += (_, _) => { foreach(var tab in tabs){bool selected=ReferenceEquals(tab.Button,button);tab.Page.Visibility=selected?Visibility.Visible:Visibility.Collapsed;ThemeControls.SetSelected(tab.Button,selected);} };
        }
        tabs[0].Page.Visibility=Visibility.Visible;ThemeControls.SetSelected(tabs[0].Button,true);
        PreviewKeyDown += (_, e) => {if(e.Key==Key.Escape){e.Handled=true;Close();}};
        Closed += (_,_) => character.SetMenuOpen(false);Loaded += (_,_) => close.Focus();
    }

    // 7-1c: the Korean holiday switch moved here from the calendar tab (모양 page: it only changes what the calendar shows).
    // Saved with CalendarSettingsStore as before; an open calendar applies it at once (CalendarSettingsStore.Changed).
    private void AddCalendarSettings(Panel parent)
    {
        parent.Children.Add(new TextBlock {Text="캘린더",FontSize=15,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,18,0,0)});
        var toggle=new CheckBox {Name="CalendarHolidays",Style=(Style)FindResource("SettingsSwitch"),IsChecked=true,IsEnabled=false};
        RegisterName(toggle.Name,toggle);AutomationProperties.SetName(toggle,"한국 공휴일 표시");
        parent.Children.Add(SwitchRow("한국 공휴일 표시",toggle));
        var notice=Description("");AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);parent.Children.Add(notice);
        var store=new Features.Calendar.CalendarSettingsStore();bool updating=false;
        Loaded+=async(_,_)=>{
            try {updating=true;toggle.IsChecked=(await store.LoadAsync()).ShowKoreanHolidays;}
            catch {notice.Text="공휴일 설정을 읽지 못함 · 기본값 사용";}
            finally {updating=false;toggle.IsEnabled=true;}
        };
        async void Save(object? sender,RoutedEventArgs args)
        {
            if(updating)return;bool enabled=toggle.IsChecked==true;toggle.IsEnabled=false;
            try {await store.SaveAsync(new Features.Calendar.CalendarPreferences(enabled));notice.Text="";}
            catch {updating=true;toggle.IsChecked=!enabled;updating=false;notice.Text="공휴일 설정 저장 실패 · 이전 설정 유지";}
            finally {toggle.IsEnabled=true;}
        }
        toggle.Checked+=Save;toggle.Unchecked+=Save;
    }

    private static TextBlock Heading(string text, double size) => new() {Text=text,FontSize=size,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6),TextWrapping=TextWrapping.Wrap};
    private static TextBlock Description(string text)
    {
        var block=new TextBlock {Text=text,FontSize=12,LineHeight=19,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,14)};
        block.SetResourceReference(TextBlock.ForegroundProperty,"Theme.muted");
        var style = new Style(typeof(TextBlock));
        var empty = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(TextBlock.Text)) { RelativeSource = System.Windows.Data.RelativeSource.Self }, Value = "" };
        empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));style.Triggers.Add(empty);block.Style=style;
        return block;
    }
    private static FrameworkElement SwitchRow(string title, CheckBox toggle)
    {
        var row=new DockPanel {LastChildFill=true};DockPanel.SetDock(toggle,Dock.Right);toggle.VerticalAlignment=VerticalAlignment.Center;toggle.Margin=new Thickness(14,0,0,0);row.Children.Add(toggle);
        var label=new StackPanel {VerticalAlignment=VerticalAlignment.Center};label.Children.Add(new TextBlock {Text=title,FontSize=14,TextWrapping=TextWrapping.Wrap});
        row.Children.Add(label);
        var frame=new Border {Child=row,Padding=new Thickness(0,12,0,12),BorderThickness=new Thickness(0,0,0,1)};frame.SetResourceReference(Border.BorderBrushProperty,"Theme.rule");return frame;
    }
    private void AddMenuSettings(Panel parent)
    {
        parent.Children.Add(Heading("메뉴 표시",21));
        var notice=Description(MenuVisibility.LoadError??"");AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
        parent.Children.Add(notice);
        var options=new List<(string Id,CheckBox Toggle)>();bool updating=false,saving=false;
        var reset=AddButton("ShowAllMenuItems","모두 표시",()=>{});reset.Width=112;reset.Margin=new Thickness(0,0,0,12);parent.Children.Add(reset);
        foreach(var group in FeatureCatalog.Groups)
        {
            var heading=Heading(group.Label,15);heading.Margin=new Thickness(0,18,0,3);parent.Children.Add(heading);
            foreach(var feature in group.Entries)
            {
                var toggle=new CheckBox {Name="Setting_"+feature.Id,Style=(Style)FindResource("SettingsSwitch"),IsChecked=MenuVisibility.IsVisible(feature.Id)};
                RegisterName(toggle.Name,toggle);AutomationProperties.SetName(toggle,feature.Label+" 메뉴에 표시");options.Add((feature.Id,toggle));
                string label=feature.Id switch {"Translation"=>"음성 자막","Chat"=>"채팅","StorageOpen"=>"펫 창고",_=>feature.Label};
                parent.Children.Add(SwitchRow(label,toggle));
                async void Save(object? sender,RoutedEventArgs args)
                {
                    if(updating||saving)return;saving=true;foreach(var item in options)item.Toggle.IsEnabled=false;reset.IsEnabled=false;
                    notice.Text="저장 중…";
                    try {await MenuVisibility.SetVisibleAsync(feature.Id,toggle.IsChecked==true);notice.Text="저장됨";}
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){updating=true;toggle.IsChecked=MenuVisibility.IsVisible(feature.Id);updating=false;notice.Text="설정을 저장하지 못했습니다. 기존 표시 상태를 유지했습니다.";}
                    finally {saving=false;foreach(var item in options)item.Toggle.IsEnabled=true;reset.IsEnabled=true;}
                }
                toggle.Checked+=Save;toggle.Unchecked+=Save;
            }
        }
        void Sync(){updating=true;foreach(var item in options)item.Toggle.IsChecked=MenuVisibility.IsVisible(item.Id);updating=false;}
        MenuVisibility.Changed+=Sync;Closed+=(_,_)=>MenuVisibility.Changed-=Sync;
        reset.Click+=async(_,_)=>{
            if(saving)return;saving=true;reset.IsEnabled=false;foreach(var item in options)item.Toggle.IsEnabled=false;
            try {await MenuVisibility.ShowAllAsync();notice.Text="저장됨";}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){notice.Text="설정을 저장하지 못했습니다. 다시 시도해 주세요.";}
            finally {saving=false;reset.IsEnabled=true;foreach(var item in options)item.Toggle.IsEnabled=true;}
        };
    }
    private void AddThemePreview(Panel parent)
    {
        var gradient=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
        var content=new StackPanel {Margin=new Thickness(20,18,20,18)};
        var title=Heading(AppTheme.Current.Name,22);content.Children.Add(title);
        var preview=new Border {Child=content,Background=gradient,CornerRadius=new CornerRadius(24),Margin=new Thickness(0,0,0,16),IsHitTestVisible=false};
        parent.Children.Add(preview);
        void Refresh()
        {
            title.Text=AppTheme.Current.Name;
            bool dark=AppTheme.Current.Dark;
            gradient.GradientStops.Clear();
            gradient.GradientStops.Add(new GradientStop(AppTheme.Brush(dark?"field":"accent").Color,0));
            gradient.GradientStops.Add(new GradientStop(AppTheme.Brush(dark?"solid":"ink").Color,1));
            preview.Background=SystemParameters.HighContrast?AppTheme.Brush("solid"):gradient;
            title.Foreground=AppTheme.Brush(SystemParameters.HighContrast||dark?"ink":"accent-ink");
        }
        Refresh();AppTheme.Changed+=Refresh;Closed+=(_,_)=>AppTheme.Changed-=Refresh;
    }
}
