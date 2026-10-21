using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using DesktopAgent.Appearance;
using DesktopAgent.Features.FileOrganization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class UiPerformanceTests
{
    private static readonly Dictionary<string,List<double>> events=new();
    private static int Count(string operation)=>events.TryGetValue(operation,out var samples)?samples.Count:0;
    private static BitmapSource? Snapshot(Window window) {
        var cache=(ConditionalWeakTable<Window,BitmapSource>)typeof(GenieMotion).GetField("webImages",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        return cache.TryGetValue(window,out var image)?image:null;
    }
    private static void Observe(string operation,double milliseconds) {
        if(!events.TryGetValue(operation,out var samples))events[operation]=samples=new();
        samples.Add(milliseconds);
    }
    private static void Report(string phase,Stopwatch elapsed) {
        Console.WriteLine($"PERF {phase}: wall={elapsed.Elapsed.TotalMilliseconds:F2}ms; "+string.Join("; ",events.OrderBy(p=>p.Key).Select(p=>$"{p.Key}={p.Value.Count},total={p.Value.Sum():F2}ms,max={p.Value.DefaultIfEmpty().Max():F2}ms")));
        events.Clear();
    }
    private static void Check(bool value,string description) {
        if(!value)throw new InvalidOperationException("UI performance: "+description);
        Console.WriteLine("PASS ui-performance · "+description);
    }
    private static async Task Until(Func<bool> condition) {
        var timer=Stopwatch.StartNew();
        while(!condition()){if(timer.Elapsed>TimeSpan.FromSeconds(20))throw new TimeoutException("UI performance readiness");await Task.Delay(20);}
    }
    internal static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-UiPerformance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        await AppTheme.LoadAsync(Path.Combine(root,"appearance.json"));AppTheme.MotionOverride=false;
        UiPerformanceDiagnostics.Observe=Observe;
        var web=new WebView2CompositionControl();
        var window=new ProductWindow {Title="UI performance isolated fixture",Width=680,Height=680,Content=web};
        StorageWindow? storage=null;
        try {
            Console.WriteLine($"PERF environment: OS={Environment.OSVersion}; work={SystemParameters.WorkArea}; processor={Environment.ProcessorCount}; 680x680 fixture; local HTML; no API");
            File.WriteAllText(Path.Combine(root,"news.html"),"""
                <!doctype html><html><body style="background:#315283;color:white"><div id="value">initial</div><script>
                chrome.webview.addEventListener('message',e=>{if(e.data.type==='app-theme'){window.fixtureThemeCount=(window.fixtureThemeCount||0)+1;document.documentElement.dataset.theme=e.data.id;}});
                document.fonts.ready.then(()=>{chrome.webview.postMessage({type:'appearance-ready'});chrome.webview.postMessage({type:'ready'});});
                </script></body></html>
                """);
            var elapsed=Stopwatch.StartNew();window.Show();
            Check(window.Opacity==0&&GenieMotion.IsPreparing(window),"web first show stays hidden while the initial document and snapshot are preparing");
            var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(root,"profile"));
            await web.EnsureCoreWebView2Async(environment);
            var core=web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("perf.local",root,CoreWebView2HostResourceAccessKind.DenyCors);
            // Match production: the command receiver is registered before WebTheme.
            core.WebMessageReceived+=(_,e)=>{if(e.Source=="https://perf.local/news.html"&&e.WebMessageAsJson.Contains("\"fixture-close\"",StringComparison.Ordinal))window.Close();};
            WebTheme.Connect(window,core,source=>source=="https://perf.local/news.html");
            core.Navigate("https://perf.local/news.html");
            await Until(()=>events.TryGetValue("snapshot",out var snapshots)&&snapshots.Count>0);
            await Task.Delay(400);GenieMotion.Stop(window);Report("first-open",elapsed);

            elapsed.Restart();
            for(int i=0;i<8;i++){await core.ExecuteScriptAsync("chrome.webview.postMessage({type:'ordinary-action'})");await Task.Delay(100);}
            await Task.Delay(250);
            Check(Count("theme-publish")==0&&Count("web-preview")==0,"ordinary trusted commands do not publish themes or capture unchanged content");
            Report("eight-spaced-ordinary-messages",elapsed);

            var before=Snapshot(window);
            elapsed.Restart();
            for(int i=0;i<40;i++)await core.ExecuteScriptAsync($"document.getElementById('value').textContent='updated {i}'");
            await Task.Delay(400);
            Check(Count("snapshot") is >=1 and <=3&&!ReferenceEquals(before,Snapshot(window)),"DOM burst refreshes the snapshot after the final mutation with bounded captures");
            Report("forty-dom-mutations",elapsed);

            window.Hide();await Task.Delay(600);events.Clear();elapsed.Restart();window.Show();
            Check(window.Opacity==0&&GenieMotion.IsPreparing(window),"web reopen gates the prior frame before capturing current content");
            await Task.Delay(500);GenieMotion.Stop(window);Report("reopen",elapsed);

            var backdrop=typeof(ProductWindow).GetField("backdrop",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
            await Burst(backdrop,"glass");
            storage=new StorageWindow(new StorageSession(new StorageRepository(Path.Combine(root,"storage.json"))));
            new WindowInteropHelper(storage).EnsureHandle();await Task.Delay(100);events.Clear();
            await Burst(storage,"storage");
            Check(await core.ExecuteScriptAsync("document.getElementById('value').textContent")=="\"updated 39\"","fixture retains final DOM through reopen");

            int receivedBefore=int.Parse(await core.ExecuteScriptAsync("window.fixtureThemeCount"));
            events.Clear();await AppTheme.SaveAsync("cranberry");await Until(()=>Count("snapshot")>0);
            int receivedAfter=int.Parse(await core.ExecuteScriptAsync("window.fixtureThemeCount"));
            Check(receivedAfter-receivedBefore==1&&Count("snapshot") is >=1 and <=2,"theme change reaches the fixture once and refreshes its rendered snapshot (background prewarmed menu also receives the theme)");
            Check(await core.ExecuteScriptAsync("document.documentElement.dataset.theme")=="\"cranberry\"","theme reaches the actual document");
            events.Clear();await Task.Delay(250);
            Check(Count("web-preview")==0,"idle themed document does not recapture in a feedback loop");

            bool invalidateOnce=true;events.Clear();
            UiPerformanceDiagnostics.Observe=(operation,time)=>{Observe(operation,time);if(operation=="web-preview"&&invalidateOnce){invalidateOnce=false;AppTheme.Apply("winter-lavender");}};
            await core.ExecuteScriptAsync("document.getElementById('value').textContent='changed during capture'");
            await Until(()=>Count("snapshot")>0);
            Check(!invalidateOnce&&Count("web-preview")>=2&&Count("snapshot")==1,"in-flight theme invalidation discards its preview and completes a trailing capture");

            // Invalidate exactly after the native preview returns, before cache publication.
            bool interrupt=true;events.Clear();
            UiPerformanceDiagnostics.Observe=(operation,time)=>{Observe(operation,time);if(operation=="web-preview"&&interrupt){interrupt=false;window.Hide();}};
            await core.ExecuteScriptAsync("document.getElementById('value').textContent='inflight invalidation'");
            await Until(()=>!interrupt);await Task.Delay(150);
            Check(Count("snapshot")==0&&Snapshot(window) is null,"hide during in-flight preview prevents stale cache publication");
            UiPerformanceDiagnostics.Observe=Observe;events.Clear();window.Show();await Until(()=>Count("snapshot")>0);GenieMotion.Stop(window);
            Check(Snapshot(window) is not null,"reopen obtains a fresh snapshot after in-flight invalidation");

            AppTheme.MotionOverride=true;await core.ExecuteScriptAsync("document.getElementById('value').textContent='reduced motion'");await Task.Delay(150);events.Clear();
            await core.ExecuteScriptAsync("document.getElementById('value').textContent='reduced motion changed'");await Task.Delay(150);
            Check(Count("web-preview")==0&&GenieMotion.ActiveCount==0,"reduced motion performs no preview capture or transition");
            AppTheme.MotionOverride=false;
            await core.ExecuteScriptAsync("document.getElementById('value').textContent='fresh again'");await Until(()=>Snapshot(window) is not null);

            // A new document must establish both readiness signals afresh.
            File.WriteAllText(Path.Combine(root,"news.html"),"<!doctype html><html><body><div id='value'>new document</div></body></html>");
            var navigated=new TaskCompletionSource();
            void NavigationFinished(object? sender,CoreWebView2NavigationCompletedEventArgs args)=>navigated.TrySetResult();
            core.NavigationCompleted+=NavigationFinished;core.Reload();await navigated.Task.WaitAsync(TimeSpan.FromSeconds(20));core.NavigationCompleted-=NavigationFinished;
            events.Clear();await core.ExecuteScriptAsync("chrome.webview.postMessage({type:'ready'})");await Task.Delay(200);
            Check(Count("web-preview")==0&&Snapshot(window) is null,"navigation invalidates the prior image and waits for font readiness");
            await core.ExecuteScriptAsync("chrome.webview.postMessage({type:'appearance-ready'})");await Until(()=>Snapshot(window) is not null);
            Check(Count("snapshot")==1,"new document captures only after both readiness signals");
            window.SkipEntrance=false;
            await core.ExecuteScriptAsync("document.getElementById('value').setAttribute('aria-label','dirty just before close');chrome.webview.postMessage({type:'fixture-close'})");
            await Until(()=>!window.IsVisible);
            await Task.Delay(200);
            Check(GenieMotion.ActiveCount==0&&Snapshot(window) is null,"same-turn DOM edit and close never animate an outdated snapshot or publish after close");
            await QueueLifecycle();
            await ActualSurfaces(storage,root);
            await MenuPublishCompatibility(root);
        }
        finally {
            UiPerformanceDiagnostics.Observe=null;GenieMotion.Stop(window);window.Close();web.Dispose();
            if(storage is not null){storage.AllowClose=true;storage.Close();}
            AppTheme.MotionOverride=null;
        }
    }
    private static async Task Burst(object target,string name)
    {
        var queue=target.GetType().GetMethod("QueueBackdropUpdate",BindingFlags.NonPublic|BindingFlags.Instance)!;
        events.Clear();var elapsed=Stopwatch.StartNew();
        for(int i=0;i<1000;i++)queue.Invoke(target,null);
        var input=Stopwatch.StartNew();
        await Application.Current.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
        Console.WriteLine($"PERF {name}-burst-input-dispatch={input.Elapsed.TotalMilliseconds:F2}ms");
        Check(Count(name+"-queue")==1000&&Count(name+"-update")==1,name+" coalesces 1000 requests into one native state update");
        Report(name+"-1000-requests",elapsed);
    }
    private static async Task QueueLifecycle()
    {
        int updates=0;using var queue=new CoalescedRenderUpdate(Application.Current.Dispatcher,()=>updates++);
        queue.Request();queue.Cancel();await Application.Current.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
        Check(updates==0,"immediate native update can cancel its pending render callback");
        queue.Request();queue.Dispose();queue.Request();await Application.Current.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
        Check(updates==0,"disposed render queue aborts pending work and rejects new work");
    }
    private static async Task ActualSurfaces(StorageWindow storage,string root)
    {
        UiPerformanceDiagnostics.Observe=Observe;
        storage.Show();await storage.WebReady.WaitAsync(TimeSpan.FromSeconds(20));
        await Until(()=>Snapshot(storage) is not null);GenieMotion.Stop(storage);await Task.Delay(250);events.Clear();
        await storage.EvaluateScriptAsync("for(let i=0;i<20;i++)document.querySelector('[data-action=sort]').click()");
        await Until(()=>Count("snapshot")>0);await Task.Delay(250);
        Check(Count("snapshot")<=3&&Count("web-preview")<=4,"actual storage sort-button DOM burst has bounded snapshot refreshes");
        events.Clear();await Task.Delay(250);Check(Count("web-preview")==0,"actual storage stays idle after its final button state");
        events.Clear();await AppTheme.SaveAsync("cranberry");await Until(()=>Count("snapshot")>0);await Task.Delay(250);
        Check(Count("snapshot")<=3&&Count("web-preview")<=4,"actual storage theme updates without capture feedback");
        GenieMotion.Stop(storage);
        await storage.EvaluateScriptAsync("document.querySelector('[data-action=close]').click()");
        await Until(()=>!storage.IsVisible);
        Check(GenieMotion.IsActive(storage),"actual clean storage close retains reverse animation despite repeated identical hidden attributes");
        await Task.Delay(600);

        using var client=new DesktopAgent.Features.News.GNewsClient();
        await using var service=new DesktopAgent.Features.News.NewsService(new DesktopAgent.Features.News.NewsStore(Path.Combine(root,"news-store.json")),client,()=>Task.FromResult<string?>(null));
        var news=new DesktopAgent.Features.News.NewsWindow(service,Path.Combine(root,"news-profile"));
        try {
            news.Show();await news.Ready.WaitAsync(TimeSpan.FromSeconds(20));await Until(()=>Snapshot(news) is not null);GenieMotion.Stop(news);await Task.Delay(250);events.Clear();
            await news.EvaluateScriptAsync("for(let i=0;i<10;i++){document.getElementById('settings').click();document.getElementById('back').click()}");
            await Until(()=>Count("snapshot")>0);await Task.Delay(250);
            Check(Count("snapshot")<=3&&Count("web-preview")<=4,"actual news settings/back burst has bounded snapshot refreshes");
            events.Clear();await Task.Delay(250);Check(Count("web-preview")==0,"actual news stays idle after its final button state");
            events.Clear();await AppTheme.SaveAsync("winter-lavender");await Until(()=>Count("snapshot")>0);await Task.Delay(250);
            Check(Count("snapshot")<=3&&Count("web-preview")<=4,"actual news theme updates without capture feedback");
        }
        finally {GenieMotion.Stop(news);news.Close();}
    }
    private static async Task MenuPublishCompatibility(string root)
    {
        var character=(DesktopAgent.CharacterWindow)Application.Current.MainWindow;
        var menu=new DesktopAgent.GlassMenuWindow(character,()=>{},()=>{},new System.Drawing.Point(700,500),profile:Path.Combine(root,"menu-profile"));
        try {
            await menu.PrepareAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await Task.Delay(150); // Drain the original navigation/prepared publish before counting probes.
            await menu.EvaluateScriptAsync("window.compatThemeReceived=0;chrome.webview.addEventListener('message',e=>{if(e.data.type==='app-theme')window.compatThemeReceived++});chrome.webview.postMessage({type:'appearance-ready'});chrome.webview.postMessage({type:'prepared'});chrome.webview.postMessage({type:'compatibility-probe'})");
            async Task<int> Received(int minimum) {
                var clock=Stopwatch.StartNew();int value;
                do {value=int.Parse(await menu.EvaluateScriptAsync("window.compatThemeReceived"));if(value>=minimum)return value;await Task.Delay(20);}while(clock.Elapsed<TimeSpan.FromSeconds(5));
                return value;
            }
            Check(await Received(3)==3,"sleeping menu preserves one baseline theme publish per trusted ready/prepared/ordinary message");
            menu.Open();
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'appearance-ready'})");
            Check(await Received(4)==4,"visible menu preserves its readiness theme publish without a duplicate branch publish");
            menu.Dismiss(false);menu.Open();
            await menu.EvaluateScriptAsync("chrome.webview.postMessage({type:'appearance-ready'})");
            Check(await Received(5)==5,"reopened persistent menu keeps baseline theme publish cadence");
            Check(Snapshot(menu) is null,"menu compatibility never enters the feature snapshot cache");
        }
        finally {menu.Close();}
    }
}
