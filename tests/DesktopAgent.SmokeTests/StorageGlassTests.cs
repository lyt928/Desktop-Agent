using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using DesktopAgent.Features.FileOrganization;
using Microsoft.Web.WebView2.Wpf;

internal static class StorageGlassTests
{
    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-UI05Web-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            string originals=Directory.CreateDirectory(Path.Combine(root,"originals")).FullName;
            string pdf=Path.Combine(originals,"z-first.pdf"),word=Path.Combine(originals,"a-프로젝트 기획안_최종 검토본_2026년10월.docx"),script=Path.Combine(originals,"run.cmd"),added=Path.Combine(originals,"dropped.pdf");
            foreach(string path in new[]{pdf,word,script,added})File.WriteAllText(path,"isolated source");
            string db=Path.Combine(root,"data","storage.json");var session=new StorageSession(new StorageRepository(db));await session.LoadAsync();await session.CreateCategoryAsync("공부");await session.CreateCategoryAsync("업무");
            var launches=new List<ProcessStartInfo>();var window=new StorageWindow(session,launch:launches.Add);window.Show();
            try
            {
                await window.WebReady.WaitAsync(TimeSpan.FromSeconds(20));await Settled(window);
                long style=GetWindowLongPtr(new WindowInteropHelper(window).Handle,-16).ToInt64();
                Check(window.WindowStyle==WindowStyle.None&&(style&0x00C00000)==0,"UI05 actual native window has no Windows title bar");
                Check(window.Width==680&&window.Height<=680,"UI05 storage defaults to compact 680 DIP window");
                Check(await Bool(window,"getComputedStyle(document.querySelector('.pg-stage')).backgroundColor==='rgba(0, 0, 0, 0)'&&getComputedStyle(document.body).overflow==='hidden'"),"UI05 outside storage card has no painted backdrop");
                using(var capture=new MemoryStream()){
                    await window.CaptureAsync(capture);capture.Position=0;var bitmap=BitmapFrame.Create(capture,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var rgba=new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap,System.Windows.Media.PixelFormats.Bgra32,null,0);var pixel=new byte[4];rgba.CopyPixels(new Int32Rect(2,2,1,1),pixel,4,0);Check(pixel[3]==0,"UI05 actual browser preview keeps outside corner transparent");
                }
                await UiHardeningTests.StorageAsync(window);
                await CheckNativeDragAsync(window);
                await CheckBackdropAsync(window);
                await CheckNativeAddAsync(window);
                await window.EvaluateScriptAsync("document.querySelector('.pg-tab').focus()");await Task.Delay(220);
                Check(await Bool(window,"(()=>{const t=document.querySelector('.pg-tab').getBoundingClientRect(),h=document.querySelector('.pg-header').getBoundingClientRect(),a=document.querySelector('.pg-tabs').getBoundingClientRect();return t.top>=h.bottom&&t.top>=a.top+3})()"),"UI05 raised all-category icon stays below title inside tab area");
                await window.EvaluateScriptAsync("document.activeElement.blur()");
                Check(await Bool(window,"(()=>{const f=document.querySelector('.pg-footer').getBoundingClientRect(),s=document.querySelector('.pg-selection').getBoundingClientRect(),i=document.querySelector('.pg-inventory');return f.bottom<=innerHeight&&s.bottom<=innerHeight&&i.scrollHeight>i.clientHeight})()"),"UI05 compact window keeps footer and selection visible while inventory scrolls");
                await CheckLayoutAsync(window,"UI05 approved web surface has 48 square slots");
                Check(await Bool(window,"document.querySelector('.pg-header').querySelectorAll('button').length===3 && document.querySelector('.pg-selection').querySelectorAll('button').length===1 && !!document.querySelector('.pg-selection [data-action=unregister-selected]') && !document.querySelector('.pg-panel')"),"UI05 compact main surface includes only the requested bulk removal control below the inventory");
                Check(await Bool(window,"getComputedStyle(document.querySelector('.pg-window')).borderRadius==='28px'&&getComputedStyle(document.querySelector('.pg-grid')).gridTemplateColumns.split(' ').length===8"),"UI05 actual app uses the shared rounded shape and eight-column layout");
                int picks=0;window.FilePicker=()=>{picks++;return new[]{pdf};};
                await Click(window,"[data-category='"+session.Categories[0].Id+"']");await Settled(window);
                await Click(window,"[data-action=add]");await Until(()=>session.Items.Any(i=>i.Path==pdf)&&!window.IsBusy);
                Check(picks==1&&session.Query(session.Categories[0].Id).Single().Path==pdf&&File.Exists(db),"UI05 add button directly invokes native picker and durably registers selected category");
                Check(await Bool(window,"!document.querySelector('dialog').open"),"UI05 normal add shows no intermediary instruction or confirmation popup");
                DateTime? first=session.AddedAt(pdf);await Task.Delay(30);await window.ImportAsync(new[]{word,script,Path.Combine(root,"missing")});await Settled(window);
                Check(window.Pending is null&&window.StatusText.Contains("제외 1")&&session.AddedAt(word)>first,"UI05 immediate partial import commits supported originals and preserves exclusion reasons");
                await window.ImportAsync(new[]{pdf});Check(session.AddedAt(pdf)==first&&session.Items.Count==3,"UI05 repeated import preserves date and deduplicates");
                await Format(window,"PDF");Check(window.VisibleItems.Count==1,"UI05 PDF filter combines with user category");await Format(window,"Word");Check(window.VisibleItems.Single().Path==word,"UI05 Word filter exposes correct document");await Format(window,"all");
                await Click(window,"[data-action=sort]");await Click(window,"[data-sort=type]");await Settled(window);Check(await Bool(window,"document.querySelector('[data-sort-label]').textContent==='파일 형식순'"),"UI05 sort button changes actual host order");
                await Click(window,"[data-action=sort]");await Click(window,"[data-sort=name]");await Settled(window);
                await window.EvaluateScriptAsync(Slot(word)+".click()");await Settled(window);
                Check(await Bool(window,"document.querySelector('[data-selected-name]').textContent==="+JsonSerializer.Serialize(Path.GetFileName(word))),"UI05 full selected filename is preserved");
                Check(await Bool(window,"getComputedStyle("+Slot(word)+".querySelector('.pg-name')).webkitLineClamp==='2'&&"+Slot(word)+".dataset.tooltip==="+JsonSerializer.Serialize(Path.GetFileName(word))),"UI05 long title has two lines and full tooltip");
                await window.EvaluateScriptAsync("document.activeElement.blur();"+Slot(word)+".focus()");await Task.Delay(350);
                await Save(window,"tooltip");
                Check(await Bool(window,"!document.querySelector('.pg-tooltip').hidden&&document.querySelector('.pg-tooltip').textContent==="+JsonSerializer.Serialize(Path.GetFileName(word))),"UI05 full-name tooltip actually opens for keyboard focus");
                await window.EvaluateScriptAsync("window.beforeNeighbor="+Slot(script)+".getBoundingClientRect().toJSON()");
                await window.EvaluateScriptAsync(Slot(word)+".focus()");await Task.Delay(350);
                Check(await Bool(window,"(()=>{const b="+Slot(script)+".getBoundingClientRect();return b.x===beforeNeighbor.x&&b.y===beforeNeighbor.y&&b.width===beforeNeighbor.width&&b.height===beforeNeighbor.height})()"),"UI05 focused icon leaves other icon coordinates and size unchanged");
                await Save(window,"wide");
                await window.EvaluateScriptAsync(Slot(word)+".dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");await Until(()=>launches.Count==1);
                Check(launches[0].FileName==word&&launches[0].UseShellExecute,"UI05 actual web double-click invokes validated associated-app launch");
                await window.EvaluateScriptAsync("document.querySelector('.pg-blank').dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");await Task.Delay(50);Check(launches.Count==1,"UI05 empty slots never open previously selected file");
                await Context(window,word);await Click(window,".pg-context [data-action=locate]");await Until(()=>launches.Count==2);
                Check(launches[1].FileName.EndsWith("explorer.exe",StringComparison.OrdinalIgnoreCase)&&launches[1].ArgumentList.Single()==originals,"UI05 web context menu opens original folder through Explorer command");
                await Context(window,word);await Click(window,".pg-context [data-action=manage]");await Settled(window);
                Check(await Bool(window,"document.querySelector('dialog').open&&document.querySelector('dialog h3').textContent==='분류'&&!document.querySelector('.pg-selection [data-action=assign],.pg-selection [data-action=remove-category]')"),"UI05 right-click classification keeps category management inside its separate modal popup");
                await Save(window,"classification");
                Check(!((Border)typeof(StorageWindow).GetField("windowDragArea",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!).IsHitTestVisible,"UI05 popup disables native header drag overlay");
                await window.EvaluateScriptAsync("document.getElementById('storage-directions').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}))");await Settled(window);
                Check(window.IsVisible&&await Bool(window,"!document.querySelector('dialog').open"),"UI05 Escape closes popup while retaining storage window");
                await Context(window,word);await Click(window,".pg-context [data-action=manage]");await Settled(window);
                string work=session.Categories[1].Id;await window.EvaluateScriptAsync("document.querySelector('[data-assignment]').value="+JsonSerializer.Serialize(work));await Click(window,"[data-action=assign]");await Until(()=>session.Query(work).Any(i=>i.Path==word)&&!window.IsBusy);
                Check(session.Query(session.Categories[0].Id).Any(i=>i.Path==word),"UI05 popup classification preserves existing category and original");
                await Click(window,"[data-action=remove-category]");await Settled(window);await Click(window,"[data-action=confirm]");await Until(()=>!session.Query(work).Any(i=>i.Path==word)&&!window.IsBusy);
                Check(session.Items.Any(i=>i.Path==word),"UI05 popup remove confirmation preserves warehouse registration");
                await Click(window,"[data-action=new-category]");await Settled(window);await Fill(window,"디자인 자료");await Click(window,"[data-action=create-category]");await Until(()=>session.Categories.Any(c=>c.Name=="디자인 자료")&&!window.IsBusy);await Settled(window);
                Check(await Bool(window,"!document.querySelector('dialog').open&&Array.from(document.querySelectorAll('.pg-tab')).some(b=>b.textContent==='디자인 자료'&&b.getAttribute('aria-pressed')==='true')"),"UI05 category plus creates and selects durable new tab");
                await Click(window,"[data-action=new-category]");await Settled(window);await Fill(window,"디자인 자료");await Click(window,"[data-action=create-category]");await Settled(window);
                Check(session.Categories.Count==3&&await Bool(window,"document.querySelector('dialog').open"),"UI05 duplicate category stays in popup with failure instead of false success");await Click(window,"[data-action=close-popup]");
                await Click(window,"[data-category='']");await Settled(window);
                // CDP supplies an actual isolated file to the browser. Its native File object is passed through the production drop bridge.
                await window.EvaluateScriptAsync("const probe=document.createElement('input');probe.type='file';probe.id='drop-probe';probe.hidden=true;probe.addEventListener('change',()=>chrome.webview.postMessageWithAdditionalObjects({type:'drop'},[...probe.files]));document.body.append(probe)");
                var core=((WebView2CompositionControl)typeof(StorageWindow).GetField("storageWeb",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!).CoreWebView2;
                using var doc=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.getDocument","{}"));int node=doc.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
                using var query=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.querySelector",JsonSerializer.Serialize(new{nodeId=node,selector="#drop-probe"})));int input=query.RootElement.GetProperty("nodeId").GetInt32();
                await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles",JsonSerializer.Serialize(new{nodeId=input,files=new[]{added}}));await Until(()=>session.Items.Any(i=>i.Path==added)&&!window.IsBusy);
                Check(session.Items.Count==4&&window.Pending is null,"UI05 native browser File objects reach immediate persistent drop registration");
                int count=session.Items.Count;await window.EvaluateScriptAsync("chrome.webview.postMessage({type:'drop',paths:['C:\\\\fake.pdf']})");await Task.Delay(80);Check(session.Items.Count==count,"UI05 drop rejects invented JSON file paths without native File objects");
                await window.EvaluateScriptAsync(Slot(script)+".dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");await Task.Delay(70);Check(launches.Count==2,"UI05 executable script remains excluded from document launch");
                await Context(window,script);await Click(window,".pg-context [data-action=manage]");await Settled(window);await Click(window,"[data-action=unregister]");await Settled(window);
                Check(session.Items.Count==4&&await Bool(window,"document.querySelector('dialog h3').textContent==='연결 제거 확인'"),"UI05 unregister popup requires explicit confirmation");
                await Click(window,"[data-action=confirm]");await Until(()=>session.Items.Count==3&&!window.IsBusy);Check(File.Exists(script),"UI05 confirmed unregister removes metadata and preserves original file");
                string design=session.Categories.Single(c=>c.Name=="디자인 자료").Id;
                await window.EvaluateScriptAsync("document.querySelector('[data-category=\""+design+"\"]').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}))");await Settled(window);await Click(window,"[data-action=delete-category]");await Settled(window);await Click(window,"[data-action=confirm]");await Until(()=>session.Categories.Count==2&&!window.IsBusy);Check(session.Items.Count==3,"UI05 category management popup deletes only category links");
                window.Width=520;window.Height=520;await Settled(window);await CheckLayoutAsync(window,"UI05 narrow draft layout retains square slots with page scrolling");await Save(window,"narrow");
                var nativeBackdrop=typeof(StorageWindow).GetField("backdropSource",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window) as HwndSource;
                if(nativeBackdrop is not null){GetWindowRect(nativeBackdrop.Handle,out var b);GetWindowRect(new WindowInteropHelper(window).Handle,out var f);Check(b.Left==f.Left&&b.Top==f.Top&&b.Right==f.Right&&b.Bottom==f.Bottom,"UI05 native blur resizes to the actual minimum window bounds");}
                await Context(window,word);await Click(window,".pg-context [data-action=manage]");await Settled(window);await Save(window,"narrow-popup");
                Check(await Bool(window,"(()=>{const d=document.querySelector('dialog').getBoundingClientRect();return d.left>=0&&d.right<=innerWidth&&d.height<=innerHeight})()"),"UI05 separate classification popup remains usable in minimum window");await Click(window,"[data-action=close-popup]");
                await Click(window,"[data-action=close]");await Until(()=>!window.IsVisible);await window.EvaluateScriptAsync("document.querySelector('[data-action=add]').click()");await Task.Delay(60);Check(picks==1&&session.Items.Count==3,"UI05 close hides and sleeping page cannot invoke picker or mutate data");
                var restored=new StorageSession(new StorageRepository(db));await restored.LoadAsync();Check(restored.Items.Count==3&&restored.AddedAt(pdf)==first&&restored.Categories.Count==2,"UI05 design commands and import dates survive restart");
                Check(Directory.GetFiles(originals).Length==4&&Directory.GetFiles(originals).All(p=>File.ReadAllText(p)=="isolated source"),"UI05 web interactions changed no original names, contents or sidecars");
            }
            finally {var source=typeof(StorageWindow).GetField("backdropSource",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window) as HwndSource;var handle=source?.Handle??IntPtr.Zero;window.AllowClose=true;window.Close();if(handle!=IntPtr.Zero)Check(!IsWindow(handle),"UI05 closing storage destroys native blur window");}
            bool fail=true;var retrySession=new StorageSession(new StorageRepository(Path.Combine(root,"retry","storage.json"),()=>{if(fail)throw new IOException("isolated save failure");}));await retrySession.LoadAsync();
            var retry=new StorageWindow(retrySession);retry.Show();
            try {await retry.WebReady.WaitAsync(TimeSpan.FromSeconds(20));await retry.ImportAsync(new[]{pdf});await Settled(retry);Check(retrySession.Items.Count==0&&retry.Pending is not null&&await Bool(retry,"document.querySelector('dialog').open"),"UI05 failed auto-import exposes retry popup without claiming success");fail=false;await Click(retry,"[data-action=retry]");await Until(()=>retrySession.Items.Count==1&&!retry.IsBusy);Check(retry.Pending is null,"UI05 popup retry persists exact failed result");}
            finally{retry.AllowClose=true;retry.Close();}
            string missing=Path.Combine(root,"old.pdf"),target=Path.Combine(root,"new.pdf");File.WriteAllText(missing,"isolated relink source");
            var relinkSession=new StorageSession(new StorageRepository(Path.Combine(root,"relink","storage.json")));await relinkSession.LoadAsync();var scanner=new StorageScanner();await relinkSession.RegisterAsync(await scanner.ScanAsync(new[]{missing},CancellationToken.None),new[]{missing});File.Move(missing,target);
            var relinkWindow=new StorageWindow(relinkSession);relinkWindow.RelinkPicker=_=>target;relinkWindow.Show();
            try
            {
                await relinkWindow.WebReady.WaitAsync(TimeSpan.FromSeconds(20));await relinkWindow.RefreshSourcesAsync();await Settled(relinkWindow);await Context(relinkWindow,missing);await Click(relinkWindow,".pg-context [data-action=manage]");await Settled(relinkWindow);await Click(relinkWindow,"[data-action=relink]");await Until(()=>relinkWindow.PendingRelink is not null&&!relinkWindow.IsBusy);await Settled(relinkWindow);
                Check(await Bool(relinkWindow,"document.querySelector('[data-action=apply-relink]')!==null"),"UI05 classification popup shows exact new-path comparison and apply action");await Save(relinkWindow,"relink");
                await Click(relinkWindow,"[data-action=close-popup]");await Settled(relinkWindow);Check(relinkWindow.PendingRelink is null&&relinkSession.Items.Single().Path==missing,"UI05 closing relink popup discards preview without locking main commands or changing connection");
                await Context(relinkWindow,missing);await Click(relinkWindow,".pg-context [data-action=manage]");await Settled(relinkWindow);await Click(relinkWindow,"[data-action=relink]");await Until(()=>relinkWindow.PendingRelink is not null&&!relinkWindow.IsBusy);await Settled(relinkWindow);
                await Click(relinkWindow,"[data-action=cancel-relink]");await Settled(relinkWindow);Check(relinkSession.Items.Single().Path==missing,"UI05 popup relink cancel preserves original registration");await Click(relinkWindow,"[data-action=relink]");await Until(()=>relinkWindow.PendingRelink is not null&&!relinkWindow.IsBusy);await Settled(relinkWindow);await Click(relinkWindow,"[data-action=apply-relink]");await Until(()=>relinkSession.Items.Single().Path==target&&!relinkWindow.IsBusy);await Settled(relinkWindow);
                Check(File.ReadAllText(target)=="isolated relink source"&&await Bool(relinkWindow,"document.querySelector('dialog p').textContent.includes('new.pdf')"),"UI05 popup applies durable relink and keeps new original details available");
            }
            finally {relinkWindow.AllowClose=true;relinkWindow.Close();}
        }
        finally {string full=Path.GetFullPath(root);if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("DesktopAgent-UI05Web-",StringComparison.Ordinal))throw new InvalidOperationException("unsafe fixture cleanup");Directory.Delete(full,true);}
    }
    public static async Task CheckLayoutAsync(StorageWindow window,string label)
    {await window.WebReady.WaitAsync(TimeSpan.FromSeconds(20));await Settled(window);Check(await Bool(window,"(()=>{const cells=[...document.querySelectorAll('.pg-slot')];return cells.length===48&&cells.every(b=>{const r=b.getBoundingClientRect();return r.width>35&&Math.abs(r.width-r.height)<1})&&document.querySelectorAll('.pg-blank button').length===0})()"),label);}
    private static string Slot(string path)=>"Array.from(document.querySelectorAll('.pg-slot[data-id]')).find(b=>b.dataset.id==="+JsonSerializer.Serialize(path)+")";
    private static async Task Click(StorageWindow window,string selector)
    {
        string script="(()=>{const button=document.querySelector("+JsonSerializer.Serialize(selector)+");if(!button||button.disabled)return false;button.click();return true})()";
        for(int i=0;i<100;i++){if(await Bool(window,script))return;await Task.Delay(20);}
        throw new InvalidOperationException("UI control not ready: "+selector);
    }
    private static async Task Fill(StorageWindow window,string value)=>await window.EvaluateScriptAsync("document.querySelector('dialog input').value="+JsonSerializer.Serialize(value));
    private static async Task Format(StorageWindow window,string value){await window.EvaluateScriptAsync("document.querySelector('[data-format]').value="+JsonSerializer.Serialize(value)+";document.querySelector('[data-format]').dispatchEvent(new Event('change',{bubbles:true}))");await Settled(window);}
    private static async Task Context(StorageWindow window,string path){await window.EvaluateScriptAsync("(()=>{const b="+Slot(path)+",r=b.getBoundingClientRect();b.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,clientX:r.x+20,clientY:r.y+20}))})()");await Settled(window);}
    private static async Task<bool> Bool(StorageWindow window,string script)=>await window.EvaluateScriptAsync(script)=="true";
    private static async Task Settled(StorageWindow window){window.UpdateLayout();await Task.Delay(100);window.UpdateLayout();}
    private static async Task CheckBackdropAsync(StorageWindow window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)) return;
        Console.WriteLine($"Backdrop OS effects: {new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled}; energy saver: {Windows.System.Power.PowerManager.EnergySaverStatus}; client animation: {SystemParameters.ClientAreaAnimation}; high contrast: {SystemParameters.HighContrast}");
        if(!DesktopAgent.Appearance.AppTheme.GlassAvailable) {
            var solid=DesktopAgent.Appearance.AppTheme.Brush("solid").Color;
            Check(await window.EvaluateScriptAsync("getComputedStyle(document.querySelector('.pg-window')).backgroundColor")==JsonSerializer.Serialize($"rgb({solid.R}, {solid.G}, {solid.B})"),"UI06 OS effect restrictions use the selected opaque theme surface");
            var fallback=(HwndSource?)typeof(StorageWindow).GetField("backdropSource",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window);
            Check(fallback is null||!IsWindowVisible(fallback.Handle),"UI06 unsupported host backdrop stays hidden");
            Console.WriteLine("SKIP native blur pixel transition: Windows effects/power policy disables host backdrop; opaque fallback verified.");
            return;
        }
        var stripes = new Grid();
        for(int i=0;i<8;i++)
        {
            stripes.ColumnDefinitions.Add(new ColumnDefinition());
            var stripe=new Border{Background=i%2==0?System.Windows.Media.Brushes.White:System.Windows.Media.Brushes.Black};
            Grid.SetColumn(stripe,i);stripes.Children.Add(stripe);
        }
        var backdrop=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Left=window.Left,Top=window.Top,Width=window.ActualWidth,Height=window.ActualHeight,Content=stripes};
        bool topmost=window.Topmost;
        try
        {
            backdrop.Show();window.Topmost=false;window.Activate();await Task.Delay(300);
            var visual=typeof(StorageWindow).GetField("backdropVisual",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window);
            if(visual is null)Console.WriteLine(typeof(StorageWindow).GetField("backdropError",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window));
            Check(visual is not null,"UI05 native window creates host backdrop composition");
            var source=(HwndSource)typeof(StorageWindow).GetField("backdropSource",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
            Console.WriteLine($"Backdrop diagnostics: root={(source.RootVisual as Border)?.Background}; target={source.CompositionTarget.BackgroundColor}; active={window.IsActive}; visible={IsWindowVisible(source.Handle)}; transitions={DesktopAgent.Appearance.GenieMotion.ActiveCount}");
            GetWindowRect(source.Handle,out var backingRect);GetWindowRect(new WindowInteropHelper(window).Handle,out var foregroundRect);
            Check(backingRect.Left==foregroundRect.Left&&backingRect.Top==foregroundRect.Top&&backingRect.Right==foregroundRect.Right&&backingRect.Bottom==foregroundRect.Bottom,"UI05 native backdrop follows the dragged window bounds");
            await window.EvaluateScriptAsync("document.querySelector('#storage-directions').style.visibility='hidden'");
            await Task.Delay(300);
            var point=window.PointToScreen(new Point(0,0));var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(window);
            using var image=new System.Drawing.Bitmap((int)(window.ActualWidth*dpi.DpiScaleX),(int)(window.ActualHeight*dpi.DpiScaleY));
            using(var graphics=System.Drawing.Graphics.FromImage(image))graphics.CopyFromScreen((int)point.X,(int)point.Y,0,0,image.Size);
            // A busy full run can reach the HWND before its asynchronous host-backdrop frame commits.
            // Wait a bounded time for the same pixel condition; keep the original blur thresholds below.
            for(int frame=0;frame<20;frame++) {
                var row=Enumerable.Range(20,image.Width-40).Select(x=>image.GetPixel(x,image.Height/2).R).ToArray();
                if(row.Max()-row.Min()>20&&row.Distinct().Count()>30)break;
                await Task.Delay(100);
                using var graphics=System.Drawing.Graphics.FromImage(image);graphics.CopyFromScreen((int)point.X,(int)point.Y,0,0,image.Size);
            }
            string? prefix=Environment.GetEnvironmentVariable("DESKTOP_AGENT_STORAGE_WEB_PREVIEW");if(prefix is not null)image.Save(prefix+"-native-blur.png");
            var samples=Enumerable.Range(20,image.Width-40).Select(x=>image.GetPixel(x,image.Height/2).R).ToArray();
            Check(image.GetPixel(2,image.Height/2).R>=250,"UI05 native blur leaves the outer margin transparent over white fixture");
            Check(GetAncestor(WindowFromPoint(new NativePoint{X=(int)point.X+2,Y=(int)point.Y+image.Height/2}),2)==new WindowInteropHelper(backdrop).Handle,"UI05 transparent outer margin leaves underlying window available for input");
            Console.WriteLine($"UI05 native blur sample min/max/distinct: {samples.Min()}/{samples.Max()}/{samples.Distinct().Count()}");
            int largestStep=samples.Zip(samples.Skip(1),(a,b)=>Math.Abs(a-b)).Max();
            if(samples.Max()-samples.Min()<=20) {
                Console.WriteLine("Backdrop web canvas: "+await window.EvaluateScriptAsync("JSON.stringify({html:getComputedStyle(document.documentElement).backgroundColor,body:getComputedStyle(document.body).backgroundColor,scheme:getComputedStyle(document.documentElement).colorScheme})"));
                using(var preview=new MemoryStream()) {await window.CaptureAsync(preview);preview.Position=0;var frame=BitmapFrame.Create(preview,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var rgba=new FormatConvertedBitmap(frame,System.Windows.Media.PixelFormats.Bgra32,null,0);var pixel=new byte[4];rgba.CopyPixels(new Int32Rect(rgba.PixelWidth/2,rgba.PixelHeight/2,1,1),pixel,4,0);Console.WriteLine("Hidden browser center BGRA: "+string.Join(',',pixel));}
                var browser=(FrameworkElement)typeof(StorageWindow).GetField("storageWeb",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
                browser.Visibility=Visibility.Hidden;await Task.Delay(250);using(var graphics=System.Drawing.Graphics.FromImage(image))graphics.CopyFromScreen((int)point.X,(int)point.Y,0,0,image.Size);
                var hidden=Enumerable.Range(20,image.Width-40).Select(x=>image.GetPixel(x,image.Height/2).R).ToArray();Console.WriteLine($"WPF browser hidden min/max/distinct: {hidden.Min()}/{hidden.Max()}/{hidden.Distinct().Count()}");browser.Visibility=Visibility.Visible;
            }
            Check(samples.Max()-samples.Min()>20&&samples.Distinct().Count()>30&&largestStep<15,"UI05 actual host backdrop softens sharp fixture stripes into gradual blurred transitions");
            var blurredCenter=image.GetPixel(image.Width/2,image.Height/2);
            await window.EvaluateScriptAsync("document.querySelector('#storage-directions').style.visibility=''");await Task.Delay(200);
            using(var graphics=System.Drawing.Graphics.FromImage(image))graphics.CopyFromScreen((int)point.X,(int)point.Y,0,0,image.Size);
            // Compare against this theme's real browser pixels; a fixed red-channel limit rejects warmer palettes.
            using(var preview=new MemoryStream()) {
                await window.CaptureAsync(preview);preview.Position=0;
                var frame=BitmapFrame.Create(preview,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                var rgba=new FormatConvertedBitmap(frame,System.Windows.Media.PixelFormats.Bgra32,null,0);var pixel=new byte[4];
                rgba.CopyPixels(new Int32Rect(rgba.PixelWidth/2,rgba.PixelHeight/2,1,1),pixel,4,0);
                double alpha=pixel[3]/255d;var actual=image.GetPixel(image.Width/2,image.Height/2);
                var expected=new[]{pixel[2]*alpha+blurredCenter.R*(1-alpha),pixel[1]*alpha+blurredCenter.G*(1-alpha),pixel[0]*alpha+blurredCenter.B*(1-alpha)};
                Console.WriteLine($"UI05 restored card center: {actual}; theme={DesktopAgent.Appearance.AppTheme.Current.Id}; expected RGB={string.Join(',',expected.Select(v=>Math.Round(v)))}");
                Check(pixel[3]>180&&Math.Abs(actual.R-expected[0])<24&&Math.Abs(actual.G-expected[1])<24&&Math.Abs(actual.B-expected[2])<24&&Math.Abs(actual.R-blurredCenter.R)>20,"UI05 actual native UI stays visible above the blur surface");
            }
            if(prefix is not null)image.Save(prefix+"-native-card.png");
            window.Hide();await Settled(window);Check(!IsWindowVisible(source.Handle),"UI05 hide also hides native blur surface");
            window.Show();window.Activate();await Settled(window);Check(IsWindowVisible(source.Handle),"UI05 reopening restores native blur behind the UI");
        }
        finally
        {
            await window.EvaluateScriptAsync("document.querySelector('#storage-directions').style.visibility=''");
            window.Topmost=topmost;backdrop.Close();window.Activate();
        }
    }
    private static async Task CheckNativeAddAsync(StorageWindow window)
    {
        int picks=0;window.FilePicker=()=>{picks++;return null;};
        GetCursorPos(out var cursor);bool topmost=window.Topmost;
        try
        {
            window.Topmost=true;window.Activate();await Settled(window);
            using var json=JsonDocument.Parse(await window.EvaluateScriptAsync("(()=>{const r=document.querySelector('[data-action=add]').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()"));
            var point=window.PointToScreen(new Point(json.RootElement.GetProperty("x").GetDouble(),json.RootElement.GetProperty("y").GetDouble()));
            MoveCursor(point);await Task.Delay(80);
            Check(GetAncestor(WindowFromPoint(new NativePoint{X=(int)point.X,Y=(int)point.Y}),2)==new WindowInteropHelper(window).Handle,"UI05 native blur does not intercept the add button");
            Input(2);Input(4);await Until(()=>picks==1);
            Check(picks==1,"UI05 physical Windows click reaches web add button and native picker boundary");
        }
        finally{Input(4);MoveCursor(new Point(cursor.X,cursor.Y));window.Topmost=topmost;window.FilePicker=null;}
    }
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]private static extern bool IsWindow(IntPtr window);
    private static async Task Until(Func<bool> ready){for(int i=0;i<200&&!ready();i++)await Task.Delay(20);Check(ready(),"UI05 web command completed");}
    private static async Task Save(StorageWindow window,string name){string? prefix=Environment.GetEnvironmentVariable("DESKTOP_AGENT_STORAGE_WEB_PREVIEW");if(prefix is null)return;using var stream=File.Create(prefix+"-"+name+".png");await window.CaptureAsync(stream);}
    private static async Task CheckNativeDragAsync(StorageWindow window)
    {
        var drag=(Border)typeof(StorageWindow).GetField("windowDragArea",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
        Check(ReferenceEquals(window.InputHitTest(new Point(80,34)),drag),"UI05 WPF header receives actual mouse input");
        using(var button=JsonDocument.Parse(await window.EvaluateScriptAsync("(()=>{const r=document.querySelector('[data-action=add]').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()")))
            Check(!ReferenceEquals(window.InputHitTest(new Point(button.RootElement.GetProperty("x").GetDouble(),button.RootElement.GetProperty("y").GetDouble())),drag),"UI05 header drag area leaves add button clickable");
        GetCursorPos(out var oldCursor);bool topmost=window.Topmost;var handle=new WindowInteropHelper(window).Handle;
        try
        {
            window.Left=80;window.Top=80;window.Topmost=true;window.Activate();await Settled(window);GetWindowRect(handle,out var before);
            var start=window.PointToScreen(new Point(80,34));var end=new Point(start.X+72,start.Y+48);
            await Task.Run(()=>{
                MoveCursor(start);Thread.Sleep(60);
                var observed=GetAncestor(WindowFromPoint(new NativePoint{X=(int)start.X,Y=(int)start.Y}),2);
                if(observed!=handle) {
                    GetCursorPos(out var actualCursor);
                    string state=window.Dispatcher.Invoke(()=>$"visible={window.IsVisible}; opacity={window.Opacity}; active={window.IsActive}; topmost={window.Topmost}; state={window.WindowState}; genie={DesktopAgent.Appearance.GenieMotion.IsActive(window)}; current header={window.PointToScreen(new Point(80,34))}");
                    Console.WriteLine($"UI05 native drag failure: requested={start}; actual cursor={actualCursor.X},{actualCursor.Y}; storage [{DescribeNative(handle)}]; observed [{DescribeNative(observed)}]; {state}");
                    throw new InvalidOperationException("native drag target is not isolated storage window");
                }
                Input(2);Thread.Sleep(100);MoveCursor(end);Thread.Sleep(100);Input(4);
            });
            await Settled(window);GetWindowRect(handle,out var after);
            Check(after.Left-before.Left>30&&after.Top-before.Top>20,"UI05 real Windows mouse down/move/up moves storage HWND");
            Console.WriteLine($"UI05 native drag delta: {after.Left-before.Left}, {after.Top-before.Top} physical pixels");
        }
        finally {Input(4);MoveCursor(new Point(oldCursor.X,oldCursor.Y));window.Topmost=topmost;}
    }
    internal static async Task DragInventoryAsync(StorageWindow window, Point startInWindow, Point endInWindow)
    {
        GetCursorPos(out var oldCursor); bool topmost=window.Topmost;
        var handle=new WindowInteropHelper(window).Handle;
        try
        {
            window.Topmost=true; window.Activate(); await Task.Delay(100);
            Point start=window.PointToScreen(startInWindow),end=window.PointToScreen(endInWindow);
            await Task.Run(()=>
            {
                MoveCursor(start);Thread.Sleep(70);
                if(GetAncestor(WindowFromPoint(new NativePoint{X=(int)start.X,Y=(int)start.Y}),2)!=handle)
                    throw new InvalidOperationException("inventory drag target is not isolated storage window");
                Input(2);Thread.Sleep(70);
                for(int step=1;step<=5;step++)
                { MoveCursor(new Point(start.X+(end.X-start.X)*step/5,start.Y+(end.Y-start.Y)*step/5));Thread.Sleep(30); }
                Input(4);
            });
            await Task.Delay(100);
        }
        finally {Input(4);MoveCursor(new Point(oldCursor.X,oldCursor.Y));window.Topmost=topmost;}
    }
    private static void MoveCursor(Point point)
    {
        int x=GetSystemMetrics(76),y=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        var value=new NativeInput{Type=0,Data=new NativeInputUnion{Mouse=new NativeMouse{X=(int)Math.Round((point.X-x)*65535/(width-1)),Y=(int)Math.Round((point.Y-y)*65535/(height-1)),Flags=0x8000|0x4000|1}}};
        if(SendInput(1,new[]{value},Marshal.SizeOf<NativeInput>())!=1)throw new InvalidOperationException("native pointer move unavailable");
    }
    private static void Input(uint flags){var value=new NativeInput{Type=0,Data=new NativeInputUnion{Mouse=new NativeMouse{Flags=flags}}};if(SendInput(1,new[]{value},Marshal.SizeOf<NativeInput>())!=1)throw new InvalidOperationException("native mouse input unavailable");}
    [StructLayout(LayoutKind.Sequential)]private struct NativePoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeMouse{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Explicit)]private struct NativeInputUnion{[FieldOffset(0)]public NativeMouse Mouse;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeInput{public uint Type;public NativeInputUnion Data;}
    [DllImport("user32.dll")]private static extern uint SendInput(uint count,NativeInput[] input,int size);
    [DllImport("user32.dll")]private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr window,out NativeRect rect);
    [DllImport("user32.dll")]private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")]private static extern IntPtr GetAncestor(IntPtr window,uint flags);
    private static void Check(bool value,string message){if(!value)throw new InvalidOperationException(message);Console.WriteLine("PASS: "+message);}
    private static string DescribeNative(IntPtr handle)
    {
        var name=new System.Text.StringBuilder(256);var title=new System.Text.StringBuilder(512);
        GetClassName(handle,name,name.Capacity);GetWindowText(handle,title,title.Capacity);GetWindowThreadProcessId(handle,out uint process);
        GetWindowRect(handle,out var bounds);
        return $"HWND=0x{handle.ToInt64():X}; pid={process}; class={name}; title={title}; bounds={bounds.Left},{bounds.Top},{bounds.Right},{bounds.Bottom}";
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(IntPtr window,System.Text.StringBuilder title,int count);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
}
