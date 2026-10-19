using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopAgent.Appearance;

internal static class ThemeControls
{
    public static Brush Accent => AppTheme.Brush("accent");
    public static Brush AccentText => AppTheme.Brush("accent-ink");
    public static Brush Foreground => AppTheme.Brush("ink");
    public static Brush Surface => Brushes.Transparent;
    public static Brush ButtonBackground(bool selected)=>AppTheme.Brush(selected?"accent":"hover");
    public static void SetSelected(Button button,bool selected)
    {
        button.Background=ButtonBackground(selected);
        button.Foreground=selected?AccentText:Foreground;
    }
    public static Button Button(string label,int width,int height,bool selected=false)=>new()
    {
        Content=label,Width=width,Height=height,FontFamily=AppTheme.Font,FontWeight=FontWeights.Medium,
        FontSize=13,Foreground=selected?AccentText:Foreground,Background=ButtonBackground(selected),
        BorderBrush=AppTheme.Brush("edge"),BorderThickness=new Thickness(1),
        HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center
    };
}
