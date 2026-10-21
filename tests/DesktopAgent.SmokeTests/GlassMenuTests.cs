using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features.Timer;
using Microsoft.Web.WebView2.Wpf;
using Forms=System.Windows.Forms;
using RectD=System.Drawing.Rectangle;
using PointD=System.Drawing.Point;

internal static class GlassMenuTests
{
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
    private static IntPtr Handle(Window w)=>new WindowInteropHelper(w).Handle;
    private static RectD Bounds(Window w){GetWindowRect(Handle(w),out var r);return RectD.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);}
    private static void Check(bool pass,string name){if(!pass)throw new Exception("Glass menu: "+name);Console.WriteLine("PASS glass: "+name);}
    private static async Task Until(Func<Task<bool>> condition)
    {
        var end=DateTime.UtcNow.AddSeconds(15);
        while(!await condition()){if(DateTime.UtcNow>end)throw new TimeoutException("Glass menu condition timed out");await Task.Delay(30);}
    }
    public static async Task WaitReady(GlassMenuWindow menu)
    {
        await menu.PrepareAsync();await menu.Ready.WaitAsync(TimeSpan.FromSeconds(25));
        await Until(async()=>await menu.EvaluateScriptAsync("document.body.dataset.ready")=="\"true\"");
    }
    private static Task View(GlassMenuWindow menu,string view)=>Until(async()=>await menu.EvaluateScriptAsync("document.body.dataset.view")=="\""+view+"\"");
    private static Task Settled(GlassMenuWindow menu)=>Until(async()=>await menu.EvaluateScriptAsync("document.getAnimations().length")=="0");
    private static async Task DirectGroup(GlassMenuWindow menu, FeatureGroup group)
    {
        var mode=await menu.EvaluateScriptAsync("document.body.dataset.mode");
        await menu.EvaluateScriptAsync($"document.querySelector('[data-group={group.Id}]').click();window.directView=document.body.dataset.view");
        await Until(()=>Task.FromResult(!menu.IsVisible&&Application.Current.Windows.OfType<Window>().Any(w=>w.IsVisible&&
            (group.Id=="Files"?w is DesktopAgent.Features.FileOrganization.StorageWindow:w is DesktopAgent.Features.Chat.ChatWindow))));
        Check(await menu.EvaluateScriptAsync("window.directView")=="\"root\"","single selection skips detail and opens real window "+group.Id+" / "+mode);
        foreach(var window in Application.Current.Windows.OfType<Window>().Where(w=>group.Id=="Files"?
            w is DesktopAgent.Features.FileOrganization.StorageWindow:w is DesktopAgent.Features.Chat.ChatWindow).ToArray())window.Hide();
        menu.Open();await View(menu,"root");
        Check(await menu.EvaluateScriptAsync("document.body.dataset.mode")==mode,"direct feature reopen restores menu form "+group.Id);
    }
    private static async Task<RectD> ElementBounds(GlassMenuWindow menu,string id)
    {
        using var json=JsonDocument.Parse(await menu.EvaluateScriptAsync($"document.getElementById('{id}').getBoundingClientRect().toJSON()"));
        var r=json.RootElement;var a=menu.PointToScreen(new Point(r.GetProperty("x").GetDouble(),r.GetProperty("y").GetDouble()));
        var b=menu.PointToScreen(new Point(r.GetProperty("right").GetDouble(),r.GetProperty("bottom").GetDouble()));
        return RectD.FromLTRB((int)Math.Round(a.X),(int)Math.Round(a.Y),(int)Math.Round(b.X),(int)Math.Round(b.Y));
    }
    private static RenderTargetBitmap Render(Window w)
    {
        var d=VisualTreeHelper.GetDpi(w);
        var b=new RenderTargetBitmap((int)(w.ActualWidth*d.DpiScaleX),(int)(w.ActualHeight*d.DpiScaleY),96*d.DpiScaleX,96*d.DpiScaleY,PixelFormats.Pbgra32);b.Render(w);return b;
    }
    private static void Save(BitmapSource b,string path)
    {var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=File.Create(path);e.Save(s);}
    private static async Task FirstFrame(GlassMenuWindow menu,Stopwatch clock)
    {
        await Until(()=>{
            var frame=Render(menu);var pixels=new byte[frame.PixelWidth*frame.PixelHeight*4];frame.CopyPixels(pixels,frame.PixelWidth*4,0);
            return Task.FromResult(Enumerable.Range(0,pixels.Length/4).Any(i=>pixels[i*4+3]>10));
        });
        Console.WriteLine("MENU timing first nontransparent WPF frame from prepared open: "+clock.ElapsedMilliseconds+" ms");
    }
    private static BitmapSource Scene(GlassMenuWindow menu,CharacterWindow character,string path)
    {
        // Render only our own WPF visuals; this is not a desktop screenshot.
        var m=Bounds(menu);var p=Bounds(character);var all=RectD.Union(m,p);
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){
            dc.DrawRectangle(Brushes.SlateGray,null,new Rect(0,0,all.Width,all.Height));
            dc.DrawImage(Render(menu),new Rect(m.X-all.X,m.Y-all.Y,m.Width,m.Height));
            dc.DrawImage(Render(character),new Rect(p.X-all.X,p.Y-all.Y,p.Width,p.Height));
        }
        var b=new RenderTargetBitmap(all.Width,all.Height,96,96,PixelFormats.Pbgra32);b.Render(visual);Save(b,path);return b;
    }
    private static async Task OpeningEvidence(GlassMenuWindow menu,CharacterWindow character,string output,string mode)
    {
        menu.Dismiss(false);menu.Open();await View(menu,"root");await Until(()=>Task.FromResult(menu.Opacity==1));
        await menu.EvaluateScriptAsync("window.opening=[...running.values()].map(r=>r.animation);opening.forEach(a=>{a.pause();a.currentTime=0})");
        var frames=new System.Collections.Generic.List<BitmapSource>();
        var times=new[]{100,280,440,700};
        foreach(int time in times){
            await menu.EvaluateScriptAsync($"opening.forEach(a=>a.currentTime={time})");await Task.Delay(70);
            frames.Add(Scene(menu,character,Path.Combine(output,$"opening-{mode}-{time}.png")));
            if(time==280){
                Check(await menu.EvaluateScriptAsync("getComputedStyle(document.querySelector('.group')).transform!=='none'&&Number(getComputedStyle(document.querySelector('.group')).opacity)>.1")=="true","opening movement remains visible at 280ms "+mode);
                Check(await menu.EvaluateScriptAsync("!document.querySelector('#root').inert")=="true","opening keeps feature selection available "+mode);
            }
        }
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){
            for(int i=0;i<frames.Count;i++)dc.DrawImage(frames[i],new Rect(i*frames[0].PixelWidth*.5,0,frames[i].PixelWidth*.5,frames[i].PixelHeight*.5));
        }
        var strip=new RenderTargetBitmap(frames[0].PixelWidth*2,(int)Math.Ceiling(frames[0].PixelHeight*.5),96,96,PixelFormats.Pbgra32);strip.Render(visual);
        Save(strip,Path.Combine(output,$"opening-{mode}-sequence.png"));
        await menu.EvaluateScriptAsync("opening.forEach(a=>a.play())");await Settled(menu);
        Check(await menu.EvaluateScriptAsync("[...document.querySelectorAll('.group')].every(b=>getComputedStyle(b).transform==='none'&&getComputedStyle(b).opacity==='1')")=="true","opening settles without lingering motion "+mode);
        Console.WriteLine("MENU opening rendered samples "+mode+": "+string.Join(",",times)+"ms (paused timeline; not wall-clock frame rate)");
    }
    private static void PlacementTests()
    {
        foreach(var work in new[]{new RectD(0,0,1920,1032),new RectD(-1600,-200,1600,900),new RectD(0,0,320,400)})
        {
            foreach(int x in new[]{work.Left,work.Left+(work.Width-96)/2,work.Right-96})
            foreach(int y in new[]{work.Top,work.Top+(work.Height-96)/2,work.Bottom-96}){
                var pet=new RectD(x,y,96,96);var pos=MenuPlacement.Arrange(work,pet,new PointD(x+48,y+48),480,520,16);
                var detail=pos.Detail;detail.Offset(pos.Viewport.Location);
                Check(work.Contains(pos.Viewport)&&!detail.IntersectsWith(pet)&&pos.Root.Width>0&&pos.Root.Height>0,"ring/detail fit work area and detail avoids duck "+work.Size+" / "+pet.Location);
                if(work.Width<480||x==work.Left||x==work.Right-96||y==work.Top||y==work.Bottom-96)
                    Check(pos.Linear&&pos.Root==pos.Detail,"edge or small work area uses linear menu with same-slot detail");
                if(x==work.Left+(work.Width-96)/2&&y==work.Top+(work.Height-96)/2&&work.Width>1000)
                    Check(pos.Centered&&pos.Viewport.X+pos.Root.X+240==x+48&&pos.Viewport.Y+pos.Root.Y+235==y+48,"normal position puts real duck at ring center");
            }
        }
        var w=new RectD(-500,0,500,400);var hidden=MenuPlacement.Calculate(w,null,new PointD(-5,390),480,520,16);
        Check(w.Contains(hidden),"hidden duck uses clamped pointer anchor");
        var near=MenuPlacement.Arrange(new RectD(0,0,1920,1032),new RectD(144,400,96,96),new PointD(192,448),480,520,16);
        Check(near.Linear&&!near.Centered,"near edge uses linear instead of shifting centered ring");
        foreach(int x in new[]{191,192}){
            var boundary=MenuPlacement.Arrange(new RectD(0,0,1920,1032),new RectD(x,400,96,96),new PointD(x+48,448),480,520,16);
            Check(boundary.Linear==(x==191),"exact ring margin boundary "+x);
        }
    }
    private static async Task FallbackTests(CharacterWindow character,string profile)
    {
        var app=(App)Application.Current;var type=typeof(App).Assembly.GetType("DesktopAgent.Platform.TrayController")!;
        IDisposable Make()=> (IDisposable)Activator.CreateInstance(type,character,(Action)(()=>{}))!;
        object Field(object obj,string name)=>type.GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(obj)!;
        app.MenuProfilePath=Path.Combine(Path.GetTempPath(),"DesktopAgent-ColdMenu-"+Guid.NewGuid());
        using(var tray=Make()){
            var clock=Stopwatch.StartNew();type.GetMethod("ShowMenu")!.Invoke(tray,null);
            var native=(Forms.ContextMenuStrip)Field(tray,"menu");var glass=(GlassMenuWindow)Field(tray,"radial");
            Check(native.Visible&&!glass.IsMenuOpen,"first request before ready opens native menu immediately");
            Console.WriteLine("MENU timing native fallback dispatch: "+clock.ElapsedMilliseconds+" ms");
            await WaitReady(glass);
            Console.WriteLine("MENU timing fresh profile preparation from first request (runtime already running): "+clock.ElapsedMilliseconds+" ms");
            Check(native.Visible&&!glass.IsVisible&&character.IsVisible&&!character.IsBehaviorTimerRunning,"prewarming leaves active fallback and character intact");
            native.Close();type.GetMethod("ShowMenu")!.Invoke(tray,null);await View(glass,"root");
            var hwnd=Handle(glass);glass.Dismiss(false);type.GetMethod("ShowMenu")!.Invoke(tray,null);await View(glass,"root");
            Check(ReferenceEquals(glass,Field(tray,"radial"))&&hwnd==Handle(glass),"tray reuses same window and web environment");glass.Dismiss(false);
        }
        var blocked=Path.GetTempFileName();
        try{app.MenuProfilePath=blocked;using var tray=Make();type.GetMethod("ShowMenu")!.Invoke(tray,null);
            var native=(Forms.ContextMenuStrip)Field(tray,"menu");var glass=(GlassMenuWindow)Field(tray,"radial");
            Check(native.Visible&&glass.LoadError!=null&&!glass.IsPrepared,"profile failure uses immediate native recovery");native.Close();
        }finally{app.MenuProfilePath=profile;File.Delete(blocked);}
    }
    public static async Task RunAsync(CharacterWindow character)
    {
        PlacementTests();
        var work=Forms.Screen.PrimaryScreen!.WorkingArea;var center=new PointD(work.Left+work.Width/2,work.Top+work.Height/2);
        string profile=((App)Application.Current).MenuProfilePath!;
        var backing=new Window{Width=650,Height=650,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,Topmost=true,Background=Brushes.SlateGray};backing.Show();
        var menu=new GlassMenuWindow(character,()=>{},()=>{},center,profile:profile);
        var original=new Point(character.Left,character.Top);var dpi=VisualTreeHelper.GetDpi(character);
        var output=Path.Combine(AppContext.BaseDirectory,"glass-evidence");Directory.CreateDirectory(output);
        try
        {
            character.Show();backing.Activate();var foreground=GetForegroundWindow();var clock=Stopwatch.StartNew();
            Check(!menu.Open(),"unprepared web menu never exposes loading surface");await WaitReady(menu);
            Console.WriteLine("MENU timing preparation (existing app profile): "+clock.ElapsedMilliseconds+" ms");
            Check(!menu.IsVisible&&GetForegroundWindow()==foreground&&character.IsVisible,"passive preparation preserves foreground and real character");
            Check((GetWindowLongPtr(Handle(menu),-20).ToInt64()&0x08000020L)==0x08000020L,"sleeping window cannot activate or intercept input");
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'hide'});chrome.webview.postMessage({type:'feature',id:'Timer'})");await Task.Delay(50);
            Check(character.IsVisible&&!Application.Current.Windows.OfType<TimerWindow>().Any(w=>w.IsVisible),"sleeping surface cannot dispatch commands");
            character.Left=(work.Left+work.Width/2d)/dpi.DpiScaleX-48;character.Top=(work.Top+work.Height/2d)/dpi.DpiScaleY-48;
            character.Topmost=false;character.Topmost=true; // Above the test backing, below the menu opened next.
            // Delay only the presentation acknowledgement to expose stale native frames
            // deterministically; use the production open/reveal protocol throughout.
            await menu.EvaluateScriptAsync("window.savedInternal=internal;internal=(type,generation)=>{if(type==='presented'){window.pendingPresentation=generation;return;}savedInternal(type,generation)}");
            var petBounds=Bounds(character);clock.Restart();Check(menu.Open(),"prepared menu opens");
            Check(menu.Opacity<.02,"prepared menu keeps stale texture hidden until its presentation acknowledgement");await View(menu,"root");
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'presented',generation:-1})");await Task.Delay(60);
            Check(menu.Opacity<.02,"an earlier presentation generation cannot reveal the pending menu");
            var pendingFrame=Render(menu);var pendingPixels=new byte[pendingFrame.PixelWidth*pendingFrame.PixelHeight*4];pendingFrame.CopyPixels(pendingPixels,pendingFrame.PixelWidth*4,0);
            Check(!Enumerable.Range(0,pendingPixels.Length/4).Any(i=>pendingPixels[i*4+3]>10),"pending menu never exposes a completed static WPF frame");
            await menu.EvaluateScriptAsync("internal=savedInternal;internal('presented',window.pendingPresentation)");
            Console.WriteLine("MENU timing first prepared open to DOM root: "+clock.ElapsedMilliseconds+" ms");
            var root=await ElementBounds(menu,"root");
            Console.WriteLine($"MENU geometry root={root} pet={petBounds} DPI={dpi.PixelsPerInchX}x{dpi.PixelsPerInchY}");
            Check(character.IsVisible&&Bounds(character)==petBounds&&root.Left+(int)Math.Round(240*dpi.DpiScaleX)==petBounds.Left+petBounds.Width/2&&root.Top+(int)Math.Round(235*dpi.DpiScaleY)==petBounds.Top+petBounds.Height/2,"real duck stays at ring center with original position and size");
            await FirstFrame(menu,clock);
            Check(await menu.EvaluateScriptAsync("document.querySelectorAll('img').length")=="0","no replacement duck image");
            Check(await menu.EvaluateScriptAsync("document.querySelectorAll('.group').length")==FeatureCatalog.Groups.Count.ToString(),"catalog groups present");
            Check(await menu.EvaluateScriptAsync("document.body.dataset.mode")=="\"ring\"","center uses circular menu");
            var material=await menu.EvaluateScriptAsync("JSON.stringify(['backgroundImage','borderColor','fontFamily'].map(k=>getComputedStyle(document.querySelector('.group'))[k]))");
            Check(await menu.EvaluateScriptAsync("getComputedStyle(document.querySelector('#entries')).display")=="\"flex\"","local Tailwind stylesheet loaded");
            Check(await menu.EvaluateScriptAsync("getComputedStyle(document.body).backgroundColor")=="\"rgba(0, 0, 0, 0)\"","HTML transparent");
            Scene(menu,character,Path.Combine(output,"opening-scene.png"));await Settled(menu);
            // Place a test-owned backing surface under the menu to verify native alpha hit targeting.
            var m=Bounds(menu);backing.Width=menu.Width+20;backing.Height=menu.Height+20;backing.Left=m.Left/dpi.DpiScaleX;backing.Top=m.Top/dpi.DpiScaleY;var ours=Handle(menu);var under=Handle(backing);
            IntPtr Target(double x,double y){var p=menu.PointToScreen(new Point(x,y));return GetAncestor(WindowFromPoint(new NativePoint{X=(int)p.X,Y=(int)p.Y}),2);}
            var buttonX=(root.X-m.X)/dpi.DpiScaleX+240;var buttonY=(root.Y-m.Y)/dpi.DpiScaleY+71;
            var duckPoint=new NativePoint{X=petBounds.Left+(int)Math.Round(55*dpi.DpiScaleX),Y=petBounds.Top+(int)Math.Round(37*dpi.DpiScaleY)};
            int samples=0;
            try{await Until(()=>{bool ok=Target(3,3)==under&&Target(buttonX,buttonY)==ours&&GetAncestor(WindowFromPoint(duckPoint),2)==Handle(character);samples=ok?samples+1:0;return Task.FromResult(samples>=3);});}
            catch{
                Console.WriteLine($"Hit diagnostic visible={menu.IsVisible} open={menu.IsMenuOpen} bounds={Bounds(menu)} style={GetWindowLongPtr(ours,-20):X} ours={ours} under={under} corner={Target(3,3)} button={Target(240,71)} foreground={GetForegroundWindow()}");
                Console.WriteLine(await menu.EvaluateScriptAsync("JSON.stringify({size:[innerWidth,innerHeight],button:document.querySelector('.group').getBoundingClientRect().toJSON(),opacity:getComputedStyle(document.querySelector('.group')).opacity,visibility:document.visibilityState})"));
                Save(Render(menu),Path.Combine(output,"hit-failure.png"));throw;
            }
            Check(samples>=3,"OS target: corner passes through, ring button targets menu, center targets real duck (3 samples)");
            using(var stream=File.Create(Path.Combine(output,"webview.png")))await menu.CaptureAsync(stream);
            var bmp=Render(menu);var pixels=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(pixels,bmp.PixelWidth*4,0);
            Check(pixels[3]==0&&Enumerable.Range(0,pixels.Length/4).Count(i=>pixels[i*4+3]>0&&pixels[i*4+3]<255)>1000,"WPF transparent margin and glass alpha");
            Save(bmp,Path.Combine(output,"wpf.png"));Scene(menu,character,Path.Combine(output,"root-scene.png"));
            await OpeningEvidence(menu,character,output,"ring");
            foreach(var group in FeatureCatalog.Groups){
                if(group.DirectEntry is not null){await DirectGroup(menu,group);continue;}
                await menu.EvaluateScriptAsync($"document.querySelector('[data-group={group.Id}]').click()");await View(menu,"detail");
                Check(!(await ElementBounds(menu,"panel")).IntersectsWith(petBounds),"detail entrance avoids central duck");
                foreach(var entry in group.Entries)Check(await menu.EvaluateScriptAsync($"document.querySelector('[data-id={entry.Id}]').disabled")==(!entry.CanOpen?"true":"false"),"availability "+entry.Id);
                Check(await menu.EvaluateScriptAsync("document.activeElement.id")=="\"back\"","detail focus");
                Check(character.IsVisible&&Bounds(character)==petBounds&&!character.IsBehaviorTimerRunning,"detail preserves real character");
                Check(!(await ElementBounds(menu,"panel")).IntersectsWith(petBounds),"detail panel avoids central duck");
                if(group.Id=="Tools"){await Settled(menu);Scene(menu,character,Path.Combine(output,"detail-scene.png"));}
                await menu.EvaluateScriptAsync("back()");await View(menu,"root");await Until(async()=>await menu.EvaluateScriptAsync("document.querySelector('#panel').hidden")=="true");
            }
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'feature',id:'WatchTogether'});chrome.webview.postMessage({type:'run-process',id:'cmd.exe'});chrome.webview.postMessage({type:'feature',id:42})");
            await Until(async()=>await menu.EvaluateScriptAsync("document.querySelector('#error').hidden")=="false");Check(menu.IsMenuOpen,"reject disabled, unknown and malformed commands");
            await menu.EvaluateScriptAsync("document.querySelector('#error').hidden=true");var palette=await menu.EvaluateScriptAsync("document.documentElement.style.getPropertyValue('--ui-accent')");await menu.EvaluateScriptAsync("document.querySelector('#palette').click()");
            await Until(async()=>await menu.EvaluateScriptAsync("document.documentElement.style.getPropertyValue('--ui-accent')")!=palette);
            Check(await menu.EvaluateScriptAsync("document.documentElement.style.getPropertyValue('--ui-accent')")!=palette,"palette changes after native save");
            // A whole-theme change also changes its border ink; compare modes within that chosen theme.
            material=await menu.EvaluateScriptAsync("JSON.stringify(['backgroundImage','borderColor','fontFamily'].map(k=>getComputedStyle(document.querySelector('.group'))[k]))");
            await menu.EvaluateScriptAsync("document.querySelector('.group').focus();document.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',bubbles:true}))");
            Check(await menu.EvaluateScriptAsync("document.activeElement.dataset.group")=="\"Schedule\"","arrow navigation");
            await menu.EvaluateScriptAsync("window.savedGroup=document.querySelector('.group')");menu.Dismiss();await View(menu,"closed");menu.Open();await View(menu,"root");await Task.Delay(300);
            Check(menu.IsMenuOpen&&menu.IsVisible&&!character.IsBehaviorTimerRunning,"reopen during close cancels stale hide and keeps character paused");
            await menu.EvaluateScriptAsync("showGroup('Tools');back();showGroup('Schedule')");await Task.Delay(160);
            Check(await menu.EvaluateScriptAsync("document.querySelector('#panel').hidden")=="false","detail-back-detail interruption keeps newest detail");
            await menu.EvaluateScriptAsync("back()");await View(menu,"root");menu.Dismiss(false);await View(menu,"closed");await Settled(menu);
            Check(!menu.IsVisible&&character.IsBehaviorTimerRunning,"dismissed menu sleeps with no ongoing animations");
            clock.Restart();menu.Open();await View(menu,"root");Console.WriteLine("MENU timing repeated open to DOM root: "+clock.ElapsedMilliseconds+" ms");
            Check(await menu.EvaluateScriptAsync("savedGroup===document.querySelector('.group')")=="true"&&ours==Handle(menu),"reopen retains DOM and native window");
            await menu.EvaluateScriptAsync("document.querySelector('[data-group=Tools]').click();document.querySelector('[data-id=Timer]').click()");
            await Until(()=>Task.FromResult(!menu.IsVisible&&Application.Current.Windows.OfType<TimerWindow>().Any(w=>w.IsVisible)));
            Check(character.IsVisible,"feature dispatch preserves character and opens real C# timer");Application.Current.Windows.OfType<TimerWindow>().Single(w=>w.IsVisible).Close();
            menu.Open();await View(menu,"root");await menu.EvaluateScriptAsync("document.querySelector('#pet').click();document.querySelector('[data-id=hide]').click()");
            await Until(()=>Task.FromResult(!menu.IsVisible));Check(!character.IsVisible,"explicit hide persists");menu.Open(center);await View(menu,"root");
            Check(!character.IsVisible,"tray-style entry does not restore explicitly hidden character");menu.Dismiss(false);character.Show();
            foreach(int x in new[]{work.Left,work.Right-petBounds.Width})foreach(int y in new[]{work.Top,work.Bottom-petBounds.Height}){
                character.Left=x/dpi.DpiScaleX;character.Top=y/dpi.DpiScaleY;var pet=Bounds(character);menu.Open();await View(menu,"root");await Settled(menu);
                var ring=await ElementBounds(menu,"root");
                // The hidden panel has no client rect; pure geometry covers its eventual placement.
                Check(work.Contains(Bounds(menu))&&!ring.IntersectsWith(pet)&&Bounds(character)==pet&&await menu.EvaluateScriptAsync("document.body.dataset.mode")=="\"linear\"","corner preserves duck and automatically uses linear menu "+x+","+y);
            }
            Check(await menu.EvaluateScriptAsync("[...document.querySelectorAll('.group')].every((b,i,a)=>i===0||(b.offsetLeft===a[0].offsetLeft&&b.offsetTop>a[i-1].offsetTop))")=="true","linear menu has one column in catalog order (layout excludes hover translation)");
            Check(await menu.EvaluateScriptAsync("(()=>{const p=document.getElementById('groups'),s=getComputedStyle(p),r=document.getElementById('root').getBoundingClientRect();return parseFloat(s.paddingLeft)>=24&&parseFloat(s.paddingRight)>=24&&r.left>=20&&r.top>=20&&innerWidth-r.right>=20&&innerHeight-r.bottom>=20})()") == "true","linear row and detail shadows have room inside both scroll and native viewports");
            Check(await menu.EvaluateScriptAsync("JSON.stringify(['backgroundImage','borderColor','fontFamily'].map(k=>getComputedStyle(document.querySelector('.group'))[k]))")==material,"linear mode preserves ring glass material and typography");
            Scene(menu,character,Path.Combine(output,"corner-scene.png"));Scene(menu,character,Path.Combine(output,"linear-scene.png"));
            await OpeningEvidence(menu,character,output,"linear");
            var linearRoot=await ElementBounds(menu,"root");
            foreach(var group in FeatureCatalog.Groups){
                if(group.DirectEntry is not null){await DirectGroup(menu,group);continue;}
                await menu.EvaluateScriptAsync($"document.querySelector('[data-group={group.Id}]').click()");await View(menu,"detail");await Settled(menu);
                Check((await ElementBounds(menu,"panel"))==linearRoot,"linear detail uses same menu slot "+group.Id);
                Check(await menu.EvaluateScriptAsync("document.body.dataset.mode")=="\"linear\"","detail retains selected menu form "+group.Id);
                if(group.Id=="Tools")Scene(menu,character,Path.Combine(output,"linear-detail-scene.png"));
                await menu.EvaluateScriptAsync("back()");await View(menu,"root");await Until(async()=>await menu.EvaluateScriptAsync("document.querySelector('#panel').hidden")=="true");
                Check(await menu.EvaluateScriptAsync("document.body.dataset.mode")=="\"linear\"","back returns to linear menu "+group.Id);
            }
            await menu.EvaluateScriptAsync("showGroup('Tools');document.querySelector('[data-id=Timer]').click()");
            await Until(()=>Task.FromResult(!menu.IsVisible&&Application.Current.Windows.OfType<TimerWindow>().Any(w=>w.IsVisible)));
            Check(character.IsVisible,"linear menu opens real C# timer");Application.Current.Windows.OfType<TimerWindow>().Single(w=>w.IsVisible).Close();
            var chatOpen=FeatureCatalog.Groups.Single(g=>g.Id=="Chat").Entries.Single().Open;
            try{
                FeatureCatalog.ConfigureChat(null);menu.Open();await View(menu,"root");
                await menu.EvaluateScriptAsync("showGroup('Chat')");await View(menu,"detail");
                Check(menu.IsMenuOpen&&await menu.EvaluateScriptAsync("document.querySelector('[data-id=Chat]').disabled")=="true","unavailable chat retains disabled detail and does not dispatch");
                menu.Dismiss(false);
            }finally{FeatureCatalog.ConfigureChat(chatOpen);}
            menu.Open();await View(menu,"root");menu.Width=320;menu.Height=400;
            await menu.EvaluateScriptAsync("applyLayout({root:{x:0,y:0,width:320,height:400},detail:{x:12,y:12,width:296,height:376}})");await Task.Delay(150);await Settled(menu);
            Check(await menu.EvaluateScriptAsync("getComputedStyle(document.querySelector('#groups')).display")=="\"grid\"","small work-area readable compact layout");Scene(menu,character,Path.Combine(output,"compact-scene.png"));
            menu.Width=208;await menu.EvaluateScriptAsync("applyLayout({root:{x:0,y:0,width:208,height:400},detail:{x:12,y:12,width:184,height:376}})");await Task.Delay(150);
            Check(await menu.EvaluateScriptAsync("[...document.querySelectorAll('footer button')].every(b=>{const r=b.getBoundingClientRect();return r.left>=0&&r.right<=innerWidth&&r.bottom<=innerHeight})")=="true","narrow compact viewport keeps all footer actions visible");
            await menu.EvaluateScriptAsync("document.querySelector('.group:last-child').focus()");
            Check(await menu.EvaluateScriptAsync("document.querySelector('.group:last-child').getBoundingClientRect().bottom<=document.querySelector('footer').getBoundingClientRect().top")=="true","keyboard reaches last linear item above fixed footer");
            Scene(menu,character,Path.Combine(output,"narrow-scene.png"));menu.Dismiss(false);
            menu.Open(center,"Tools");await View(menu,"detail");Check(await menu.EvaluateScriptAsync("document.querySelector('[data-id=Timer]')!==null")=="true","direct tools entry");
            var web=(WebView2CompositionControl)typeof(GlassMenuWindow).GetField("web",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(menu)!;
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[{\"name\":\"prefers-reduced-motion\",\"value\":\"reduce\"}]}");
            await Until(async()=>await menu.EvaluateScriptAsync("matchMedia('(prefers-reduced-motion: reduce)').matches")=="true");
            await menu.EvaluateScriptAsync("back()");await View(menu,"root");await Settled(menu);
            Check(await menu.EvaluateScriptAsync("getComputedStyle(document.querySelector('.group')).opacity")=="\"1\"","reduced motion snaps transitions");
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia","{\"features\":[]}");
            await menu.EvaluateScriptAsync("back()");await Until(()=>Task.FromResult(!menu.IsVisible));
            menu.Open();await View(menu,"root");backing.Activate();await Until(()=>Task.FromResult(!menu.IsVisible));Check(character.IsVisible,"outside activation dismisses menu");
            menu.Close();Check(!Application.Current.Windows.OfType<GlassMenuWindow>().Contains(menu),"Close releases persistent window");await FallbackTests(character,profile);
            var cancelled=new GlassMenuWindow(character,()=>{},()=>{},center,profile:profile);var prepare=cancelled.PrepareAsync();cancelled.Close();await prepare;
            Check(!cancelled.IsPrepared&&character.IsVisible,"shutdown during preparation preserves character");
            Console.WriteLine("Glass limits: DOM dispatch, WPF render and OS hit targeting tested; physical input, mixed DPI and multiple monitors unverified.");
        }
        finally{menu.Close();backing.Close();character.Left=original.X;character.Top=original.Y;character.Show();}
    }
}
