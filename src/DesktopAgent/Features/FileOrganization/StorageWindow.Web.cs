using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow
{
    private readonly WebView2CompositionControl storageWeb = new();
    private readonly TaskCompletionSource webReady = new();
    private bool webClosing, webPrepared;
    private string? popupKind, managedPath, managedCategory, confirmation;
    private readonly TextBlock webNotice = new() { Text="펫 창고 준비 중…",Foreground=DesktopAgent.Appearance.AppTheme.Brush("ink"),Margin=new Thickness(24),TextWrapping=TextWrapping.Wrap };
    private readonly Border windowDragArea = new() { Name="StorageWindowDragArea",Background=Brushes.Transparent,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(12,10,0,0),Height=58 };
    public Task WebReady => webReady.Task;
    public string? WebError { get; private set; }
    public Task<string> EvaluateScriptAsync(string script) => storageWeb.CoreWebView2.ExecuteScriptAsync(script);
    public Task CaptureAsync(Stream output) => storageWeb.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);

    private void ConfigureWebSurface()
    {
        IsVisibleChanged+=(_,_)=> {if(IsVisible)Appearance.GenieMotion.ReserveOrigin(this);};
        storageWeb.DefaultBackgroundColor=System.Drawing.Color.Transparent;
        var surface=new Grid();surface.Children.Add(storageWeb);surface.Children.Add(webNotice);surface.Children.Add(windowDragArea);Content=surface;
        WindowChrome.SetIsHitTestVisibleInChrome(windowDragArea,true);
        SizeChanged+=(_,_)=>windowDragArea.Width=Math.Max(100,ActualWidth-252);
        windowDragArea.MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed&&IsVisible&&!webClosing&&popupKind is null){e.Handled=true;DragMove();}};
        Loaded+=async(_,_)=>await InitializeWebSurfaceAsync();
        Activated+=(_,_)=>{if(webPrepared)storageWeb.Focus();};
        Closed+=(_,_)=>{webClosing=true;webReady.TrySetCanceled();storageWeb.Dispose();};
    }
    private async Task InitializeWebSurfaceAsync()
    {
        try
        {
            string profile=(Application.Current as App)?.StorageWebProfilePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopAgent","StorageWebView");
            var environment=await CoreWebView2Environment.CreateAsync(null,profile).WaitAsync(TimeSpan.FromSeconds(10));
            if(webClosing)return;
            await storageWeb.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(10));
            if(webClosing)return;
            var core=storageWeb.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;core.Settings.AreDevToolsEnabled=false;core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.IsStatusBarEnabled=false;core.Settings.IsZoomControlEnabled=false;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;core.DownloadStarting+=(_,e)=>e.Cancel=true;
            core.NavigationStarting+=(_,e)=>{if(!TrustedStorage(e.Uri))e.Cancel=true;};
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            core.WebResourceRequested+=(_,e)=>{if(!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Host!="storage.local")e.Response=core.Environment.CreateWebResourceResponse(null,403,"Forbidden","");};
            core.ProcessFailed+=(_,_)=>WebFailed("펫 창고 화면이 중단되었습니다. 창을 닫고 앱을 다시 시작해주세요.");
            core.SetVirtualHostNameToFolderMapping("storage.local",Path.Combine(AppContext.BaseDirectory,"WebUI"),CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived+=async(_,e)=>{
                if(webClosing||!TrustedStorage(e.Source))return;
                try { await ReceiveStorageAsync(e); }
                catch(Exception ex) when(ex is not OutOfMemoryException) { Report(StoragePhase.Failed,"요청 실패 · "+ex.Message);Refresh(); }
            };
            Appearance.WebTheme.Connect(this,core,TrustedStorage);
            core.Navigate("https://storage.local/storage.html");
            await WebReady.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { if(!webClosing)WebFailed("펫 창고 화면을 준비하지 못했습니다. 앱을 다시 시작해주세요."); }
    }
    private void WebFailed(string message)
    {WebError=message;webPrepared=false;webNotice.Text=message;webNotice.Visibility=Visibility.Visible;webReady.TrySetException(new InvalidOperationException(message));}
    private static bool TrustedStorage(string source) => Uri.TryCreate(source,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host=="storage.local"&&uri.IsDefaultPort&&uri.AbsolutePath=="/storage.html";
    private object? WebItem(StorageItem? item) => item is null?null:new { id=item.Path,name=item.Name,path=item.Path,kind=TypeOf(item),accessible=item.Accessible,reason=item.Reason,
        classes=session.CategoryNames(item.Path),modified=item.ModifiedUtc?.ToLocalTime().ToString("g"),size=item.Size,canOpen=item.Accessible&&(item.IsDirectory||StorageOpener.CanOpenDocument(item.Path)) };
    private void PublishStorage()
    {
        if(!webPrepared||webClosing||storageWeb.CoreWebView2 is null)return;
        if(relinkPreview is not null&&popupKind is null&&!IsBusy){managedPath=relinkPreview.Original.Path;popupKind="manage";}
        windowDragArea.IsHitTestVisible=popupKind is null;
        var managed=session.Items.FirstOrDefault(i=>StorageSession.Same(i.Path,managedPath??""));
        var model=new { type="model",category=Category,categories=session.Categories.Select(c=>new{id=c.Id,name=c.Name}),format=Format,sort=sortFilter.SelectedItem as string,
            folder=currentFolder,total=visibleItems.Count,page,pages=Math.Max(1,(visibleItems.Count+PageSize-1)/PageSize),
            items=visibleItems.Skip(page*PageSize).Take(PageSize).Select(WebItem),selected=WebItem(SelectedItem),status=status.Text,scope=scope.Text,
            busy=IsBusy,canMutate=!IsBusy&&!HasPreview&&session.LoadError is null,canCancel=cancel.IsEnabled,canAccept=accept.IsEnabled,hasPending=pending is not null,
            popup=popupKind,managed=WebItem(managed),managedCategory,confirmation,relink=relinkPreview is null?null:new{summary=relinkPreview.Summary,target=relinkPreview.Target},
            motion=SystemParameters.ClientAreaAnimation };
        storageWeb.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(model));
    }
    private async Task ReceiveStorageAsync(CoreWebView2WebMessageReceivedEventArgs message)
    {
        using var document=JsonDocument.Parse(message.WebMessageAsJson);var input=document.RootElement;
        string? action=input.GetProperty("type").GetString();
        string? Value(string key) => input.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
        if(action=="ready"){webPrepared=true;PublishStorage();return;}
        if(action=="prepared"){webNotice.Visibility=Visibility.Collapsed;if(IsVisible)storageWeb.Focus();webReady.TrySetResult();PublishStorage();return;}
        if(!webReady.Task.IsCompletedSuccessfully||!IsVisible||webClosing)return;
        string? path=Value("id"),value=Value("value");
        var item=visibleItems.FirstOrDefault(i=>StorageSession.Same(i.Path,path??""));
        if(item is null&&popupKind=="manage"&&StorageSession.Same(managedPath??"",path??""))item=session.Items.FirstOrDefault(i=>StorageSession.Same(i.Path,path??""));
        if(action=="close"){Hide();return;}
        if(action=="cancel"){cancellation?.Cancel();return;}
        if(action=="close-popup"){if(relinkPreview is not null&&!IsBusy)CancelRelink();popupKind=null;confirmation=null;PublishStorage();return;}
        if(action=="operation"){popupKind="operation";PublishStorage();return;}
        if(action=="retry"&&accept.IsEnabled){await AcceptPendingAsync();if(pending is null)popupKind=null;PublishStorage();return;}
        if(action=="discard"&&discard.IsEnabled){DiscardPending();popupKind=null;PublishStorage();return;}
        if(action=="cancel-relink"&&!IsBusy){CancelRelink();popupKind="manage";PublishStorage();return;}
        if(action=="apply-relink"&&applyRelink.IsEnabled){string? target=relinkPreview?.Target;await ApplyRelinkAsync();if(relinkPreview is null)managedPath=target;popupKind="manage";PublishStorage();return;}
        if(IsBusy||HasPreview)return;
        switch(action)
        {
            case "add": if(files.IsEnabled)PickFiles();break;
            case "drop":
                if(files.IsEnabled){var paths=message.AdditionalObjects?.OfType<CoreWebView2File>().Select(f=>f.Path).ToArray()??Array.Empty<string>();if(paths.Length>0)await ImportAsync(paths);}
                break;
            case "refresh":await RefreshSourcesAsync();break;
            case "category":
                categoryFilter.SelectedItem=categoryFilter.Items.Cast<StorageCategory>().FirstOrDefault(c=>c.Id==value)??categoryFilter.Items[0];break;
            case "format": if(formatFilter.Items.Contains(value))formatFilter.SelectedItem=value;break;
            case "sort": if(sortFilter.Items.Contains(value))sortFilter.SelectedItem=value;break;
            case "previous": if(previous.IsEnabled){page--;RefreshSlots();}break;
            case "next": if(next.IsEnabled){page++;RefreshSlots();}break;
            case "back":Browse(null);break;
            case "select":if(item is not null)SelectItem(item.Path);break;
            case "open":
                if(item is {Accessible:true}){SelectItem(item.Path);if(item.IsDirectory)Browse(item.Path);else if(StorageOpener.CanOpenDocument(item.Path))await OpenSelectedAsync(false);}break;
            case "locate":if(item is {Accessible:true}){SelectItem(item.Path);await OpenSelectedAsync(true);}break;
            case "manage":
                if(item is not null&&session.Items.Any(i=>StorageSession.Same(i.Path,item.Path))){managedPath=item.Path;SelectItem(item.Path);popupKind="manage";}break;
            case "new-category":popupKind="new-category";break;
            case "edit-category": if(session.Categories.Any(c=>c.Id==value)){managedCategory=value;popupKind="edit-category";}break;
            case "create-category":
                if(session.LoadError is null){int before=session.Categories.Count;await ChangeAsync(()=>session.CreateCategoryAsync(value??""));var created=session.Categories.FirstOrDefault(c=>c.Name==value?.Trim());if(session.Categories.Count>before&&created is not null){categoryFilter.SelectedItem=categoryFilter.Items.Cast<StorageCategory>().Single(c=>c.Id==created.Id);popupKind=null;}}break;
            case "rename-category":if(session.Categories.Any(c=>c.Id==managedCategory))await ChangeAsync(()=>session.RenameCategoryAsync(managedCategory!,value??""));break;
            case "delete-category":if(session.Categories.Any(c=>c.Id==managedCategory)){confirmation="delete-category";popupKind="confirm";}break;
            case "assign": case "remove-category": case "unregister": case "relink":
                var managed=session.Items.FirstOrDefault(i=>StorageSession.Same(i.Path,managedPath??""));
                if(managed is null||session.LoadError is not null)break;
                if(action=="assign"&&session.Categories.Any(c=>c.Id==value))await ChangeAsync(()=>session.AssignAsync(managed,value!));
                if(action=="remove-category"&&session.Categories.Any(c=>c.Id==value)){managedCategory=value;confirmation="remove-category";popupKind="confirm";}
                if(action=="unregister"){confirmation="unregister";popupKind="confirm";}
                if(action=="relink"&&!managed.Accessible){SelectItem(managed.Path);PickRelink();}
                break;
            case "confirm":
                var target=session.Items.FirstOrDefault(i=>StorageSession.Same(i.Path,managedPath??""));
                if(confirmation=="delete-category"&&session.Categories.Any(c=>c.Id==managedCategory))await ChangeAsync(()=>session.DeleteCategoryAsync(managedCategory!));
                else if(target is not null&&confirmation=="remove-category"&&session.Categories.Any(c=>c.Id==managedCategory))await ChangeAsync(()=>session.RemoveCategoryAsync(target,managedCategory!));
                else if(target is not null&&confirmation=="unregister")await ChangeAsync(()=>session.UnregisterAsync(target));
                confirmation=null;popupKind=null;break;
        }
        PublishStorage();
    }
}
