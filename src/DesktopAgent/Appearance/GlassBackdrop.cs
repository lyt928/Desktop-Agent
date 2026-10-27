using System;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace DesktopAgent.Appearance;

internal sealed class GlassBackdrop : IDisposable
{
    private Compositor? backdropCompositor;
    private DesktopWindowTarget? backdropTarget;
    private SpriteVisual? backdropVisual;
    private CompositionRoundedRectangleGeometry? backdropGeometry;
    private HwndSource? backdropSource;
    [ThreadStatic] private static Windows.System.DispatcherQueueController? backdropQueue;
    private string? backdropError;
    private IntPtr previousBackdropOwner;
    private (int X,int Y,int Width,int Height,bool Visible,bool Topmost)? backdropPosition;
    private (int Width,int Height,int Inset,int Diameter)? appliedRegion;
    private readonly CoalescedRenderUpdate updates;

    private readonly Window window;
    private readonly Action failed;
    public bool Available => backdropSource is not null;
    internal GlassBackdrop(Window window, Action failed)
    { this.window=window;this.failed=failed;updates=new(window.Dispatcher,()=>UpdateBackdrop());ConfigureBackdrop(); }
    public void Dispose(){updates.Dispose();DisposeBackdrop();}
    private void ConfigureBackdrop()
    {
        void Transition(Window owner) {if(ReferenceEquals(owner,window))UpdateBackdrop(true);}
        GenieMotion.TransitionChanged+=Transition;
        window.Closed+=(_,_)=>GenieMotion.TransitionChanged-=Transition;
        AppTheme.Changed+=OnEffectsChanged;
        window.Closed+=(_,_)=>AppTheme.Changed-=OnEffectsChanged;
        if(!AppTheme.GlassAvailable)failed();
        if(AppTheme.GlassAvailable) {
            try
            {
                if(Windows.System.DispatcherQueue.GetForCurrentThread() is null)
                {
                    var options=new BackdropQueueOptions { Size=Marshal.SizeOf<BackdropQueueOptions>(),ThreadType=2,ApartmentType=2 };
                    Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options,out var queue));
                    try {backdropQueue=MarshalInterface<Windows.System.DispatcherQueueController>.FromAbi(queue);} finally {Marshal.Release(queue);}
                }
                // An input-transparent native backing surface keeps Composition below the layered WPF/WebView UI.
                backdropSource=new HwndSource(new HwndSourceParameters("StorageBackdrop") {
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000000|0x80|0x20,Width=1,Height=1 });
                backdropSource.RootVisual=new System.Windows.Controls.Border { Background=Brushes.Transparent };
                backdropSource.CompositionTarget.BackgroundColor=Colors.Transparent;
                backdropSource.AddHook((IntPtr h,int message,IntPtr w,IntPtr l,ref bool handled)=>{
                    if(message==0x0084){handled=true;return new IntPtr(-1);}return IntPtr.Zero;
                });
                var margins=new BackdropMargins { Left=-1,Right=-1,Top=-1,Bottom=-1 };
                Marshal.ThrowExceptionForHR(DwmExtendFrameIntoClientArea(backdropSource.Handle,ref margins));
                int enable=1;
                Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(backdropSource.Handle,17,ref enable,sizeof(int)));
                backdropCompositor=new Compositor();
                backdropCompositor.As<IBackdropDesktopInterop>().CreateDesktopWindowTarget(backdropSource.Handle,false,out var raw);
                try {backdropTarget=MarshalInterface<DesktopWindowTarget>.FromAbi(raw);} finally {Marshal.Release(raw);}
                backdropVisual=backdropCompositor.CreateSpriteVisual();
                backdropVisual.Brush=backdropCompositor.CreateHostBackdropBrush();
                backdropGeometry=backdropCompositor.CreateRoundedRectangleGeometry();
                backdropVisual.Clip=backdropCompositor.CreateGeometricClip(backdropGeometry);
                backdropTarget.Root=backdropVisual;
                var helper=new WindowInteropHelper(window);previousBackdropOwner=helper.Owner;helper.Owner=backdropSource.Handle;
                ((HwndSource)PresentationSource.FromVisual(window)).AddHook((IntPtr h,int message,IntPtr w,IntPtr l,ref bool handled)=>{
                    if(message==0x0047)QueueBackdropUpdate();return IntPtr.Zero;
                });
                QueueBackdropUpdate();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                backdropError=ex.ToString();DisposeBackdrop();failed();
            }
        }
        window.Loaded += (_,_) => QueueBackdropUpdate();
        window.SizeChanged += (_,_) => QueueBackdropUpdate();
        window.DpiChanged += (_,_) => QueueBackdropUpdate();
        window.LocationChanged += (_,_) => QueueBackdropUpdate();
        window.IsVisibleChanged += (_,_) => QueueBackdropUpdate();
        window.StateChanged += (_,_) => QueueBackdropUpdate();
        window.Activated += (_,_) => UpdateBackdrop(true);
        var topmostChange=DependencyPropertyDescriptor.FromProperty(Window.TopmostProperty,typeof(Window));
        EventHandler updateTopmost=(_,_)=>UpdateBackdrop();
        topmostChange.AddValueChanged(window,updateTopmost);
        window.Closed += (_,_) => topmostChange.RemoveValueChanged(window,updateTopmost);
        window.Closed += (_,_) => Dispose();
    }
    private void OnEffectsChanged()=>UpdateBackdrop(true);
    private void DisposeBackdrop()
    {
        updates.Cancel();
        var helper=new WindowInteropHelper(window);
        if(backdropSource is not null&&helper.Handle!=IntPtr.Zero&&helper.Owner==backdropSource.Handle)helper.Owner=previousBackdropOwner;
        backdropTarget?.Dispose();backdropTarget=null;backdropVisual?.Dispose();backdropVisual=null;
        backdropGeometry?.Dispose();backdropGeometry=null;backdropCompositor?.Dispose();backdropCompositor=null;
        backdropSource?.Dispose();backdropSource=null;backdropPosition=null;
    }
    private void QueueBackdropUpdate() {UiPerformanceDiagnostics.Record("glass-queue");updates.Request();}
    private void UpdateBackdrop(bool force=false)
    {
        updates.Cancel();
        UiPerformanceDiagnostics.Record("glass-update");
        var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero||!BackdropGetWindowRect(handle,out var rect))return;
        float scale=(float)VisualTreeHelper.GetDpi(window).DpiScaleX;
        // Exclude the transparent margin from native hit testing, including windows in other processes.
        int inset=(int)Math.Round(WindowShape.Inset*scale),diameter=(int)Math.Round(WindowShape.Radius*2*scale);
        var requestedRegion=(rect.Right-rect.Left,rect.Bottom-rect.Top,inset,diameter);
        if(appliedRegion!=requestedRegion) {
            IntPtr region=BackdropCreateRoundRectRgn(inset,inset,requestedRegion.Item1-inset+1,requestedRegion.Item2-inset+1,diameter,diameter);
            if(region!=IntPtr.Zero){if(BackdropSetWindowRgn(handle,region,true)==0)BackdropDeleteObject(region);else appliedRegion=requestedRegion;}
        }
        if(backdropSource is null||backdropVisual is null||backdropGeometry is null)return;
        bool visible=window.IsVisible&&window.WindowState!=WindowState.Minimized&&AppTheme.GlassAvailable&&!GenieMotion.IsPresenting(window);
        var position=(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top,visible,window.Topmost);
        if(!force&&backdropPosition==position)return;backdropPosition=position;

        backdropVisual.Offset=new Vector3((float)WindowShape.Inset*scale,(float)WindowShape.Inset*scale,0);
        backdropVisual.Size=new Vector2(Math.Max(0,position.Item3-(float)WindowShape.Inset*2*scale),Math.Max(0,position.Item4-(float)WindowShape.Inset*2*scale));
        backdropGeometry.Size=backdropVisual.Size;backdropGeometry.CornerRadius=new Vector2((float)WindowShape.Radius*scale);
        BackdropSetWindowPos(backdropSource.Handle,new IntPtr(window.Topmost?-1:-2),position.Item1,position.Item2,position.Item3,position.Item4,0x10|(visible?0x40u:0x80u));

    }
    [StructLayout(LayoutKind.Sequential)]private struct BackdropQueueOptions {public int Size,ThreadType,ApartmentType;}
    [StructLayout(LayoutKind.Sequential)]private struct BackdropRect {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct BackdropMargins {public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")]private static extern int DwmExtendFrameIntoClientArea(IntPtr window,ref BackdropMargins margins);
    [DllImport("CoreMessaging.dll")]private static extern int CreateDispatcherQueueController(BackdropQueueOptions options,out IntPtr controller);
    [DllImport("dwmapi.dll")]private static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("user32.dll",EntryPoint="GetWindowRect")]private static extern bool BackdropGetWindowRect(IntPtr window,out BackdropRect rect);
    [DllImport("user32.dll",EntryPoint="SetWindowPos")]private static extern bool BackdropSetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("gdi32.dll",EntryPoint="CreateRoundRectRgn")]private static extern IntPtr BackdropCreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
    [DllImport("user32.dll",EntryPoint="SetWindowRgn")]private static extern int BackdropSetWindowRgn(IntPtr window,IntPtr region,bool redraw);
    [DllImport("gdi32.dll",EntryPoint="DeleteObject")]private static extern bool BackdropDeleteObject(IntPtr region);
    [ComImport,Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBackdropDesktopInterop {void CreateDesktopWindowTarget(IntPtr window,[MarshalAs(UnmanagedType.Bool)]bool topmost,out IntPtr target);}
}
