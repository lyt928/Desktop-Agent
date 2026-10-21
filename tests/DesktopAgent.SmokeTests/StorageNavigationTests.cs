using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.FileOrganization;
using System.Windows;

internal static class StorageNavigationTests
{
    private static void Check(bool pass, string message)
    { if (!pass) throw new InvalidOperationException("Storage navigation: " + message); Console.WriteLine("PASS storage navigation: " + message); }
    private static async Task Until(Func<bool> condition)
    { for(int n=0;n<200&&!condition();n++) await Task.Delay(25); if(!condition())throw new TimeoutException("Storage navigation state did not settle"); }
    private static string Quote(string value)=>JsonSerializer.Serialize(value);
    private static Task Click(StorageWindow window,string action)=>window.EvaluateScriptAsync($"document.querySelector('[data-action={action}]').click()");
    private static async Task OpenFolder(StorageWindow window,string path)
    {
        await window.EvaluateScriptAsync($"[...document.querySelectorAll('.pg-slot[data-id]')].find(b=>b.dataset.id==={Quote(path)}).dispatchEvent(new MouseEvent('dblclick',{{bubbles:true}}))");
        await Until(()=>window.VisibleItems.All(i=>Path.GetDirectoryName(i.Path)==path));
    }
    private static string Snapshot(string root)=>string.Join("\n",Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
        .OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).Select(p=>Path.GetRelativePath(root,p)+":"+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))));
    private static async Task DragFirstTwo(StorageWindow window)
    {
        await window.EvaluateScriptAsync("window.dragProbe=[];window.addEventListener('error',e=>dragProbe.push(e.message));for(const t of ['pointerdown','pointermove','pointerup','pointercancel','gotpointercapture','lostpointercapture'])document.addEventListener(t,e=>dragProbe.push({type:t,target:e.target.className,x:e.clientX,y:e.clientY,button:e.button,capture:document.querySelector('.pg-inventory').hasPointerCapture(e.pointerId),disabled:document.querySelector('[data-action=add]').disabled,popup:document.querySelector('.pg-popup').open}),true);window.addEventListener('blur',()=>dragProbe.push('blur'))");
        using var positions=JsonDocument.Parse(await window.EvaluateScriptAsync("(()=>{const r=document.querySelector('.pg-inventory').getBoundingClientRect(),s=document.querySelectorAll('.pg-slot[data-id]')[1].getBoundingClientRect();return {x:r.left+5,y:s.top+2,endX:s.right+2,endY:s.bottom+2}})()"));
        var p=positions.RootElement;
        double x=p.GetProperty("x").GetDouble(),y=p.GetProperty("y").GetDouble(),endX=p.GetProperty("endX").GetDouble(),endY=p.GetProperty("endY").GetDouble();
        await StorageGlassTests.DragInventoryAsync(window,new Point(x,y),new Point(endX,endY));
        string count=await window.EvaluateScriptAsync("document.querySelectorAll('.pg-slot[aria-pressed=true]').length");
        string probe=count=="2"?"":await window.EvaluateScriptAsync("JSON.stringify({events:dragProbe,selection:document.querySelector('[data-selected-name]').textContent,marqueeHidden:document.querySelector('.pg-marquee').hidden})");
        Check(count=="2", "real Windows mouse drag selects both intersecting slots: count="+count+" "+probe);
    }

    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-StorageNavigation-"+Guid.NewGuid().ToString("N"));
        string originals=Directory.CreateDirectory(Path.Combine(root,"originals")).FullName;
        string folder=Directory.CreateDirectory(Path.Combine(originals,"A")).FullName;
        string sub=Directory.CreateDirectory(Path.Combine(folder,"Sub")).FullName;
        string first=Path.Combine(folder,"first.pdf"),second=Path.Combine(folder,"second.txt"),deep=Path.Combine(sub,"deep.txt"),keep=Path.Combine(sub,"keep.txt"),loose=Path.Combine(originals,"loose.txt");
        foreach(string file in new[]{first,second,deep,keep,loose})File.WriteAllText(file,"synthetic original "+Path.GetFileName(file));
        string before=Snapshot(originals),db=Path.Combine(root,"app","storage.json");
        bool failSave=false;int saves=0;
        var session=new StorageSession(new StorageRepository(db,()=>{saves++;if(failSave)throw new IOException("synthetic commit failure");}));
        var scanner=new StorageScanner();
        StorageWindow? window=null;
        try
        {
            await session.LoadAsync();
            await session.RegisterAsync(await scanner.ScanAsync([folder,loose],CancellationToken.None),[folder,loose]);
            await session.RegisterAsync(await scanner.ScanAsync([keep],CancellationToken.None),[keep]);
            window=new StorageWindow(session);window.Show();await window.WebReady.WaitAsync(TimeSpan.FromSeconds(25));
            await Task.Delay(150);
            Check(window.VisibleItems.Count==2&&window.VisibleItems.Any(i=>i.Path==folder)&&window.VisibleItems.Any(i=>i.Path==loose),"default view shows a folder and loose file without spilling descendants");
            await OpenFolder(window,folder);
            Check(window.VisibleItems.Count==3&&window.VisibleItems.Any(i=>i.Path==sub)&&!window.VisibleItems.Any(i=>i.Path==deep),"double click shows only immediate children");
            await OpenFolder(window,sub);Check(window.VisibleItems.Count==2,"nested double click opens the next folder level");
            await Click(window,"back");await Until(()=>window.VisibleItems.Any(i=>i.Path==sub));
            Check(window.VisibleItems.Count==3,"back returns one level instead of jumping to root");
            await Click(window,"back");await Until(()=>window.VisibleItems.Any(i=>i.Path==folder));
            Check(window.VisibleItems.Count==2,"back stops at registered roots instead of exposing the parent disk");

            byte[] saved=File.ReadAllBytes(db);int previousSaves=saves;
            await session.UnregisterManyAsync([first,second]);
            Check(saves==previousSaves+1&&!session.Items.Any(i=>i.Path==first||i.Path==second),"batch unregister commits all selected items in one save");
            Check(Snapshot(originals)==before,"batch unregister leaves every original file and its content unchanged");
            await session.RegisterAsync(await scanner.ScanAsync([first,second],CancellationToken.None),[first,second]);
            saved=File.ReadAllBytes(db);failSave=true;
            bool rejected=false;try{await session.UnregisterManyAsync([first,second]);}catch(IOException){rejected=true;}
            Check(rejected&&saved.SequenceEqual(File.ReadAllBytes(db))&&session.Items.Any(i=>i.Path==first)&&session.Items.Any(i=>i.Path==second),"failed batch save preserves both registrations and the durable document");
            failSave=false;
            bool invalid=false;try{await session.UnregisterManyAsync([first,Path.Combine(root,"unknown")]);}catch(InvalidOperationException){invalid=true;}
            Check(invalid&&saved.SequenceEqual(File.ReadAllBytes(db)),"unknown selection rejects the whole batch without partial removal");

            window.Browse(null);await Task.Delay(100);
            await window.EvaluateScriptAsync("(()=>{const box=document.querySelector('.pg-inventory');box.focus();box.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,key:'a',ctrlKey:true}))})()");
            await Task.Delay(80);
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.pg-slot[aria-pressed=true]').length")=="2","Ctrl+A selects all registered roots on the current page");
            await OpenFolder(window,folder);await Task.Delay(80);
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.pg-slot[aria-pressed=true]').length")=="0","entering a different folder clears the previous selection");
            window.Browse(null);await Task.Delay(100);
            await DragFirstTwo(window);
            await Click(window,"unregister-selected");await Task.Delay(100);
            Check(await window.EvaluateScriptAsync("document.querySelector('.pg-popup').textContent.includes('원본 파일·폴더는 삭제하지 않습니다')")=="true","bulk preview identifies original preservation before removal");
            await Capture(window,"storage-folder-confirm.png");
            Check(saved.SequenceEqual(File.ReadAllBytes(db)),"opening the confirmation never changes saved registrations");
            await Click(window,"close-popup");await Task.Delay(80);
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.pg-slot[aria-pressed=true]').length")=="2","cancelling removal keeps the selected items");
            await Capture(window,"storage-folder-wide.png");
            window.Width=520;window.Height=520;await Task.Delay(150);
            await StorageGlassTests.CheckLayoutAsync(window,"folder navigation and selection retain 48 square slots at 520 DIP");
            await Capture(window,"storage-folder-small.png");
            window.Width=680;window.Height=680;await Task.Delay(100);
            failSave=true;
            await Click(window,"unregister-selected");await Task.Delay(80);await Click(window,"confirm");
            await Until(()=>!window.IsBusy&&window.StatusText.StartsWith("저장 실패"));
            Check(saved.SequenceEqual(File.ReadAllBytes(db))&&await window.EvaluateScriptAsync("document.querySelector('.pg-popup').open&&document.querySelectorAll('.pg-slot[aria-pressed=true]').length===2")=="true","failed UI commit keeps confirmation and selection available for an explicit retry");
            failSave=false;
            await Click(window,"confirm");
            await Until(()=>!window.IsBusy&&!session.Items.Any(i=>i.Path==folder));
            Check(!session.Items.Any(i=>i.Path==loose)&&session.Items.Any(i=>i.Path==keep)&&session.Items.Any(i=>i.Path==first),"selected folder and file are removed while independently registered descendants survive");
            var restored=new StorageSession(new StorageRepository(db));await restored.LoadAsync();
            Check(!restored.Items.Any(i=>i.Path==folder||i.Path==loose)&&restored.Items.Any(i=>i.Path==keep),"restart preserves bulk removal and separate descendants");
            await restored.RefreshAsync(scanner,CancellationToken.None);
            Check(!restored.Items.Any(i=>i.Path==deep||i.Path==loose),"refresh does not resurrect removed inherited folder content");
            Check(Snapshot(originals)==before,"navigation, browser selection and persisted batch removal never modify originals");
        }
        finally
        {
            if(window is not null){window.AllowClose=true;window.Close();}
            string full=Path.GetFullPath(root);
            if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("DesktopAgent-StorageNavigation-",StringComparison.Ordinal))throw new IOException("Unsafe test cleanup");
            Directory.Delete(full,true);
        }
    }
    private static async Task Capture(StorageWindow window,string name)
    {string path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..",".tools",name));using var output=File.Create(path);await window.CaptureAsync(output);}
}
