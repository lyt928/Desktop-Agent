using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace DesktopAgent.Appearance;

public class ProductWindow : Window
{
    private Border? glass;
    private System.Windows.Shapes.Rectangle? glowStart,glowEnd;
    private bool closing;
    /// <summary>Title bar height without its 1px bottom rule (rule 2-1).</summary>
    public const double TitlebarHeight=48;
    public bool Headerless { get; set; }
    /// <summary>Adds the "always on top" pin button left of the window buttons. Set before the window is shown.</summary>
    public bool ShowPinButton { get; set; }
    public bool PreserveSurface { get; set; }
    internal bool SkipEntrance { get; set; }
    internal bool LocalMotion { get; set; }
    public ProductWindow()
    {
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;
        FontFamily=AppTheme.Font;FontSize=14;
        SetResourceReference(ForegroundProperty,"Theme.ink");
        SourceInitialized+=(_,_)=>BuildFrame();
        IsVisibleChanged+=(_,_)=> {
            // Restore a transparent hide first, so the open motion records the real opacity.
            if(IsVisible){CancelCleanHide();WindowMotion.ReserveOrigin(this);if(!SkipEntrance)WindowMotion.PrepareOpen(this);}
            if(IsVisible && !SkipEntrance) Dispatcher.InvokeAsync(()=> { if(IsVisible && glass is not null&&WindowMotion.IsPreparing(this)) WindowMotion.Open(this); },System.Windows.Threading.DispatcherPriority.ContextIdle);
            // Stopping a motion restores the window's opacity; a transparent hide keeps 0 until shown again.
            else if(!IsVisible&&!closing){WindowMotion.Stop(this);if(hiddenTransparent)Opacity=0;}
        };
        PreviewKeyDown+=(_,_)=>WindowMotion.Stop(this);
        PreviewMouseDown+=(_,_)=>WindowMotion.Stop(this);
        LocationChanged+=(_,_)=>{if(WindowMotion.IsActive(this))WindowMotion.Stop(this);};
        SizeChanged+=(_,_)=>{if(WindowMotion.IsActive(this))WindowMotion.Stop(this);};
        DpiChanged+=(_,_)=>{if(WindowMotion.IsActive(this))WindowMotion.Stop(this);};
        Closed+=(_,_)=> {if(!closing)WindowMotion.Stop(this);};
        Loaded+=(_,_)=>ThemeElements.ApplyTree(this);
    }
    private int cleanHideTicket;
    private bool hiddenTransparent;

    /// <summary>
    /// Hides a window that is kept for reuse (closing it only hides it) without leaving its last opaque frame behind.
    /// Windows shows a hidden layered window's last frame again on the next Show(), before the open motion's
    /// transparent start applies, so hiding it opaque flashed the old window once on every reopen (2026-11-19:
    /// menu, 펫 창고, 타이머, 회의록). The window first presents a fully transparent frame, then hides.
    /// Showing it again restores the opacity (see <see cref="CancelCleanHide"/>).
    /// </summary>
    internal async void HideClean()
    {
        int ticket=++cleanHideTicket;
        if(!IsVisible){Hide();return;}
        if(WindowMotion.IsPreparing(this))WindowMotion.ReleasePreparation(this);
        hiddenTransparent=true;Opacity=0;
        await WindowMotion.FramesAsync(2);
        if(ticket==cleanHideTicket&&IsVisible)Hide();
    }

    /// <summary>
    /// Undoes <see cref="HideClean"/>: runs automatically when the window becomes visible again; call it before Show()
    /// as well when the window may be reopened while the hide is still waiting for its transparent frame.
    /// Kept windows are fully opaque when shown, so the opacity goes back to 1.
    /// </summary>
    internal void CancelCleanHide()
    {
        cleanHideTicket++;
        if(hiddenTransparent){hiddenTransparent=false;Opacity=1;}
    }

