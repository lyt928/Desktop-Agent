using DesktopAgent.Common.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Platform;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms=System.Windows.Forms;

namespace DesktopAgent;

/// <summary>One prewarmed local web surface. Dismiss hides it; Close releases it at shutdown.</summary>
public sealed class GlassMenuWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Action settings, exit;
    private System.Drawing.Point anchor;
    private string? initialGroup;
    private readonly string profile;
    private readonly WebView2CompositionControl web=new();
    private readonly TaskCompletionSource ready=new();
    private readonly TaskCompletionSource loaded=new();
    private Task? preparation;
    private bool closing, open, ownsMenuPause;
    private int generation;
    private object? layout;
    public Task Ready=>ready.Task;
    public bool IsPrepared=>ready.Task.IsCompletedSuccessfully&&LoadError==null&&!closing;
    public bool IsMenuOpen=>open;
    public string? LoadError{get;private set;}
    public event Action? Unavailable;

    public GlassMenuWindow(CharacterWindow character,Action settings,Action exit,
        System.Drawing.Point anchor,string? initialGroup=null,string? profile=null)
    {
        this.character=character;this.settings=settings;this.exit=exit;this.anchor=anchor;this.initialGroup=initialGroup;
        void VisibilityChanged(){if(open)Dismiss(false);if(IsPrepared)Publish("model");}
        MenuVisibility.Changed+=VisibilityChanged;
        Closed+=(_,_)=>MenuVisibility.Changed-=VisibilityChanged;
        this.profile=profile??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopAgent","MenuWebView");
        Title="메뉴";Width=420;Height=320;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true;Background=Brushes.Transparent;ShowInTaskbar=false;
        ShowActivated=false;Opacity=0;
        web.DefaultBackgroundColor=System.Drawing.Color.Transparent;Content=web;
        SourceInitialized+=(_,_)=>NativeWindow.SetMenuPassive(new WindowInteropHelper(this).Handle,true);
        Loaded+=(_,_)=>loaded.TrySetResult();
        Deactivated+=(_,_)=>{if(open&&!closing)Dismiss(false);};
        PreviewKeyDown+=async(_,e)=>{
            if(e.Key!=Key.Escape||!open)return;
            e.Handled=true;
            try{await web.CoreWebView2.ExecuteScriptAsync("back()");}catch(InvalidOperationException){Dismiss(false);}
        };
        Closed+=(_,_)=>{
            ready.TrySetCanceled();loaded.TrySetCanceled();web.Dispose();
            if(ownsMenuPause)character.SetMenuOpen(false);
            open=false;
        };
    }

    public Task PrepareAsync()=>preparation??=InitializeAsync();

    private async Task InitializeAsync()
    {
        try
        {
            // A transparent, passive first Show creates the WPF source required by WebView2.
            // It never activates or accepts input and is hidden once the page is prepared.
            if(File.Exists(profile))throw new IOException("WebView profile path is a file.");
            Show();await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var core = await LocalWebSurface.InitializeAsync(web, profile, TimeSpan.FromSeconds(8), () => closing);
            if (core is null) return;
            LocalWebSurface.Configure(core, "menu.local", Trusted, disableZoom: true);
            core.ProcessFailed+=(_,_)=>{ LocalDiagnostics.Record(FailureArea.MenuProcess); Fail("웹 메뉴가 중단되었습니다."); };
            core.WebMessageReceived+=(_,e)=>{if(!closing&&Trusted(e.Source))Receive(e.WebMessageAsJson);};
            Appearance.WebTheme.Connect(this,core,Trusted);
            core.Navigate("https://menu.local/index.html");
            await Ready.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {LocalDiagnostics.Record(FailureArea.MenuInitialize, e); if(!closing)Fail("웹 메뉴를 준비할 수 없습니다.");}
    }

    public bool Open(System.Drawing.Point? point=null,string? group=null)
    {
        if(!IsPrepared)return false;
        if(point.HasValue)anchor=point.Value;
        initialGroup=group;generation++;
        var handle=new WindowInteropHelper(this).Handle;
        System.Drawing.Rectangle? pet=character.IsVisible?NativeWindow.Bounds(new WindowInteropHelper(character).Handle):null;
        var origin=pet is { } p?new System.Drawing.Point(p.Left+p.Width/2,p.Top+p.Height/2):anchor;
        var work=Forms.Screen.FromPoint(origin).WorkingArea;
        var dpi=VisualTreeHelper.GetDpi(this);
        // CSS metrics from menu.css: 34px per row (32 + 2 gap), 152px of title, search, rules, character row and footer.
        int rows=FeatureCatalog.MenuGroups.Count;
        int submenuRows=Math.Max(FeatureCatalog.MenuGroups.Select(g=>g.Entries.Count).DefaultIfEmpty(0).Max(),Controls().Length);
        double mainHeight=rows*34+152, height=Math.Max(mainHeight,submenuRows*34+10);
        var arrangement=MenuPlacement.Arrange(work,pet,origin,(int)(200*dpi.DpiScaleX),(int)(200*dpi.DpiScaleX),
            (int)Math.Ceiling(mainHeight*dpi.DpiScaleY),(int)Math.Ceiling(height*dpi.DpiScaleY),(int)(10*dpi.DpiScaleX),(int)(12*dpi.DpiScaleX));
        var placement=arrangement.Viewport;
        Width=placement.Width/dpi.DpiScaleX;Height=placement.Height/dpi.DpiScaleY;
        NativeWindow.PlaceMenu(handle,placement.Left,placement.Top,work);
        object Box(System.Drawing.Rectangle r)=>new{x=r.X/dpi.DpiScaleX,y=r.Y/dpi.DpiScaleY,width=r.Width/dpi.DpiScaleX,height=r.Height/dpi.DpiScaleY};
        layout=new{main=Box(arrangement.Main),side=arrangement.MenuLeftOfCharacter?"left":"right",submenu=arrangement.SubmenuLeft?"left":"right"};
        var local=PointFromScreen(new Point(origin.X,origin.Y));
        open=true;ownsMenuPause=true;character.SetMenuOpen(true);web.IsHitTestVisible=true;
        Publish("open",new{x=local.X,y=local.Y});
        // Keep the old composition texture invisible until this generation's initial
        // animation frame has reached the page compositor.
        NativeWindow.SetMenuPassive(handle,false);ShowActivated=true;Opacity=.01;Topmost=true;
        Show();Activate();web.Focus();
        _=CheckPresentationAsync(generation);
        return true;
    }

    private async Task CheckPresentationAsync(int ticket)
    {
        await Task.Delay(3000);
        if(!closing&&open&&generation==ticket&&Opacity<.02)Fail("메뉴 화면을 표시하지 못했습니다.");
    }

    private static async Task PresentationFramesAsync()
    {
        var painted=new TaskCompletionSource();int frames=0;
        EventHandler render=(_,_)=>{if(++frames==2)painted.TrySetResult();};
        CompositionTarget.Rendering+=render;
        try {await Task.WhenAny(painted.Task,Task.Delay(250));}
        finally {CompositionTarget.Rendering-=render;}
    }

    public void Dismiss(bool animate=true)
    {
        if(!open||closing)return;
        open=false;int ticket=++generation;web.IsHitTestVisible=false;
        if(!animate){HideNow(ticket);return;}
        Post(new{type="dismiss",generation=ticket});
        _=HideAfterTimeoutAsync(ticket);
    }

    private async Task HideAfterTimeoutAsync(int ticket)
    {await Task.Delay(240);HideNow(ticket);}

    private void HideNow(int ticket)
    {
        if(closing||open||ticket!=generation)return;
        if(web.CoreWebView2!=null)Post(new{type="sleep"});
        Hide();Opacity=0;Topmost=false;
        var handle=new WindowInteropHelper(this).Handle;
        if(handle!=IntPtr.Zero)NativeWindow.SetMenuPassive(handle,true);
        if(ownsMenuPause){ownsMenuPause=false;character.SetMenuOpen(false);}
    }

    private void Fail(string message)
    {
        if(closing||LoadError!=null)return;
        LoadError=message;bool wasOpen=open;open=false;generation++;
        HideNow(generation);ready.TrySetException(new InvalidOperationException(message));
        if(wasOpen)Unavailable?.Invoke();
    }

    private static bool Trusted(string uri) => LocalWebSurface.IsTrusted(uri, "menu.local");

    private async void Receive(string json)
    {
        try
        {
            using var document=JsonDocument.Parse(json);var root=document.RootElement;
            string? type=root.GetProperty("type").GetString();
            if(type=="appearance-ready")return;
            if(type=="ready"){Publish("model");return;}
            if(type=="prepared"){
                if(!ready.Task.IsCompleted){Hide();ready.TrySetResult();}return;
            }
            if(type=="dismissed"){
                if(root.TryGetProperty("generation",out var t)&&t.TryGetInt32(out int ticket))HideNow(ticket);
                return;
            }
            if(type=="presented"){
                if(open&&root.TryGetProperty("generation",out var shown)&&shown.TryGetInt32(out int ticket)&&ticket==generation){
                    // Let the composition control consume the new transparent first frame.
                    await PresentationFramesAsync();
                    if(open&&!closing&&ticket==generation){Opacity=1;Post(new{type="reveal",generation=ticket});}
                }
                return;
            }
            // A sleeping/preparing web surface cannot dispatch app commands.
            if(!open||!IsPrepared)return;
            string? id=root.TryGetProperty("id",out var value)?value.GetString():null;
            if(type=="theme-next"){_ = NextThemeAsync();return;}
            Point? origin=null;
            if((type=="feature"||type=="settings")&&root.TryGetProperty("origin",out var source)&&source.ValueKind==JsonValueKind.Object&&source.TryGetProperty("x",out var xx)&&source.TryGetProperty("y",out var yy)&&xx.TryGetDouble(out var x)&&yy.TryGetDouble(out var y)&&double.IsFinite(x)&&double.IsFinite(y)&&x>=0&&y>=0&&x<=ActualWidth&&y<=ActualHeight)origin=new Point(x,y);
            Action? action=type switch{
                "close"=>()=>Dismiss(),"settings"=>settings,"exit"=>exit,
                "manual"=>character.ToggleManualControl,"dance"=>character.StartDance,"hide"=>character.Hide,
                "watch"=>()=>character.ToggleMode(CompanionMode.WatchTogether),
                "focus"=>()=>character.ToggleMode(CompanionMode.Focus),
                "restore"=>()=>{character.Show();character.ReturnToPrimaryScreen();},
                "feature"=>FeatureCatalog.MenuGroups.SelectMany(g=>g.Entries).FirstOrDefault(f=>f.Id==id&&f.CanOpen)?.Open,
                _=>null};
            if(action==null){Error("실행할 수 없는 항목입니다.");return;}
            if(type=="close"){action();return;}
            if(origin is Point local) {
                int ticket=generation;
                System.Windows.Media.Imaging.BitmapSource? icon=null;
                if(!Appearance.AppTheme.ReducedMotion)try {
                    using var image=new MemoryStream();await CaptureAsync(image);image.Position=0;
                    var frame=System.Windows.Media.Imaging.BitmapFrame.Create(image,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    double scale=frame.PixelWidth/ActualWidth;int size=Math.Max(1,(int)Math.Round(32*scale));
                    int left=Math.Clamp((int)Math.Round(local.X*scale)-size/2,0,Math.Max(0,frame.PixelWidth-size));
                    int top=Math.Clamp((int)Math.Round(local.Y*scale)-size/2,0,Math.Max(0,frame.PixelHeight-size));
                    icon=new System.Windows.Media.Imaging.CroppedBitmap(frame,new Int32Rect(left,top,Math.Min(size,frame.PixelWidth-left),Math.Min(size,frame.PixelHeight-top)));icon.Freeze();
                }catch(Exception e) when(e is InvalidOperationException or System.Runtime.InteropServices.COMException){}
                if(!open||closing||ticket!=generation)return;
                Appearance.GenieMotion.From(PointToScreen(local),icon);
            }
            Dismiss(false);action();
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException)
        {if(open)Error("요청을 처리할 수 없습니다.");}
    }

    private async Task NextThemeAsync()
    {
        int index=Appearance.AppTheme.Palettes.ToList().FindIndex(p=>p.Id==Appearance.AppTheme.Current.Id);
        try {await Appearance.AppTheme.SaveAsync(Appearance.AppTheme.Palettes[(index+1)%Appearance.AppTheme.Palettes.Count].Id);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Error("테마를 저장하지 못했습니다. 설정에서 다시 선택해 주세요.");}
    }
    private object[] Controls()=>new object[]{
            new{id="watch",type="watch",label="같이 보기",enabled=true,status=character.Mode==CompanionMode.WatchTogether?"켜짐":""},
            new{id="focus",type="focus",label="집중",enabled=true,status=character.Mode==CompanionMode.Focus?"켜짐":""},
            new{id="manual",type="manual",label="직접 조작",enabled=true,status="방향키 이동 · Esc 종료"},
            new{id="dance",type="dance",label="Dance",enabled=true,status=character.Mode==CompanionMode.Dance?"재생 중 · 누르면 중지":"10초 춤추기"},
            new{id="hide",type="hide",label="숨기기",enabled=true,status=""},
            new{id="restore",type="restore",label="주 화면으로 가져오기",enabled=true,status=""},
            new{id="exit",type="exit",label="앱 종료",enabled=true,status=""}};

    private void Publish(string type,object? origin=null)
    {
        var controls=Controls();
        Post(new{type,generation,origin,layout,initialGroup,controls,groups=FeatureCatalog.MenuGroups.Select(g=>new{id=g.Id,label=g.Label,directFeatureId=g.DirectEntry?.Id,
            entries=g.Entries.Select(f=>new{id=f.Id,label=f.Label,enabled=f.CanOpen,status=f.CanOpen?"":f.Status})})});
    }

    private void Post(object value){if(!closing&&web.CoreWebView2!=null)web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value));}
    private void Error(string message)=>Post(new{type="error",message});
    public Task<string> EvaluateScriptAsync(string script)=>web.CoreWebView2.ExecuteScriptAsync(script);
    public Task CaptureAsync(Stream output)=>web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
    protected override void OnClosing(CancelEventArgs e){closing=true;generation++;base.OnClosing(e);if(e.Cancel)closing=false;}
}
