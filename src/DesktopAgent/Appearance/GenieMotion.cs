using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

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
            BitmapSource? anchorImage=null;
            if(opening&&pending is Origin selected&&Stopwatch.GetElapsedTime(pendingAt)<TimeSpan.FromSeconds(1.5)){physical=selected.Point;anchorImage=selected.Icon;pending=null;}
            else if(opening&&origins.TryGetValue(target,out var saved)){physical=saved.Point;anchorImage=saved.Icon;}
            // The menu icon disappears when the feature opens. Return to the current visible character,
            // never to that old coordinate (the character may have walked across the desktop).
            else if(Application.Current?.MainWindow is CharacterWindow pet&&pet.IsVisible)physical=pet.PointToScreen(new Point(pet.ActualWidth/2,pet.ActualHeight/2));
            else if(target.Owner is Window owner&&owner.IsVisible)physical=owner.PointToScreen(new Point(owner.ActualWidth/2,Math.Min(60,owner.ActualHeight/2)));
            // An anchorless route uses a nearby short reveal, without inventing an off-screen icon.
            bool near=physical is null||target.Owner is ProductWindow||target is ProductWindow {LocalMotion:true};
            physical??=new Point((destination.X+destination.Width/2)*dpi.DpiScaleX,(destination.Bottom-20)*dpi.DpiScaleY);
            LastAnchor=physical;
            Point origin=new(physical.Value.X/dpi.DpiScaleX,physical.Value.Y/dpi.DpiScaleY);
            var bounds=Rect.Union(destination,new Rect(origin.X-20,origin.Y-20,40,40));bounds.Inflate(8,8);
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
                double inset=6*dpi.DpiScaleX,radius=23*dpi.DpiScaleX;
                drawing.DrawRoundedRectangle(AppTheme.Brush("solid"),null,new Rect(inset,inset,Math.Max(0,image.PixelWidth-inset*2),Math.Max(0,image.PixelHeight-inset*2)),radius,radius);
                drawing.DrawImage(image,new Rect(0,0,image.PixelWidth,image.PixelHeight));
            }
            var dense=new RenderTargetBitmap(image.PixelWidth,image.PixelHeight,96,96,PixelFormats.Pbgra32);dense.Render(painted);dense.Freeze();image=dense;
            var mesh=new MeshGeometry3D();const int columns=8,rows=32;
            for(int y=0;y<=rows;y++)for(int x=0;x<=columns;x++){mesh.Positions.Add(new Point3D());mesh.TextureCoordinates.Add(new Point((double)x/columns,(double)y/rows));}
            for(int y=0;y<rows;y++)for(int x=0;x<columns;x++){int a=y*(columns+1)+x,b=a+1,c=a+columns+1,d=c+1;foreach(int i in new[]{a,c,b,b,c,d})mesh.TriangleIndices.Add(i);}
            var material=new EmissiveMaterial(new ImageBrush(image));
            var model=new GeometryModel3D(mesh,material){BackMaterial=material};
            var viewport=new Viewport3D {Camera=new OrthographicCamera(new Point3D(bounds.Width/2,-bounds.Height/2,100),new Vector3D(0,0,-1),new Vector3D(0,1,0),bounds.Width),IsHitTestVisible=false};
            viewport.Children.Add(new ModelVisual3D {Content=model});
            var scene=new Grid();scene.Children.Add(viewport);
            Image? lamp=null;
            if(opening&&anchorImage is not null) {
                var anchors=new Canvas {IsHitTestVisible=false};lamp=new Image {Source=anchorImage,Width=32,Height=32};
                Canvas.SetLeft(lamp,origin.X-bounds.X-16);Canvas.SetTop(lamp,origin.Y-bounds.Y-16);anchors.Children.Add(lamp);scene.Children.Add(anchors);
            }
            var overlay=new Window { Title="Desktop Agent · 창 전환",WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowActivated=false,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,Left=bounds.X,Top=bounds.Y,Width=bounds.Width,Height=bounds.Height,Topmost=target.Topmost,IsHitTestVisible=false,Content=scene };
            overlay.SourceInitialized+=(_,_)=>Platform.NativeWindow.Configure(new WindowInteropHelper(overlay).Handle,true);
            double previousOpacity=preparing.TryGetValue(target,out var entrance)?entrance.Opacity:target.Opacity;
            var clock=Stopwatch.StartNew();double duration=near?220:opening?700:520;
            bool finished=false;
            EventHandler? render=null;
            void Finish() {
                if(finished)return;finished=true;CompositionTarget.Rendering-=render;
                target.Opacity=previousOpacity;active.Remove(target);TransitionChanged?.Invoke(target);overlay.Close();
            }
            void Frame() {
                double t=Math.Clamp(clock.Elapsed.TotalMilliseconds/duration,0,1),p=opening?t:1-t;
                double eased=1-Math.Pow(1-p,3);
                var points=new Point3DCollection((rows+1)*(columns+1));
                for(int y=0;y<=rows;y++) {
                    double v=(double)y/rows;
                    // The lower edge trails at the neck; the upper edge unfurls first.
                    double release=near?eased:Math.Clamp((p-.38*v)/(1-.38*v),0,1);
                    double spread=1-Math.Pow(1-release,3);
                    double travel=near?eased:spread;
                    double center=near?destination.X+destination.Width/2:origin.X+(destination.X+destination.Width/2-origin.X)*travel;
                    double startY=origin.Y+(v-.5)*24;
                    double yy=near?destination.Y+v*destination.Height+(1-eased)*12:startY+(destination.Y+v*destination.Height-startY)*travel;
                    double width=near?destination.Width*(.94+.06*eased):24+(destination.Width-24)*spread*spread;
                    for(int x=0;x<=columns;x++)points.Add(new Point3D(center-bounds.X+((double)x/columns-.5)*width,-(yy-bounds.Y),0));
                }
                mesh.Positions=points;overlay.Opacity=1;
                if(lamp is not null)lamp.Opacity=Math.Clamp(1-p*2.2,0,1);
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