    private void BuildFrame()
    {
        if(PreserveSurface||glass is not null || Content is not UIElement body)return;
        bool hadTitlebar=!Headerless;
        if(hadTitlebar&&SizeToContent==SizeToContent.Manual&&double.IsFinite(Height))Height=Math.Min(Height+TitlebarHeight+1,SystemParameters.WorkArea.Height);
        WindowStyle=WindowStyle.None;Background=Brushes.Transparent;
        Content=null;
        var layout=new DockPanel { LastChildFill=true };
        if(hadTitlebar) {
            // Window frame (rule 2-1): 48px title bar, 1px rule below, 32px quiet icon buttons (Lucide).
            // Minimize/maximize only on resizable windows; small fixed windows get close only.
            var header=new DockPanel { Height=TitlebarHeight,Margin=new Thickness(16,0,8,0),LastChildFill=true,Background=Brushes.Transparent };
            Button WindowButton(string name,string icon,Action action) {
                var button=new Button {Margin=new Thickness(8,0,0,0)};
                button.SetResourceReference(StyleProperty,"Ui.Button.Icon");Label(button,name,icon);
                button.Click+=(_,_)=>action();DockPanel.SetDock(button,Dock.Right);header.Children.Add(button);
                return button;
            }
            static void Label(Button button,string name,string icon) {
                button.ToolTip=name;UiPart.SetIcon(button,icon);System.Windows.Automation.AutomationProperties.SetName(button,name);
            }
            WindowButton("닫기","x",Close);
            bool resizable=ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
            if(resizable) {
                // Rule 2-1 exception: 12-wide window-maximize / window-restore instead of Lucide square, swapped with the state.
                var maximize=WindowButton("최대화","window-maximize",()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
                void ShowState() {if(WindowState==WindowState.Maximized)Label(maximize,"이전 크기","window-restore");else Label(maximize,"최대화","window-maximize");}
                ShowState();StateChanged+=(_,_)=>ShowState();
                WindowButton("최소화","minus",()=>WindowState=WindowState.Minimized);
            }
            // Fixed-size windows that may minimize (타이머, 7-5a): minimize without maximize.
            else if(ResizeMode==ResizeMode.CanMinimize)WindowButton("최소화","minus",()=>WindowState=WindowState.Minimized);
            if(ShowPinButton) {
                // Common "always on top" button (7-1a): Lucide pin, marked with the selected fill while pinned.
                var pin=WindowButton("항상 위에 표시","pin",()=>Topmost=!Topmost);
                void ShowPin() {
                    Label(pin,Topmost?"항상 위 해제":"항상 위에 표시","pin");
                    if(Topmost)pin.SetResourceReference(Control.BackgroundProperty,"Theme.selected");else pin.ClearValue(Control.BackgroundProperty);
                }
                ShowPin();
                DependencyPropertyDescriptor.FromProperty(TopmostProperty,typeof(Window)).AddValueChanged(this,(_,_)=>ShowPin());
            }
            // Window title: Galmuri11 24px (pixel grid). Tagged so the shared typography pass keeps it.
            var label=new TextBlock { Text=Title,Tag="ThemeTitle",FontFamily=AppTheme.PixelFont,FontSize=24,FontWeight=FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis };
            header.Children.Add(label);
            var bar=new Border {Child=header,BorderThickness=new Thickness(0,0,0,1),Background=Brushes.Transparent};
            bar.SetResourceReference(Border.BorderBrushProperty,"Theme.rule");
            bar.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource==label||e.OriginalSource==header||e.OriginalSource==bar){WindowMotion.Stop(this);if(e.ClickCount==2&&resizable)WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;else DragMove();}};
            DockPanel.SetDock(bar,Dock.Top);layout.Children.Add(bar);
        }
        layout.Children.Add(body);
        // G2 surface: the two glows sit under the content, inside the 1px B2 border (the padding box).
        glowStart=new System.Windows.Shapes.Rectangle {IsHitTestVisible=false};glowEnd=new System.Windows.Shapes.Rectangle {IsHitTestVisible=false};
        var surface=new Grid();surface.Children.Add(glowStart);surface.Children.Add(glowEnd);surface.Children.Add(layout);
        surface.SizeChanged+=(_,_)=>PaintGlow();
        glass=new Border { Tag="ThemeSurface",CornerRadius=new CornerRadius(WindowShape.Radius),BorderThickness=new Thickness(1),Child=surface,SnapsToDevicePixels=true };
        glass.SizeChanged+=(_,_)=>glass.Clip=new RectangleGeometry(new Rect(0,0,glass.ActualWidth,glass.ActualHeight),WindowShape.Radius,WindowShape.Radius);
        SetSurface();
        Content=glass;
        WindowChrome.SetWindowChrome(this,new WindowChrome { CaptionHeight=0,ResizeBorderThickness=ResizeMode==ResizeMode.NoResize?new Thickness(0):new Thickness(8),GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false });
        AppTheme.Changed+=ThemeChanged;
        Closed+=(_,_)=>AppTheme.Changed-=ThemeChanged;
    }
    private void ThemeChanged() {WindowMotion.Stop(this);SetSurface();}
    /// <summary>
    /// Design rule chapter 2: a fully opaque theme surface (--solid; 2026-11-14, the desktop must not show
    /// through), a G2 two-colour glow on top and a B2 135deg accent -> accent-2 1px border.
    /// High contrast drops both gradients for the solid surface and the plain edge.
    /// </summary>
    private void SetSurface()
    {
        if(glass is null)return;
        bool contrast=SystemParameters.HighContrast;
        if(glowStart is not null&&glowEnd is not null)glowStart.Visibility=glowEnd.Visibility=contrast?Visibility.Collapsed:Visibility.Visible;
        if(contrast) {
            glass.SetResourceReference(Border.BackgroundProperty,"Theme.solid");
            glass.SetResourceReference(Border.BorderBrushProperty,"Theme.edge");
            return;
        }
        var background=new SolidColorBrush(Token("--solid"));background.Freeze();glass.Background=background;
        var border=new LinearGradientBrush(Token("--accent"),Token("--accent-2"),new Point(0,0),new Point(1,1));border.Freeze();glass.BorderBrush=border;
        PaintGlow();
    }
    private static Color Token(string key)
    {
        var tokens=AppTheme.Current.Tokens;
        return AppTheme.Parse(tokens.TryGetValue(key,out var value)?value:tokens["--accent"]);
    }
    private void PaintGlow()
    {
        if(glowStart is null||glowEnd is null||SystemParameters.HighContrast)return;
        double width=glowStart.ActualWidth,height=glowStart.ActualHeight;
        if(width<=0||height<=0)return;
        // CSS radial-gradient(circle at corner): farthest-corner radius, fading out at 60%.
        double radius=Math.Sqrt(width*width+height*height);bool dark=AppTheme.Current.Dark;
        glowStart.Fill=Glow(Token("--accent"),dark?.22:.20,new Point(0,0),radius);
        glowEnd.Fill=Glow(Token("--accent-2"),dark?.26:.22,new Point(width,height),radius);
    }
    private static Brush Glow(Color color,double alpha,Point center,double radius)
    {
        var brush=new RadialGradientBrush {MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=radius,RadiusY=radius};
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(alpha*255),color.R,color.G,color.B),0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,color.R,color.G,color.B),.6));
        brush.Freeze();return brush;
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if(!e.Cancel&&!closing) {closing=true;if(!SkipEntrance)WindowMotion.Close(this);}
    }
    public static System.Windows.Shapes.Path DrawIcon(string data)
    {
        var path=new System.Windows.Shapes.Path {Data=Geometry.Parse(data),StrokeThickness=1.6,Stretch=Stretch.Uniform,Width=16,Height=16};
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Theme.ink");return path;
    }
}

