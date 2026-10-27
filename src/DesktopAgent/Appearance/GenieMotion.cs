using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;


namespace DesktopAgent.Appearance;

internal static class GenieMotion
{
    private static readonly Dictionary<Window,Action> active=new();
    private sealed record Entrance(double Opacity,System.Windows.Threading.DispatcherTimer Timeout);
    private static readonly Dictionary<Window,Entrance> preparing=new();
    private sealed record Origin(Point Point,BitmapSource? Icon=null);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window,Origin> origins=new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window,BitmapSource> webImages=new();
    private static Origin? pending;
    private static long pendingAt;
    internal static int ActiveCount=>active.Count;
    internal static bool IsActive(Window window)=>active.ContainsKey(window);
    internal static bool IsPreparing(Window window)=>preparing.ContainsKey(window);
    internal static bool IsPresenting(Window window)=>IsActive(window)||IsPreparing(window);
    internal static event Action<Window>? TransitionChanged;
    internal static void ReserveOrigin(Window target)
    {
        origins.Remove(target);
        if(pending is Origin origin&&Stopwatch.GetElapsedTime(pendingAt)<TimeSpan.FromSeconds(1.5)){origins.Add(target,origin);pending=null;}
    }
    internal static void From(Point physical,BitmapSource? icon=null) {pending=new Origin(physical,icon);pendingAt=Stopwatch.GetTimestamp();}
    internal static Point? LastAnchor {get;private set;}
    // Called synchronously from visibility change, before the first live frame can paint.
    // Web windows keep this gate until their first current snapshot is ready.
    internal static void PrepareOpen(Window target)
    {
        if(active.Remove(target,out var stop))stop();
        if(AppTheme.ReducedMotion||IsPreparing(target)||target is ProductWindow {SkipEntrance:true})return;
        var timeout=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal,target.Dispatcher) {Interval=TimeSpan.FromSeconds(3)};
        preparing.Add(target,new Entrance(target.Opacity,timeout));target.Opacity=0;
        timeout.Tick+=(_,_)=>ReleasePreparation(target);timeout.Start();TransitionChanged?.Invoke(target);
    }
    internal static void ReleasePreparation(Window target)
    {
        if(!preparing.Remove(target,out var entrance))return;
        entrance.Timeout.Stop();target.Opacity=entrance.Opacity;TransitionChanged?.Invoke(target);
    }
    internal static void Stop(Window target) {if(active.Remove(target,out var stop))stop();ReleasePreparation(target);}
    internal static void StopAll() {foreach(var target in active.Keys.Concat(preparing.Keys).Distinct().ToArray())Stop(target);}
    internal static void Open(Window target)=>Play(target,true);
    internal static void Close(Window target)=>Play(target,false);
    internal static void WebImage(Window window,BitmapSource image) {webImages.Remove(window);webImages.Add(window,image);}
    internal static void ClearWebImage(Window window)=>webImages.Remove(window);
    private static void Play(Window target,bool opening)
    {
        if(!opening&&IsPreparing(target)){ReleasePreparation(target);return;}
        if(active.Remove(target,out var previous))previous();
        if(AppTheme.ReducedMotion||target.ActualWidth<1||target.ActualHeight<1||target.WindowState!=WindowState.Normal){ReleasePreparation(target);return;}
        if(target.Content is not FrameworkElement content||content.ActualWidth<1||content.ActualHeight<1){ReleasePreparation(target);return;}
        // WebView2 hosts use their own compositor and cannot be rendered into a WPF bitmap.
        bool web=ContainsWeb(content);
        if(web&&!webImages.TryGetValue(target,out _))return;
        try {
            var dpi=VisualTreeHelper.GetDpi(target);
            var source=target.PointToScreen(new Point(0,0));
            var destination=new Rect(source.X/dpi.DpiScaleX,source.Y/dpi.DpiScaleY,target.ActualWidth,target.ActualHeight);
            Point? physical=null;
            if(opening&&pending is Origin selected&&Stopwatch.GetElapsedTime(pendingAt)<TimeSpan.FromSeconds(1.5)){physical=selected.Point;pending=null;}
            else if(opening&&origins.TryGetValue(target,out var saved)){physical=saved.Point;}
            // The menu icon disappears when the feature opens. Return to the current visible character,
            // never to that old coordinate (the character may have walked across the desktop).
            else if(Application.Current?.MainWindow is CharacterWindow pet&&pet.IsVisible)physical=pet.PointToScreen(new Point(pet.ActualWidth/2,pet.ActualHeight/2));
            else if(target.Owner is Window owner&&owner.IsVisible)physical=owner.PointToScreen(new Point(owner.ActualWidth/2,Math.Min(60,owner.ActualHeight/2)));
            // An anchorless route uses a nearby short reveal, without inventing an off-screen icon.
            physical??=new Point((destination.X+destination.Width/2)*dpi.DpiScaleX,(destination.Bottom-20)*dpi.DpiScaleY);
            LastAnchor=physical;
            var bounds=destination;
            if(bounds.Width>6000||bounds.Height>4000)return;
            BitmapSource image;
            if(web&&webImages.TryGetValue(target,out var captured))image=captured;
            else {
                var rendered=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(content.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                rendered.Render(content);rendered.Freeze();image=rendered;
            }
            // The native host backdrop is not part of either WPF or WebView snapshots.
            // Carry a dense, rounded surface in the proxy instead of a ghost of the glass.
            var painted=new DrawingVisual();
            using(var drawing=painted.RenderOpen()) {
                double inset=WindowShape.Inset*dpi.DpiScaleX,radius=WindowShape.Radius*dpi.DpiScaleX;
                drawing.DrawRoundedRectangle(AppTheme.Brush("solid"),null,new Rect(inset,inset,Math.Max(0,image.PixelWidth-inset*2),Math.Max(0,image.PixelHeight-inset*2)),radius,radius);
                drawing.DrawImage(image,new Rect(0,0,image.PixelWidth,image.PixelHeight));
            }
            var dense=new RenderTargetBitmap(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Pbgra32);dense.Render(painted);dense.Freeze();image=dense;
            var snapshot=new Image {Source=image,Stretch=Stretch.Fill,IsHitTestVisible=false};
            var scale=new ScaleTransform(1,1);var slide=new TranslateTransform();
            var transforms=new TransformGroup();transforms.Children.Add(scale);transforms.Children.Add(slide);
            var scene=new Grid {RenderTransform=transforms,RenderTransformOrigin=new Point(.5,.5),IsHitTestVisible=false};scene.Children.Add(snapshot);
            var overlay=new Window { Title="Desktop Agent · 창 전환",WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowActivated=false,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,Left=bounds.X,Top=bounds.Y,Width=bounds.Width,Height=bounds.Height,Topmost=target.Topmost,IsHitTestVisible=false,Content=scene };
            overlay.SourceInitialized+=(_,_)=>Platform.NativeWindow.Configure(new WindowInteropHelper(overlay).Handle,true);
            double previousOpacity=preparing.TryGetValue(target,out var entrance)?entrance.Opacity:target.Opacity;
            var clock=Stopwatch.StartNew();double duration=opening?240:140;
            bool finished=false;
            EventHandler? render=null;
            void Finish() {
                if(finished)return;finished=true;CompositionTarget.Rendering-=render;
                target.Opacity=previousOpacity;active.Remove(target);TransitionChanged?.Invoke(target);overlay.Close();
            }
            void Frame() {
                double t=Math.Clamp(clock.Elapsed.TotalMilliseconds/duration,0,1);
                double eased=1-Math.Pow(1-t,3);
                double size=opening ? .978+.022*eased : 1-.012*t*t;
                scale.ScaleX=scale.ScaleY=size;
                slide.Y=opening?8*(1-eased):4*t*t;
                overlay.Opacity=opening?Math.Min(1,t*2):1-t;
                if(t>=1)Finish();
            }
            render=(_,_)=>Frame();active[target]=Finish;
            if(preparing.Remove(target,out var prepared))prepared.Timeout.Stop();
            TransitionChanged?.Invoke(target);
            // A tiny nonzero alpha keeps the real layered HWND hit-testable during the visual proxy.
            Frame();overlay.Show();if(opening)target.Opacity=.01;
            CompositionTarget.Rendering+=render;
            if(opening)target.Closed+=(_,_)=>origins.Remove(target);
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) {target.Opacity=1;Stop(target);}
    }
    private static bool ContainsWeb(DependencyObject root)
    {
        if(root.GetType().Namespace?.StartsWith("Microsoft.Web.WebView2",StringComparison.Ordinal)==true)return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(ContainsWeb(VisualTreeHelper.GetChild(root,i)))return true;
        return false;
    }
}
