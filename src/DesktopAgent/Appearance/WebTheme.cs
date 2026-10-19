using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace DesktopAgent.Appearance;

internal static class WebTheme
{
    internal static void Connect(Window owner,CoreWebView2 web,Func<string,bool> trusted)
    {
        void Publish() {
            if(!trusted(web.Source))return;
            string CssColor(string role) {var c=AppTheme.Brush(role).Color;return $"#{c.R:X2}{c.G:X2}{c.B:X2}";}
            var tokens=AppTheme.Current.Tokens.ToDictionary(p=>p.Key,p=>SystemParameters.HighContrast?CssColor(p.Key[2..]):p.Value);
            bool glass=AppTheme.GlassAvailable&&(owner is not ProductWindow product||product.HasGlass)&&(owner is not Features.FileOrganization.StorageWindow storage||storage.HasGlass);
            if(!glass)tokens["--surface"]=tokens["--solid"];
            web.PostWebMessageAsJson(JsonSerializer.Serialize(new { type="app-theme",id=AppTheme.Current.Id,name=AppTheme.Current.Name,tokens,reduced=AppTheme.ReducedMotion,highContrast=SystemParameters.HighContrast }));
        }
        void SafePublish() {try {Publish();}catch(InvalidOperationException){}catch(System.Runtime.InteropServices.COMException){} }
        bool ready=false,documentReady=false,fontReady=false,closed=false,closing=false,capturing=false,needsOpen=false;
        int cacheVersion=0;
        async void Capture(bool animate) {
            needsOpen|=animate;
            if(capturing||closed||!ready||!owner.IsVisible||owner is GlassMenuWindow||AppTheme.ReducedMotion)return;
            capturing=true;
            int version=cacheVersion;
            try {
                await System.Threading.Tasks.Task.Delay(60);
                using var stream=new System.IO.MemoryStream();
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
                if(closed||!owner.IsVisible||version!=cacheVersion)return;
                stream.Position=0;var image=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);image.Freeze();
                System.Windows.Media.Imaging.BitmapSource snapshot=image;
                if(owner.Content is FrameworkElement content&&FindWeb(content) is FrameworkElement surface) {
                    var box=surface.TransformToAncestor(content).TransformBounds(new Rect(0,0,surface.ActualWidth,surface.ActualHeight));
                    var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(owner);
                    var visual=new System.Windows.Media.DrawingVisual();
                    using(var drawing=visual.RenderOpen()) {
                        drawing.DrawRectangle(new System.Windows.Media.VisualBrush(content),null,new Rect(0,0,content.ActualWidth,content.ActualHeight));
                        drawing.DrawImage(image,box);
                    }
                    var rendered=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(content.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,System.Windows.Media.PixelFormats.Pbgra32);rendered.Render(visual);rendered.Freeze();snapshot=rendered;
                }
                GenieMotion.WebImage(owner,snapshot);
                if(needsOpen){needsOpen=false;GenieMotion.Open(owner);}
            }
            catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException or System.IO.IOException) { }
            finally {capturing=false;if(version!=cacheVersion&&!closed&&owner.IsVisible)Capture(false);}
        }
        void ThemeChanged() {cacheVersion++;GenieMotion.ClearWebImage(owner);SafePublish();Capture(false);}
        AppTheme.Changed+=ThemeChanged;
        web.NavigationCompleted+=(_,_)=>SafePublish();
        web.WebMessageReceived+=(_,e)=> {
            if(!trusted(e.Source))return;
            SafePublish();
            try {
                using var doc=JsonDocument.Parse(e.WebMessageAsJson);
                if(doc.RootElement.TryGetProperty("type",out var value)&&value.ValueKind==JsonValueKind.String) {
                    string? type=value.GetString();
                    if(type=="appearance-ready")fontReady=true;
                    if(type=="prepared"||(type=="ready"&&new Uri(e.Source).AbsolutePath=="/news.html"))documentReady=true;
                }
            }catch(JsonException) { }
            ready=documentReady&&fontReady;
            Capture(false);
        };
        owner.IsVisibleChanged+=(_,_)=>{if(owner.IsVisible)Capture(true);else if(!closing&&owner is not ProductWindow&&owner is not GlassMenuWindow)GenieMotion.Close(owner);};
        void CancelEntrance() {needsOpen=false;GenieMotion.Stop(owner);}
        owner.PreviewMouseDown+=(_,_)=>CancelEntrance();owner.PreviewKeyDown+=(_,_)=>CancelEntrance();
        owner.LocationChanged+=(_,_)=>CancelEntrance();owner.SizeChanged+=(_,_)=>CancelEntrance();owner.DpiChanged+=(_,_)=>CancelEntrance();
        owner.Closing+=(_,e)=>{if(!e.Cancel&&owner is not ProductWindow&&owner is not GlassMenuWindow){closing=true;GenieMotion.Close(owner);}};
        needsOpen=owner.IsVisible;
        owner.Closed+=(_,_)=>{closed=true;AppTheme.Changed-=ThemeChanged;};
    }
    private static FrameworkElement? FindWeb(System.Windows.DependencyObject node)
    {
        if(node is FrameworkElement element&&node.GetType().Namespace?.StartsWith("Microsoft.Web.WebView2",StringComparison.Ordinal)==true)return element;
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(FindWeb(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is FrameworkElement found)return found;
        return null;
    }
}
