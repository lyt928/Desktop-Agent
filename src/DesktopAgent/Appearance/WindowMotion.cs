using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace DesktopAgent.Appearance;

/// <summary>
/// Window open/close motion (design rule chapter 2, M2). Opening slides 12px in from the side of
/// the origin (the pressed menu item, the character, the owner; otherwise from below) while fading
/// in over 200ms on cubic-bezier(.22,1,.36,1). Closing fades out over 120ms ease-in with a 6px drift
/// toward the origin. No scaling and no overshoot.
/// The real window is never moved: a transparent overlay window shows a snapshot of it, and only the
/// overlay's content transform and the overlay's opacity are animated on the WPF animation clock.
/// </summary>
internal static class WindowMotion
{
    private static readonly Dictionary<Window,Action> active=new();
    private sealed record Entrance(double Opacity,System.Windows.Threading.DispatcherTimer Timeout);
    private static readonly Dictionary<Window,Entrance> preparing=new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window,object> origins=new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window,BitmapSource> webImages=new();
    private static Point? pending;
    private static long pendingAt;
    internal static bool IsActive(Window window)=>active.ContainsKey(window);
    internal static bool IsPreparing(Window window)=>preparing.ContainsKey(window);
    internal static bool IsPresenting(Window window)=>IsActive(window)||IsPreparing(window);
    /// <summary>
    /// 7-8: set once app shutdown is committed. Every close then happens without motion, so windows that were only
    /// hidden (planner, storage, dashboard, …) never flash their last frame while the app closes them.
    /// </summary>
    internal static bool ClosingSuppressed {get;set;}
    internal static event Action<Window>? TransitionChanged;
    /// <summary>Binds the most recent <see cref="From"/> point (if fresh) to a window that is about to show.</summary>
    internal static void ReserveOrigin(Window target)
    {
        origins.Remove(target);
        if(pending is Point point&&Stopwatch.GetElapsedTime(pendingAt)<TimeSpan.FromSeconds(1.5)){origins.Add(target,point);pending=null;}
    }
    /// <summary>Remembers where the next window was launched from, in physical screen pixels.</summary>
    internal static void From(Point physical) {pending=physical;pendingAt=Stopwatch.GetTimestamp();}
    // Called synchronously from visibility change, before the first live frame can paint.
    // Web windows keep this gate until their first current snapshot is ready.
    internal static void PrepareOpen(Window target)
    {
        if(active.Remove(target,out var stop))stop();
        if(AppTheme.ReducedMotion||IsPreparing(target)||target is ProductWindow {SkipEntrance:true})return;
        Prewarm(target);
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
        // 7-8: a hidden (or minimized) window has nothing on screen to fade out; closing it must not put its last
        // frame back on screen. During app shutdown no close motion runs at all.
        if(!opening&&(ClosingSuppressed||!target.IsVisible||target.WindowState==WindowState.Minimized)){
            if(active.Remove(target,out var running))running();
            ReleasePreparation(target);return;
        }
        if(active.Remove(target,out var previous))previous();
        // Reduced motion (app setting or OS): appear and disappear at once.
        if(AppTheme.ReducedMotion||target.ActualWidth<1||target.ActualHeight<1||target.WindowState!=WindowState.Normal){ReleasePreparation(target);return;}
        if(target.Content is not FrameworkElement content||content.ActualWidth<1||content.ActualHeight<1){ReleasePreparation(target);return;}
        // WebView2 hosts use their own compositor and cannot be rendered into a WPF bitmap.
        bool web=ContainsWeb(content);
        if(web&&!webImages.TryGetValue(target,out _))return;
        try {
            var dpi=VisualTreeHelper.GetDpi(target);
            var source=target.PointToScreen(new Point(0,0));
            var bounds=new Rect(source.X/dpi.DpiScaleX,source.Y/dpi.DpiScaleY,target.ActualWidth,target.ActualHeight);
            if(bounds.Width>6000||bounds.Height>4000)return;
            var offset=Toward(target,bounds,dpi,opening)*(opening?MotionTokens.Slide:MotionTokens.SlideSmall);

            BitmapSource image;
            if(web&&webImages.TryGetValue(target,out var captured))image=captured;
            else {
                var rendered=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(content.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                rendered.Render(content);rendered.Freeze();image=rendered;
            }
            // ProductWindow paints its own surface, so the snapshot already matches the live window.
            // Other hosts (the storage window) keep a native backdrop that no snapshot contains;
            // give their proxy a solid rounded surface instead of a see-through ghost.
            if(target is not ProductWindow) {
                var painted=new DrawingVisual();
                using(var drawing=painted.RenderOpen()) {
                    double radius=WindowShape.Radius*dpi.DpiScaleX;
                    drawing.DrawRoundedRectangle(AppTheme.Brush("solid"),null,new Rect(0,0,image.PixelWidth,image.PixelHeight),radius,radius);
                    drawing.DrawImage(image,new Rect(0,0,image.PixelWidth,image.PixelHeight));
                }
                var dense=new RenderTargetBitmap(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Pbgra32);dense.Render(painted);dense.Freeze();image=dense;
            }

            // The overlay is padded by the travel distance so the sliding snapshot is never clipped.
            double pad=MotionTokens.Slide;
            var overlay=Rent();
            overlay.Image.Source=image;overlay.Image.Width=bounds.Width;overlay.Image.Height=bounds.Height;
            overlay.Slide.X=opening?offset.X:0;overlay.Slide.Y=opening?offset.Y:0;
            var host=overlay.Window;
            host.Opacity=opening?0:1;host.Topmost=target.Topmost;
            host.Left=bounds.X-pad;host.Top=bounds.Y-pad;host.Width=bounds.Width+pad*2;host.Height=bounds.Height+pad*2;

            double previousOpacity=preparing.TryGetValue(target,out var entrance)?entrance.Opacity:target.Opacity;
            bool finished=false;
            Action? finish=null;
            void Finish() {
                if(finished)return;finished=true;
                overlay.StopAnimations();
                target.Opacity=previousOpacity;
                if(!opening){active.Remove(target);TransitionChanged?.Invoke(target);Return(overlay);return;}
                // Hand-off: the live window is restored first and the identical overlay stays until the live
                // window has been composed, so no frame shows neither (blink) of them. The window still counts
                // as presenting meanwhile: a native backdrop (the storage window's blur) must not switch on
                // while the overlay is still behind it, or it blurs the overlay for a frame.
                _=HandOffAsync();
            }
            async System.Threading.Tasks.Task HandOffAsync() {
                await FramesAsync(2);Return(overlay);
                if(active.TryGetValue(target,out var current)&&ReferenceEquals(current,finish))active.Remove(target);
                TransitionChanged?.Invoke(target);
            }
            finish=Finish;
            var duration=opening?MotionTokens.Open:MotionTokens.Close;
            var spline=opening?MotionTokens.Ease:MotionTokens.EaseClose;
            AnimationTimeline To(double value) {
                var animation=new DoubleAnimationUsingKeyFrames {FillBehavior=FillBehavior.HoldEnd};
                animation.KeyFrames.Add(new SplineDoubleKeyFrame(value,KeyTime.FromTimeSpan(duration),spline));
                return animation;
            }
            void Begin() {
                if(finished)return;
                var fade=To(opening?1:0);fade.Completed+=(_,_)=>Finish();
                overlay.Slide.BeginAnimation(TranslateTransform.XProperty,To(opening?0:offset.X));
                overlay.Slide.BeginAnimation(TranslateTransform.YProperty,To(opening?0:offset.Y));
                host.BeginAnimation(UIElement.OpacityProperty,fade);
            }
            active[target]=finish;
            if(preparing.Remove(target,out var prepared))prepared.Timeout.Stop();
            TransitionChanged?.Invoke(target);
            if(opening) {
                // A tiny nonzero alpha keeps the real layered HWND hit-testable during the visual proxy.
                target.Opacity=.01;
                target.Closed+=(_,_)=>origins.Remove(target);
                // Start the clock only once the overlay has painted, so the first frames are not skipped.
                _=BeginAfterFramesAsync(Begin);
            }
            else {
                // The window is destroyed as soon as Closing returns. Put the overlay on screen first.
                PresentNow(host);Begin();
            }
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) {target.Opacity=1;Stop(target);}
    }

    // Reused overlay windows. Creating a layered HWND per motion delayed its first frame past the
    // start of the animation and, on close, past the real window's destruction (both showed as a blink).
    // Idle overlays stay shown, fully transparent, off screen and click-through.
    private sealed class Overlay
    {
        internal readonly Window Window;
        internal readonly Image Image=new() {Stretch=Stretch.Fill,IsHitTestVisible=false};
        internal readonly TranslateTransform Slide=new();
        internal Overlay()
        {
            var scene=new Grid {Margin=new Thickness(MotionTokens.Slide),RenderTransform=Slide,IsHitTestVisible=false};scene.Children.Add(Image);
            Window=new Window { Title="Desktop Agent · 창 전환",WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowActivated=false,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,
                Left=Offscreen,Top=Offscreen,Width=1,Height=1,IsHitTestVisible=false,Focusable=false,Content=scene,Opacity=0 };
            Window.SourceInitialized+=(_,_)=>Platform.NativeWindow.Configure(new WindowInteropHelper(Window).Handle,true);
            Window.Show();
        }
        internal void StopAnimations()
        {
            Slide.BeginAnimation(TranslateTransform.XProperty,null);Slide.BeginAnimation(TranslateTransform.YProperty,null);
            Window.BeginAnimation(UIElement.OpacityProperty,null);
        }
    }
    private const double Offscreen=-32000;
    private static readonly Stack<Overlay> idle=new();
    private static bool released;
    private static Overlay Rent()=>idle.Count>0?idle.Pop():new Overlay();
    private static void Return(Overlay overlay)
    {
        overlay.StopAnimations();overlay.Window.Opacity=0;overlay.Image.Source=null;
        if(released){overlay.Window.Close();return;}
        overlay.Window.Topmost=false;overlay.Window.Left=overlay.Window.Top=Offscreen;
        idle.Push(overlay);
    }
    /// <summary>Creates one idle overlay ahead of the first motion so the first open is not late either.</summary>
    private static void Prewarm(Window target)
    {
        if(idle.Count>0||released)return;
        target.Dispatcher.BeginInvoke(()=>{if(idle.Count==0&&!released)Return(new Overlay());},System.Windows.Threading.DispatcherPriority.Background);
    }
    /// <summary>Closes the idle overlays at app shutdown.</summary>
    internal static void ReleaseOverlays()
    {
        released=true;StopAll();
        while(idle.Count>0)idle.Pop().Window.Close();
    }

    private static async System.Threading.Tasks.Task BeginAfterFramesAsync(Action begin){await FramesAsync(2);begin();}
    /// <summary>Waits for the given number of WPF render frames (bounded, in case rendering is paused).</summary>
    internal static async System.Threading.Tasks.Task FramesAsync(int count)
    {
        var painted=new System.Threading.Tasks.TaskCompletionSource();int frames=0;
        EventHandler render=(_,_)=>{if(++frames>=count)painted.TrySetResult();};
        CompositionTarget.Rendering+=render;
        try {await System.Threading.Tasks.Task.WhenAny(painted.Task,System.Threading.Tasks.Task.Delay(120));}
        finally {CompositionTarget.Rendering-=render;}
    }
    /// <summary>
    /// Synchronously gets the overlay onto the screen: flush WPF layout/render work queued for it, then
    /// wait for two desktop compositions. Used only on close (about 30ms on the UI thread).
    /// </summary>
    private static void PresentNow(Window overlay)
    {
        try {
            overlay.UpdateLayout();
            overlay.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Render);
            DwmFlush();DwmFlush();
        }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException) { }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmFlush();

