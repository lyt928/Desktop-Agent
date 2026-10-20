using System;
using System.Windows;
using System.Windows.Controls;

namespace DesktopAgent.Appearance;

internal static class ProductDialog
{
    internal static MessageBoxResult Show(string message,string title="안내",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None)
        =>Show(null,message,title,buttons,icon);
    internal static MessageBoxResult Show(Window? owner,string message,string title="안내",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None,MessageBoxResult defaultResult=MessageBoxResult.None)
    {
        var dialog=new ProductWindow {LocalMotion=true,Title=title,Width=420,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=owner?.IsVisible==true?WindowStartupLocation.CenterOwner:WindowStartupLocation.CenterScreen,MaxHeight=SystemParameters.WorkArea.Height};
        if(owner?.IsVisible==true)dialog.Owner=owner;
        MessageBoxResult answer=buttons==MessageBoxButton.YesNo?MessageBoxResult.No:buttons==MessageBoxButton.OK?MessageBoxResult.OK:MessageBoxResult.Cancel;
        var layout=new DockPanel {Margin=new Thickness(20,6,20,20)};
        var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);layout.Children.Add(actions);
        layout.Children.Add(new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=Math.Max(120,SystemParameters.WorkArea.Height-220),Content=new TextBlock {Text=message,TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=23}});
        void Add(string label,MessageBoxResult result,bool primary=false,bool cancel=false) {
            var button=new Button {Content=label,MinWidth=76,Margin=new Thickness(8,0,0,0),IsDefault=defaultResult==MessageBoxResult.None?primary:defaultResult==result,IsCancel=cancel};
            if(primary){button.Background=AppTheme.Brush("accent");button.Foreground=AppTheme.Brush("accent-ink");}
            button.Click+=(_,_)=>{answer=result;dialog.Close();};actions.Children.Add(button);
        }
        if(buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel) {Add("아니요",MessageBoxResult.No,false,buttons==MessageBoxButton.YesNo);if(buttons==MessageBoxButton.YesNoCancel)Add("취소",MessageBoxResult.Cancel,false,true);Add("예",MessageBoxResult.Yes,true);}
        else {if(buttons==MessageBoxButton.OKCancel)Add("취소",MessageBoxResult.Cancel,false,true);Add("확인",MessageBoxResult.OK,true,buttons==MessageBoxButton.OK);}
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;dialog.Close();}};
        dialog.Content=layout;dialog.ShowDialog();return answer;
    }
}
