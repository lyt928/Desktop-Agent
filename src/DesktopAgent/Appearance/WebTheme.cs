using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace DesktopAgent.Appearance;

internal static class WebTheme
{
    internal static void Connect(Window owner,CoreWebView2 web,Func<string,bool> trusted)
    {
        bool menu=owner is GlassMenuWindow;
        bool ready=false,documentReady=false,fontReady=false,closed=false,closing=false,capturing=false,needsOpen=owner.IsVisible;
        int cacheVersion=0,themeVersion=0,publishedVersion=-1;
        long refreshMeasured=0;
        var refresh=new DispatcherTimer(DispatcherPriority.Background,owner.Dispatcher) {Interval=TimeSpan.FromMilliseconds(60)};
        void Publish() {
            // The persistent composition menu retains its baseline navigation/message
            // publish cadence, including the hidden preparation and reopen lifecycle.
            if(closed||(!menu&&publishedVersion==themeVersion)||!trusted(web.Source))return;
            long measured=UiPerformanceDiagnostics.Start();
            string CssColor(string role) {var c=AppTheme.Brush(role).Color;return $"#{c.R:X2}{c.G:X2}{c.B:X2}";}
            var tokens=AppTheme.Current.Tokens.ToDictionary(p=>p.Key,p=>SystemParameters.HighContrast?CssColor(p.Key[2..]):p.Value);
            bool glass=AppTheme.GlassAvailable&&owner is not ProductWindow&&(owner is not Features.FileOrganization.StorageWindow storage||storage.HasGlass);
            if(!glass)tokens["--surface"]=tokens["--solid"];
            web.PostWebMessageAsJson(JsonSerializer.Serialize(new { type="app-theme",id=AppTheme.Current.Id,name=AppTheme.Current.Name,dark=AppTheme.Current.Dark,glass,tokens,reduced=AppTheme.ReducedMotion,highContrast=SystemParameters.HighContrast }));
            publishedVersion=themeVersion;
            UiPerformanceDiagnostics.Record("theme-publish",measured);
        }
        void SafePublish() {try {Publish();}catch(InvalidOperationException){}catch(System.Runtime.InteropServices.COMException){} }
        bool CanCapture()=>!closed&&ready&&owner.IsVisible&&owner is not GlassMenuWindow&&!AppTheme.ReducedMotion;
        void Invalidate() {
            cacheVersion++;
            WindowMotion.ClearWebImage(owner);
            refresh.Stop();
            if(CanCapture()){refreshMeasured=UiPerformanceDiagnostics.Start();refresh.Start();}
        }
        async void Capture() {
            refresh.Stop();
            if(capturing||!CanCapture())return;
            capturing=true;
            long measured=refreshMeasured;
            int version=cacheVersion;
            try {
                if(!CanCapture()||version!=cacheVersion)return;
                using var stream=new System.IO.MemoryStream();
                long previewMeasured=UiPerformanceDiagnostics.Start();
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
                UiPerformanceDiagnostics.Record("web-preview",previewMeasured);
                if(!CanCapture()||version!=cacheVersion)return;
                long renderMeasured=UiPerformanceDiagnostics.Start();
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
                WindowMotion.WebImage(owner,snapshot);
                UiPerformanceDiagnostics.Record("snapshot-render",renderMeasured);
                UiPerformanceDiagnostics.Record("snapshot",measured);
                if(needsOpen){needsOpen=false;if(WindowMotion.IsPreparing(owner))WindowMotion.Open(owner);}
            }
            catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException or System.IO.IOException) { }
            finally {capturing=false;if(version!=cacheVersion&&CanCapture())refresh.Start();}
        }
        refresh.Tick+=(_,_)=>Capture();
        void ThemeChanged() {themeVersion++;SafePublish();Invalidate();if(AppTheme.ReducedMotion){needsOpen=false;WindowMotion.Stop(owner);}}
        AppTheme.Changed+=ThemeChanged;
        void NavigationStarting(object? sender,CoreWebView2NavigationStartingEventArgs e) {
            ready=documentReady=fontReady=false;publishedVersion=-1;Invalidate();
        }
        async void NavigationCompleted(object? sender,CoreWebView2NavigationCompletedEventArgs e) {
            SafePublish();
            if(closed||owner is GlassMenuWindow||!e.IsSuccess||!trusted(web.Source))return;
            try {
                // Observe rendered content, including asynchronous host models. Ordinary
                // commands do not imply a visual change. The observer never observes itself.
                await web.ExecuteScriptAsync("""
                    (()=>{
                      if(window.__desktopAgentAppearanceObserver)return;
                      const bridge=chrome.webview,post=bridge.postMessage.bind(bridge);
                      const dirty=()=>post({type:'appearance-dirty'});
                      // Setting an already-hidden popup hidden again is not a visual edit.
                      const changed=records=>records.some(r=>r.type!=='attributes'||r.target.getAttribute(r.attributeName)!==r.oldValue);
                      const observer=new MutationObserver(records=>{if(changed(records))dirty();});
                      window.__desktopAgentAppearanceObserver=observer;
                      observer.observe(document.documentElement,{subtree:true,childList:true,characterData:true,attributes:true,attributeOldValue:true});
                      // A command can close the HWND in the same JS turn as a DOM edit,
                      // before MutationObserver callbacks run. Flush invalidation first.
                      for(const name of ['postMessage','postMessageWithAdditionalObjects']){
                        if(typeof bridge[name]!=='function')continue;
                        const original=bridge[name];
                        bridge[name]=function(...args){if(changed(observer.takeRecords()))dirty();return Reflect.apply(original,this,args);};
                      }
                      document.addEventListener('input',dirty,true);
                      document.addEventListener('change',dirty,true);
                      document.addEventListener('scroll',dirty,true);
                      document.addEventListener('transitionend',dirty,true);
                      document.addEventListener('animationend',dirty,true);
                      dirty();
                    })();
                    """);
            }catch(InvalidOperationException){}catch(System.Runtime.InteropServices.COMException){}
        }
        void MessageReceived(object? sender,CoreWebView2WebMessageReceivedEventArgs e) {
            if(!trusted(e.Source))return;
            try {
                using var doc=JsonDocument.Parse(e.WebMessageAsJson);
                if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("type",out var value)&&value.ValueKind==JsonValueKind.String) {
                    string? type=value.GetString();
                    if(menu&&type!="presented")SafePublish();
                    if(type=="appearance-dirty"){Invalidate();return;}
                    bool wasReady=ready;
                    if(type=="appearance-ready")fontReady=true;
                    if(type=="prepared"||(type=="ready"&&new Uri(e.Source).AbsolutePath=="/news.html"))documentReady=true;
                    ready=documentReady&&fontReady;
                    if(!menu&&(type is "appearance-ready" or "prepared" or "ready"))SafePublish();
                    if(ready&&!wasReady)Invalidate();
                }
            }catch(JsonException) { }
        }
        web.NavigationStarting+=NavigationStarting;
        web.NavigationCompleted+=NavigationCompleted;
        web.WebMessageReceived+=MessageReceived;
        owner.IsVisibleChanged+=(_,_)=>{
            if(owner.IsVisible){needsOpen=true;if(!menu)WindowMotion.PrepareOpen(owner);Invalidate();}
            else {
                if(!closing&&owner is not ProductWindow&&owner is not GlassMenuWindow&&!WindowMotion.IsActive(owner))WindowMotion.Close(owner);
                needsOpen=false;Invalidate();
            }
        };
        void CancelEntrance() {needsOpen=false;WindowMotion.Stop(owner);}
        owner.PreviewMouseDown+=(_,_)=>CancelEntrance();owner.PreviewKeyDown+=(_,_)=>CancelEntrance();
        owner.LocationChanged+=(_,_)=>{if(!WindowMotion.IsPreparing(owner))CancelEntrance();};
        owner.SizeChanged+=(_,_)=>{if(!WindowMotion.IsPreparing(owner))CancelEntrance();Invalidate();};owner.DpiChanged+=(_,_)=>{if(!WindowMotion.IsPreparing(owner))CancelEntrance();Invalidate();};
        owner.Closing+=(_,e)=>{if(!e.Cancel&&owner is not ProductWindow&&owner is not GlassMenuWindow){closing=true;WindowMotion.Close(owner);}};
        owner.Closed+=(_,_)=>{
            closed=true;refresh.Stop();cacheVersion++;WindowMotion.ClearWebImage(owner);AppTheme.Changed-=ThemeChanged;
            try {web.NavigationStarting-=NavigationStarting;web.NavigationCompleted-=NavigationCompleted;web.WebMessageReceived-=MessageReceived;}
            catch(InvalidOperationException){}catch(System.Runtime.InteropServices.COMException){}
        };
    }
    private static FrameworkElement? FindWeb(System.Windows.DependencyObject node)
    {
        if(node is FrameworkElement element&&node.GetType().Namespace?.StartsWith("Microsoft.Web.WebView2",StringComparison.Ordinal)==true)return element;
        for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)if(FindWeb(System.Windows.Media.VisualTreeHelper.GetChild(node,i)) is FrameworkElement found)return found;
        return null;
    }
}
