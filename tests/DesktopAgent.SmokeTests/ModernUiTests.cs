using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Platform;

internal static class ModernUiTests
{
    private static void Check(bool pass,string message)
    {if(!pass)throw new InvalidOperationException("Modern UI: "+message);Console.WriteLine("PASS modern UI: "+message);}
    private static async Task Until(Func<bool> ready)
    {for(int n=0;n<200&&!ready();n++)await Task.Delay(20);Check(ready(),"asynchronous UI change finishes");}
    private static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
    {if(root is T current)yield return current;for(int n=0;n<VisualTreeHelper.GetChildrenCount(root);n++)foreach(var item in Find<T>(VisualTreeHelper.GetChild(root,n)))yield return item;}
    private static async Task Capture(Window window,string path)
    {
        await Task.Delay(90);window.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);png.Save(file);
    }
    private static double Luminance(Color color)
    {double Channel(byte value){double c=value/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}return .2126*Channel(color.R)+.7152*Channel(color.G)+.0722*Channel(color.B);}
    private static Color Composite(Color color,Color background)
    {double a=color.A/255d;return Color.FromRgb((byte)Math.Round(color.R*a+background.R*(1-a)),(byte)Math.Round(color.G*a+background.G*(1-a)),(byte)Math.Round(color.B*a+background.B*(1-a)));}
    private static double Contrast(Color first,Color second)
    {double a=Luminance(first),b=Luminance(second);return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);}
    internal static int RestartCheck(string path,string hiddenId)
    {
        var app=new Application();int exit=1;
        app.Dispatcher.InvokeAsync(async()=>{try{await MenuVisibility.LoadAsync(path);exit=!MenuVisibility.IsVisible(hiddenId)?0:1;}finally{app.Shutdown(exit);}});app.Run();return exit;
    }
    public static async Task RunAsync(CharacterWindow character)
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-ModernUi-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        string output=Environment.GetEnvironmentVariable("DESKTOP_AGENT_MODERN_UI_PREVIEW")??Path.Combine(root,"evidence");Directory.CreateDirectory(output);
        string menuPath=Path.Combine(root,"menu-visibility.json");string oldTheme=AppTheme.Current.Id;
        await MenuVisibility.LoadAsync(menuPath);
        await AppTheme.LoadAsync(Path.Combine(root,"appearance.json"));
        SettingsWindow? settings=null;GlassMenuWindow? menu=null;TrayController? tray=null;
        var originalCalendar=FeatureCatalog.Groups.SelectMany(g=>g.Entries).Single(f=>f.Id=="Calendar").Open;
        try
        {
            foreach(var theme in AppTheme.Palettes)
            {
                double minimum=100;
                foreach(string backdrop in new[]{"solid","field","selected","surface","surface-start","surface-end"})
                foreach(Color underlying in new[]{Colors.Black,Colors.White})
                {
                    Color bg=Composite(AppTheme.Parse(theme.Tokens["--"+backdrop]),underlying);
                    foreach(string role in new[]{"ink","muted","quiet","accent-text"})
                        minimum=Math.Min(minimum,Contrast(AppTheme.Parse(theme.Tokens["--"+role]),bg));
                }
                Check(minimum>=4.5,$"{theme.Id} reading roles retain at least 4.5:1 contrast; minimum={minimum:F2}");
                Check(Contrast(AppTheme.Parse(theme.Tokens["--accent-ink"]),AppTheme.Parse(theme.Tokens["--accent"]))>=4.5,theme.Id+" selected control text remains readable");
                Check(Contrast(AppTheme.Parse(theme.Tokens["--switch-thumb"]),AppTheme.Parse(theme.Tokens["--switch-off"]))>=3,theme.Id+" inactive switch remains distinguishable");
            }
            settings=new SettingsWindow(character,()=>{});settings.Show();await Task.Delay(140);
            Check(settings.Content is Border frame&&frame.CornerRadius.TopLeft==WindowShape.Radius&&frame.BorderThickness==new Thickness(1)&&frame.Clip is RectangleGeometry clip&&clip.RadiusX==WindowShape.Radius,"native frame and clipping share one rounded contour");
            Check(Find<RadioButton>(settings).Count()==8,"appearance page retains eight palette choices");
            await Capture(settings,Path.Combine(output,"settings-appearance.png"));
            foreach(string id in new[]{"snow-pine","winter-lavender","cashmere","midnight-gold"})
            {AppTheme.Apply(id);await Capture(settings,Path.Combine(output,"settings-"+id+".png"));}
            AppTheme.Apply(AppTheme.DefaultId);
            ((Button)settings.FindName("SettingsTab_Menus")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Capture(settings,Path.Combine(output,"settings-menu-visibility.png"));
            var toggle=(CheckBox)settings.FindName("Setting_Timer");
            var peer=new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toggle);
            ((System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
            await Until(()=>!MenuVisibility.IsVisible("Timer")&&toggle.IsEnabled);
            Check(FeatureCatalog.MenuGroups.SelectMany(g=>g.Entries).All(f=>f.Id!="Timer")&&FeatureCatalog.Groups.SelectMany(g=>g.Entries).Any(f=>f.Id=="Timer"&&f.CanOpen),"menu toggle hides the entry without disabling its underlying function");
            using(var disk=System.Text.Json.JsonDocument.Parse(File.ReadAllText(menuPath)))Check(disk.RootElement.GetProperty("hiddenFeatureIds").EnumerateArray().Any(v=>v.GetString()=="Timer"),"visibility choice is atomically stored");
            var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--menu-visibility-check");start.ArgumentList.Add(menuPath);start.ArgumentList.Add("Timer");
            using(var process=System.Diagnostics.Process.Start(start)!){await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));Check(process.ExitCode==0,"a separate process restores the hidden menu choice");}
            settings.Width=380;settings.Height=500;await Capture(settings,Path.Combine(output,"settings-menu-narrow.png"));
            foreach(var button in Find<Button>(settings).Where(b=>b.IsVisible))
            {
                var bounds=button.TransformToAncestor(settings).TransformBounds(new Rect(button.RenderSize));
                Check(bounds.Left>=0&&bounds.Right<=settings.ActualWidth+1&&bounds.Bottom<=settings.ActualHeight+1,"narrow settings action remains inside its frame");
            }
            ((Button)settings.FindName("SettingsTab_Character")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Capture(settings,Path.Combine(output,"settings-character.png"));settings.Close();settings=null;

            tray=new TrayController(character,()=>{});
            var native=(System.Windows.Forms.ContextMenuStrip)typeof(TrayController).GetField("menu",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(tray)!;
            typeof(System.Windows.Forms.ToolStripDropDown).GetMethod("OnOpening",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(native,[new System.ComponentModel.CancelEventArgs()]);
            var tools=(System.Windows.Forms.ToolStripMenuItem)native.Items["Category_Tools"]!;
            Check(tools.DropDownItems["Feature_Timer"] is {Available:false},"native fallback menu also hides the disabled entry");character.SetMenuOpen(false);
            menu=new GlassMenuWindow(character,()=>{},()=>{},new System.Drawing.Point(700,450),profile:Path.Combine(root,"menu-profile"));await menu.PrepareAsync();menu.Open();await Task.Delay(420);
            Check(await menu.EvaluateScriptAsync("model.groups.flatMap(g=>g.entries).every(f=>f.id!=='Timer')")=="true","web menu applies the same visibility contract");
            using(var png=File.Create(Path.Combine(output,"menu.png")))await menu.CaptureAsync(png);
            int launches=0;FeatureCatalog.ConfigureCalendar(()=>launches++);
            foreach(var feature in FeatureCatalog.Groups.SelectMany(g=>g.Entries).ToArray())await MenuVisibility.SetVisibleAsync(feature.Id,false);
            Check(FeatureCatalog.MenuGroups.Count==0,"empty groups are removed when all their entries are hidden");menu.Open();await Task.Delay(350);
            Check(await menu.EvaluateScriptAsync("document.querySelectorAll('.group').length===0&&document.querySelector('#settings').getClientRects().length>0")=="true","all-hidden menu retains an accessible settings route");
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'feature',id:'Calendar'})");await Task.Delay(70);Check(launches==0,"stale web requests cannot open a newly hidden feature");
            await MenuVisibility.ShowAllAsync();Check(FeatureCatalog.MenuGroups.Count==6,"show all restores the original six groups");
            string blocker=Path.Combine(root,"blocked");File.WriteAllText(blocker,"fixture");await MenuVisibility.LoadAsync(Path.Combine(blocker,"menu.json"));
            bool failed=false;try{await MenuVisibility.SetVisibleAsync("Timer",false);}catch(IOException){failed=true;}
            Check(failed&&MenuVisibility.IsVisible("Timer"),"failed save preserves the current visible menu state");await MenuVisibility.LoadAsync(menuPath);await MenuVisibility.ShowAllAsync();
            menu.Close();menu=null;tray.Dispose();tray=null;

            AppTheme.MotionOverride=false;settings=new SettingsWindow(character,()=>{});settings.Show();
            Check(GenieMotion.IsPreparing(settings)&&settings.Opacity==0,"first live frame stays gated until the reveal is prepared");
            await Until(()=>GenieMotion.IsActive(settings));
            var overlay=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="Desktop Agent · 창 전환");
            Check(!Find<Viewport3D>(overlay).Any()&&Find<Image>(overlay).Count()==1,"window transition uses a flat image instead of a warped mesh");
            var transform=((FrameworkElement)overlay.Content).RenderTransform as TransformGroup;
            var scale=(ScaleTransform)transform!.Children[0];Check(scale.ScaleX>=.978&&scale.ScaleX<=1&&scale.ScaleX==scale.ScaleY,"entrance keeps a small uniform scale with no stretch");
            await Capture(overlay,Path.Combine(output,"motion-mid.png"));
            await Task.Delay(280);Check(!GenieMotion.IsActive(settings)&&settings.Opacity==1,"short entrance returns to the live interactive window");
            settings.Hide();settings.Show();GenieMotion.Stop(settings);Check(settings.Opacity==1&&!GenieMotion.IsPresenting(settings),"interrupted reveal restores the live window cleanly");
            settings.Close();settings=null;await Task.Delay(200);Check(GenieMotion.ActiveCount==0,"short exit releases its presentation resources");
            AppTheme.MotionOverride=true;settings=new SettingsWindow(character,()=>{});settings.Show();Check(!GenieMotion.IsPresenting(settings),"reduced motion opens directly without an overlay");settings.Close();settings=null;
            Console.WriteLine("Modern UI evidence: "+output);
        }
        finally
        {
            GenieMotion.StopAll();settings?.Close();menu?.Close();tray?.Dispose();FeatureCatalog.ConfigureCalendar(originalCalendar);
            AppTheme.MotionOverride=true;AppTheme.Apply(oldTheme);await MenuVisibility.LoadAsync(menuPath);await MenuVisibility.ShowAllAsync();
        }
    }
}
