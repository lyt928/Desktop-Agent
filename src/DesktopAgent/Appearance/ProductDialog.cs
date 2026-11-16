using System;
using System.Windows;
using System.Windows.Controls;

namespace DesktopAgent.Appearance;

/// <summary>
/// 확인 창 (docs/features/menu-redesign.md 7-7e): the common window frame, width 400. The message's first line is the
/// key point (13 Medium); the rest is the explanation (12, --muted). Warning/Error draw a 16px icon on the left
/// (triangle-exclamation-point in --warning / circle-x in --danger); Information and None draw none.
/// Buttons are 32px, right-aligned with gap 8; the default button is the accent-filled one.
/// <paramref name="danger"/> (irreversible actions): '예' becomes a danger text button and the default stays '아니요'.
/// </summary>
internal static class ProductDialog
{
    internal static MessageBoxResult Show(string message,string title="안내",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None)
        =>Show(null,message,title,buttons,icon);
    internal static MessageBoxResult Show(Window? owner,string message,string title="안내",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None,MessageBoxResult defaultResult=MessageBoxResult.None,bool danger=false)
    {
        var dialog=new ProductWindow {LocalMotion=true,Title=title,Width=400,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=owner?.IsVisible==true?WindowStartupLocation.CenterOwner:WindowStartupLocation.CenterScreen,MaxHeight=SystemParameters.WorkArea.Height};
        if(owner?.IsVisible==true)dialog.Owner=owner;
        bool yesNo=buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel;
        // A danger question always defaults to '아니요'.
        if(danger&&yesNo)defaultResult=MessageBoxResult.No;
        MessageBoxResult answer=buttons==MessageBoxButton.YesNo?MessageBoxResult.No:buttons==MessageBoxButton.OK?MessageBoxResult.OK:MessageBoxResult.Cancel;
        var layout=new DockPanel {Margin=new Thickness(20,6,20,20)};
        var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,20,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);layout.Children.Add(actions);
        layout.Children.Add(new ScrollViewer {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,
            MaxHeight=Math.Max(120,SystemParameters.WorkArea.Height-220),Content=Body(message,icon)});
        MessageBoxResult defaultButton=defaultResult!=MessageBoxResult.None?defaultResult:yesNo?MessageBoxResult.Yes:MessageBoxResult.OK;
        void Add(string label,MessageBoxResult result,bool cancel=false) {
            var button=new Button {Content=label,MinWidth=76,Margin=new Thickness(actions.Children.Count==0?0:8,0,0,0),IsDefault=result==defaultButton,IsCancel=cancel};
            string style=result==defaultButton?"Ui.Button.Primary":danger&&result==MessageBoxResult.Yes?"Ui.Button.Danger":"Ui.Button";
            button.SetResourceReference(FrameworkElement.StyleProperty,style);
            button.Click+=(_,_)=>{answer=result;dialog.Close();};actions.Children.Add(button);
        }
        if(yesNo) {Add("아니요",MessageBoxResult.No,buttons==MessageBoxButton.YesNo);if(buttons==MessageBoxButton.YesNoCancel)Add("취소",MessageBoxResult.Cancel,true);Add("예",MessageBoxResult.Yes);}
        else {if(buttons==MessageBoxButton.OKCancel)Add("취소",MessageBoxResult.Cancel,true);Add("확인",MessageBoxResult.OK,buttons==MessageBoxButton.OK);}
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;dialog.Close();}};
        dialog.Content=layout;dialog.ShowDialog();return answer;
    }

    // First line = key point (13 Medium, ink); the rest = explanation (12, muted). Optional 16px icon on the left.
    private static FrameworkElement Body(string message,MessageBoxImage icon)
    {
        string text=message.Replace("\r\n","\n").Trim('\n');
        int split=text.IndexOf('\n');
        string head=split<0?text:text[..split],rest=split<0?"":text[(split+1)..].Trim('\n');
        var lines=new StackPanel();
        lines.Children.Add(new TextBlock {Text=head,TextWrapping=TextWrapping.Wrap,FontSize=13,FontWeight=FontWeights.Medium,LineHeight=20});
        if(rest.Length>0) {
            var detail=new TextBlock {Text=rest,TextWrapping=TextWrapping.Wrap,FontSize=12,LineHeight=18,Margin=new Thickness(0,4,0,0)};
            detail.SetResourceReference(TextBlock.ForegroundProperty,"Theme.muted");
            lines.Children.Add(detail);
        }
        (string? kind,string? role)=icon switch {
            MessageBoxImage.Warning=>("triangle-exclamation-point","Theme.warning"),
            MessageBoxImage.Error=>("circle-x","Theme.danger"),
            _=>((string?)null,(string?)null)
        };
        if(kind is null)return lines;
        var row=new DockPanel();
        var glyph=new LucideIcon {Kind=kind,Size=16,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,2,10,0)};
        glyph.SetResourceReference(LucideIcon.ForegroundProperty,role!);
        DockPanel.SetDock(glyph,Dock.Left);row.Children.Add(glyph);row.Children.Add(lines);
        return row;
    }
}