internal static class ThemeElements
{
    internal static void ApplyCalendar(System.Windows.Controls.Calendar calendar)
    {
        calendar.ApplyTemplate();calendar.UpdateLayout();
        calendar.CalendarDayButtonStyle=Application.Current.TryFindResource(typeof(CalendarDayButton)) as Style;
        calendar.CalendarButtonStyle=Application.Current.TryFindResource(typeof(CalendarButton)) as Style;
        // DatePicker installs explicit Aero styles inside its separate popup HWND.
        // Replace their paint/templates while retaining the actual calendar's date and keyboard logic.
        void Paint(DependencyObject node) {
            if(node is Button button) {
                var type=button is CalendarDayButton?typeof(CalendarDayButton):button is CalendarButton?typeof(CalendarButton):typeof(Button);
                button.ClearValue(Control.TemplateProperty);button.ClearValue(Control.ForegroundProperty);button.ClearValue(Control.BackgroundProperty);
                if(Application.Current.TryFindResource(type) is Style style)button.Style=style;
                if(type==typeof(Button)){button.Foreground=AppTheme.Brush("ink");button.Background=AppTheme.Brush("hover");}
                button.FontFamily=AppTheme.Font;button.FontSize=13;button.Padding=new Thickness(3);button.ApplyTemplate();
                if(button.Name=="PART_PreviousButton")button.Content=ProductWindow.DrawIcon("M 12,3 L 5,10 L 12,17");
                if(button.Name=="PART_NextButton")button.Content=ProductWindow.DrawIcon("M 5,3 L 12,10 L 5,17");
                if(type!=typeof(Button))return;
            }
            if(node is TextBlock text){text.FontFamily=AppTheme.Font;text.Foreground=AppTheme.Brush("ink");}
            if(node is Control control){control.Background=AppTheme.Brush("solid");control.Foreground=AppTheme.Brush("ink");control.BorderBrush=AppTheme.Brush("edge");control.FontFamily=AppTheme.Font;}
            if(node is Border border){border.Background=AppTheme.Brush("solid");border.BorderBrush=AppTheme.Brush("edge");border.CornerRadius=new CornerRadius(10);}
            if(node is Panel panel)panel.Background=Brushes.Transparent;
            if(node is System.Windows.Shapes.Shape shape) {
                SolidColorBrush PaintBrush(string role) {var brush=new SolidColorBrush();System.Windows.Data.BindingOperations.SetBinding(brush,SolidColorBrush.ColorProperty,new System.Windows.Data.Binding("Color"){Source=AppTheme.Brush(role)});return brush;}
                bool backdrop=shape is System.Windows.Shapes.Rectangle or System.Windows.Shapes.Ellipse;
                if(shape.Fill is not null&&shape.Fill is not SolidColorBrush {Color.A:0})shape.Fill=PaintBrush(backdrop?"solid":"ink");
                if(shape.Stroke is not null&&shape.Stroke is not SolidColorBrush {Color.A:0})shape.Stroke=PaintBrush(backdrop?"edge":"ink");
            }
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)Paint(VisualTreeHelper.GetChild(node,i));
        }
        Paint(calendar);
    }
    internal static void ApplyTree(DependencyObject node)
    {
        if(node is FrameworkElement element){element.ClearValue(AppliedProperty);Apply(element);}
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)ApplyTree(VisualTreeHelper.GetChild(node,i));
    }
    private static readonly DependencyProperty AppliedProperty=DependencyProperty.RegisterAttached("Applied",typeof(bool),typeof(ThemeElements),new PropertyMetadata(false));
    private static readonly DependencyProperty CalendarHookProperty=DependencyProperty.RegisterAttached("CalendarHook",typeof(bool),typeof(ThemeElements),new PropertyMetadata(false));
    internal static void Apply(FrameworkElement element)
    {
        if((bool)element.GetValue(AppliedProperty)||(element.TemplatedParent is not null and not ContentPresenter)||element is Window||element.Tag as string is "ThemeSwatch" or "ThemeSurface" or "ThemeTitle")return;
        element.SetValue(AppliedProperty,true);
        // The character's pixels stay intact; only its text/badges use the common typography.
        bool character=Window.GetWindow(element) is CharacterWindow;
        if(element is Control control) {
            if(control is DatePicker picker&&control is not ThemedDatePicker&&!(bool)picker.GetValue(CalendarHookProperty)) {
                picker.SetValue(CalendarHookProperty,true);
                picker.CalendarOpened+=(_,_)=>picker.Dispatcher.InvokeAsync(()=> {
                    if(picker.Template.FindName("PART_Popup",picker) is Popup {Child:System.Windows.Controls.Calendar calendar})ApplyCalendar(calendar);
                },System.Windows.Threading.DispatcherPriority.Loaded);
            }
            // Ui.* parts set their own face (the status action uses Galmuri Mono).
            if(UiPart.GetKind(control) is null)control.FontFamily=AppTheme.Font;
            if(control is not ButtonBase)control.FontSize=Math.Max(12,control.FontSize);
            // Ui.* part styles (Controls.xaml) carry their own sizes; only older buttons get the compact padding.
            // Pressing shows the pressed colour of the style (rule 2-1); the old press-and-overshoot scale is gone.
            if(!character&&UiPart.GetKind(control) is null) {
                if(control is Button b) {b.BorderThickness=new Thickness(1);if(b.Height>=28||double.IsNaN(b.Height))b.Padding=new Thickness(Math.Min(10,b.Padding.Left),Math.Min(6,b.Padding.Top),Math.Min(10,b.Padding.Right),Math.Min(6,b.Padding.Bottom));}
                if(control is Button small&&double.IsFinite(small.Width)&&small.Width<64){small.Padding=new Thickness(0);small.MinHeight=0;small.MinWidth=0;}
                if(control is TextBox box&&double.IsFinite(box.Height)&&box.Height<44)box.Padding=new Thickness(5,2,5,2);
            }
        }
        if(element is TextBlock text) {
            // Rule 2: nothing under 11px. 11px is allowed (calendar lines, captions); older text below 11 still becomes 12 as before.
            text.FontFamily=AppTheme.Font;if(text.FontSize<11)text.FontSize=12;
        }
    }
}
