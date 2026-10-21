using System;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopAgent.Features.FileOrganization;
using DesktopAgent.Features.News;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class UiHardeningTests
{
    private static void Check(bool value,string label)
    { if(!value)throw new InvalidOperationException("UI hardening: "+label);Console.WriteLine("PASS UI hardening: "+label); }
    private static async Task Key(CoreWebView2 core,string key,int code)
    {
        foreach(string type in new[]{"keyDown","keyUp"})
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",JsonSerializer.Serialize(new{type,key,windowsVirtualKeyCode=code,text=type=="keyDown"?(key=="Enter"?"\r":key==" "?" ":""):""}));
    }
    private static async Task Wait(Func<Task<bool>> condition)
    { for(int i=0;i<100;i++){if(await condition())return;await Task.Delay(20);}throw new TimeoutException("UI hardening state"); }
    internal static async Task StorageAsync(StorageWindow window)
    {
        var web=(WebView2CompositionControl)typeof(StorageWindow).GetField("storageWeb",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
        window.Activate();web.Focus();
        var core=web.CoreWebView2;
        await window.EvaluateScriptAsync("window.hardenModel=null;window.chrome.webview.addEventListener('message',e=>{if(e.data.type==='model')window.hardenModel=e.data;});");
        void Publish()=>typeof(StorageWindow).GetMethod("PublishStorage",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
        async Task<bool> Is(string expression)=>await window.EvaluateScriptAsync(expression)=="true";
        async Task Model(string changes)
        {
            string json=JsonSerializer.Deserialize<string>(await window.EvaluateScriptAsync("JSON.stringify({...window.hardenModel,"+changes+"})"))!;
            core.PostWebMessageAsJson(json);await Task.Delay(100);
        }
        Publish();await Wait(()=>Is("window.hardenModel!==null"));
        Check(await Is("document.querySelector('[data-action=operation]').tagName==='BUTTON'&&document.querySelector('[data-action=operation]').disabled"),"idle operation entry is a semantic disabled button");
        await Model("busy:true,canMutate:false,canCancel:true");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=operation]').focus()");
        await Key(core,"Enter",13);
        await Wait(()=>Is("document.querySelector('dialog').open"));
        Check(await Is("document.querySelector('dialog h3').textContent==='등록 결과'"),"Enter opens operation dialog through production command bridge");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=close-popup]').click()");
        await Wait(()=>Is("!document.querySelector('dialog').open"));
        await Model("hasPending:true");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=operation]').focus()");
        await Key(core," ",32);await Wait(()=>Is("document.querySelector('dialog').open"));
        Check(true,"Space opens operation dialog through native button behavior");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=close-popup]').click()");
        await Wait(()=>Is("!document.querySelector('dialog').open"));
        Publish();await Task.Delay(100);
        await window.EvaluateScriptAsync("document.querySelectorAll('.pg-tab')[1].focus();window.hardenCategory=document.activeElement.dataset.category");
        Publish();await Task.Delay(100);
        Check(await Is("document.activeElement.dataset.category===window.hardenCategory"),"category focus survives asynchronous host model replacement");
        await Model("categories:window.hardenModel.categories.filter(c=>c.id!==window.hardenCategory)");
        Check(await Is("document.activeElement.matches('.pg-tab')&&!document.activeElement.disabled"),"removed category moves focus to a remaining category");
        Publish();await Task.Delay(100);
        await window.EvaluateScriptAsync("document.querySelector('[data-action=sort]').focus();document.activeElement.click();document.querySelector('[data-sort]').focus()");
        await Key(core,"Escape",27);
        Check(await Is("document.activeElement.dataset.action==='sort'&&document.activeElement.getAttribute('aria-expanded')==='false'"),"Escape restores sort opener and collapsed state");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=new-category]').focus();document.activeElement.click()");
        await Wait(()=>Is("document.querySelector('dialog').open"));
        await window.EvaluateScriptAsync("document.querySelector('dialog input').value='긴 이름 한글 😀 العربية';document.querySelector('dialog input').focus()");
        Publish();await Task.Delay(100);
        Check(await Is("document.activeElement.matches('dialog input')&&document.activeElement.value==='긴 이름 한글 😀 العربية'"),"popup input and mixed-script draft survive background model update");
        await window.EvaluateScriptAsync("document.querySelector('[data-action=close-popup]').click()");
        await Wait(()=>Is("!document.querySelector('dialog').open"));await Task.Delay(50);
        Check(await Is("document.activeElement.dataset.action==='new-category'"),"popup close restores recreated opener by identity");
    }
    internal static async Task NewsAsync(NewsWindow window)
    {
        // Execute the production render path in the real document; preserve original data.
        Check(await window.EvaluateScriptAsync("(()=>{const b=document.querySelectorAll('.article')[2];b.focus();const id=b.dataset.id;render();return document.activeElement.dataset.id===id})()") == "true","news article focus survives model render");
        Check(await window.EvaluateScriptAsync("(()=>{const b=document.querySelectorAll('#tabs button')[1];b.focus();const id=b.dataset.category;render();return document.activeElement.dataset.category===id})()") == "true","news category focus survives model render");
        Check(await window.EvaluateScriptAsync("(()=>{const saved=model;const b=document.querySelectorAll('.article')[2];b.focus();const id=b.dataset.id;model={...model,articles:model.articles.filter(a=>a.id!==id)};render();const ok=document.activeElement.matches('.article')&&document.activeElement.dataset.id!==id;model=saved;render();return ok})()") == "true","removed news article moves focus to a remaining article");
        Check(await window.EvaluateScriptAsync("(()=>{showSettings();const input=document.querySelector('#choices input');input.focus();render();const ok=document.activeElement===input;back();return ok})()") == "true","background news render does not steal settings input focus");
    }
}