    /// <summary>Unit vector from the window centre toward its origin, in DIPs; straight down when there is none.</summary>
    private static Vector Toward(Window target,Rect bounds,DpiScale dpi,bool opening)
    {
        Point? physical=null;
        if(opening&&pending is Point selected&&Stopwatch.GetElapsedTime(pendingAt)<TimeSpan.FromSeconds(1.5)){physical=selected;pending=null;}
        else if(origins.TryGetValue(target,out var saved))physical=(Point)saved;
        // The menu item is gone once the feature opens. Prefer the current visible character over an old
        // coordinate (the character may have walked across the desktop since).
        else if(Application.Current?.MainWindow is CharacterWindow pet&&pet.IsVisible)physical=pet.PointToScreen(new Point(pet.ActualWidth/2,pet.ActualHeight/2));
        else if(target.Owner is Window owner&&owner.IsVisible)physical=owner.PointToScreen(new Point(owner.ActualWidth/2,Math.Min(60,owner.ActualHeight/2)));
        var down=new Vector(0,1);
        if(physical is not Point point)return down;
        var toward=new Point(point.X/dpi.DpiScaleX,point.Y/dpi.DpiScaleY)-new Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
        if(toward.Length<1)return down;
        toward.Normalize();return toward;
    }
    private static bool ContainsWeb(DependencyObject root)
    {
        if(root.GetType().Namespace?.StartsWith("Microsoft.Web.WebView2",StringComparison.Ordinal)==true)return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)if(ContainsWeb(VisualTreeHelper.GetChild(root,i)))return true;
        return false;
    }
}
