using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;
using Forms = System.Windows.Forms;

internal static class MenuTests
{
    public static async Task RunAsync(CharacterWindow character)
    {
        Check(FeatureCatalog.Groups.Count==6,"six current feature categories");
        foreach(string type in new[]{"watch","watch","focus","focus"}) {
            var current=await OpenMenuAsync();
            await current.EvaluateScriptAsync("chrome.webview.postMessage({type:'"+type+"'})");
            await Task.Delay(100);
            Check(!current.IsMenuOpen,"current character control dismisses menu: "+type);
        }
        Check(character.Mode==CompanionMode.Normal&&character.IsBehaviorTimerRunning,"current character controls toggle back to normal");
        var characterMenu = await OpenMenuAsync();
        await characterMenu.EvaluateScriptAsync("document.querySelector('#pet').click()");
        Check(await characterMenu.EvaluateScriptAsync("document.querySelectorAll('#entries [data-id=manual],#entries [data-id=dance]').length") == "2" &&
            await characterMenu.EvaluateScriptAsync("document.querySelector('#entries [data-id=quiet]')===null") == "true",
            "character submenu exposes manual control and dance without retired quiet mode");
        await characterMenu.EvaluateScriptAsync("document.querySelector('#entries [data-id=dance]').click()");
        await Task.Delay(100);
        Check(character.Mode == CompanionMode.Dance && !characterMenu.IsMenuOpen, "actual character menu starts ten-second dance");
        character.SetMode(CompanionMode.Normal);
        characterMenu = await OpenMenuAsync();
        await characterMenu.EvaluateScriptAsync("document.querySelector('#pet').click();document.querySelector('#entries [data-id=manual]').click()");
        await Task.Delay(100);
        Check(character.Mode == CompanionMode.Manual && character.IsActive, "actual character menu hands keyboard focus to manual control");
        character.SetMode(CompanionMode.Normal);
        bool exit = false;
        var settings = new SettingsWindow(character, () => exit = true);
        settings.Open(); await Task.Delay(100);
        SavePreview(settings, "DESKTOP_AGENT_SETTINGS_PREVIEW");
        Check(settings.Title == "설정" && settings.FindName("FeatureA") is null,
            "settings replace anonymous placeholders with named features");
        foreach (var group in FeatureCatalog.Groups)
            foreach (var feature in group.Entries)
                Check(settings.FindName("Setting_" + feature.Id) is CheckBox toggle &&
                    toggle.IsChecked == MenuVisibility.IsVisible(feature.Id),
                    "settings expose persisted menu visibility: " + feature.Id);
        Check(settings.FindName("Setting_CharacterInteraction") is TextBlock, "settings include character extension");
        Click(settings, "Focus");
        Check(character.Mode == CompanionMode.Focus, "settings focus mode is connected");
        Click(settings, "Focus");
        Check(character.Mode == CompanionMode.Normal && settings.FindName("Quiet") is null, "focus toggles off and retired quiet control is absent");
        Click(settings, "ExitApp");
        Check(exit && !settings.IsVisible, "settings exit dispatches shutdown callback");
        var closeSettings = new SettingsWindow(character, () => { });
        closeSettings.Open(); await Task.Delay(100); Click(closeSettings, "CloseSettings");
        Check(!closeSettings.IsVisible && character.IsBehaviorTimerRunning, "settings X closes without exiting");

        // Exercise actual tray handoff between the menu surfaces.
        var tray = typeof(App).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(Application.Current)!;
        var trayMenu = (Forms.ContextMenuStrip)tray.GetType().GetField("menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
        foreach (var group in FeatureCatalog.Groups)
        {
            var category = (Forms.ToolStripMenuItem)trayMenu.Items["Category_" + group.Id]!;
            Check(category.Text == group.Label && category.DropDownItems.Count == (group.DirectEntry is null ? group.Entries.Count : 0), "tray category: " + group.Id);
            if (group.DirectEntry is not null) continue;
            foreach (var feature in group.Entries)
                Check(category.DropDownItems["Feature_" + feature.Id]!.Enabled == feature.CanOpen, "tray availability: " + feature.Id);
        }
        tray.GetType().GetMethod("ShowMenu")!.Invoke(tray, null);
        var glass = System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<GlassMenuWindow>(Application.Current.Windows));
        await GlassMenuTests.WaitReady(glass);
        Check(glass.IsVisible && character.IsVisible, "tray opens glass menu beside real character");
        await glass.EvaluateScriptAsync("document.querySelector('#settings').click()");
        await Task.Delay(150);
        var liveSettings = (SettingsWindow)tray.GetType().GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
        Check(liveSettings.IsVisible && character.IsVisible, "glass opens existing settings and restores character");
        liveSettings.Close();
        var storageMenu=await OpenFeatureAsync("StorageOpen");
        var storage=System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<DesktopAgent.Features.FileOrganization.StorageWindow>(Application.Current.Windows));
        Check(storage.IsVisible&&!storageMenu.IsVisible,"current menu opens storage");storage.Hide();
        ((Forms.ToolStripMenuItem)trayMenu.Items["Category_Files"]!).PerformClick();
        Check(storage.IsVisible,"system tray reuses storage");storage.Hide();
        await OpenFeatureAsync("Chat");
        var chat=System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<DesktopAgent.Features.Chat.ChatWindow>(Application.Current.Windows));
        Check(chat.IsVisible,"current menu opens chat");chat.Hide();
        ((Forms.ToolStripMenuItem)trayMenu.Items["Category_Chat"]!).PerformClick();
        Check(chat.IsVisible,"system recovery menu reuses chat");chat.Hide();
    }
    private static void Click(Window window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal static async Task<GlassMenuWindow> OpenMenuAsync()
    {
        var tray=typeof(App).GetField("tray",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(Application.Current)!;
        tray.GetType().GetMethod("ShowMenu")!.Invoke(tray,null);
        var menu=System.Linq.Enumerable.Single(System.Linq.Enumerable.OfType<GlassMenuWindow>(Application.Current.Windows));
        await GlassMenuTests.WaitReady(menu);
        if(!menu.IsMenuOpen)menu.Open();
        await Task.Delay(120);
        return menu;
    }
    internal static async Task<GlassMenuWindow> OpenFeatureAsync(string id)
    {
        var menu=await OpenMenuAsync();
        var group=System.Linq.Enumerable.Single(FeatureCatalog.Groups,g=>System.Linq.Enumerable.Any(g.Entries,e=>e.Id==id));
        await ClickWebAsync(menu,".group[data-group='"+group.Id+"']");
        if(group.DirectEntry is null)await ClickWebAsync(menu,"[data-id='"+id+"']");
        for(int i=0;i<100&&menu.IsMenuOpen;i++)await Task.Delay(20);
        Check(!menu.IsMenuOpen,"current menu dispatches "+id);
        return menu;
    }
    private static async Task ClickWebAsync(GlassMenuWindow menu,string selector)
    {
        string query=System.Text.Json.JsonSerializer.Serialize(selector);
        for(int i=0;i<100;i++) {
            if(await menu.EvaluateScriptAsync("(()=>{const b=document.querySelector("+query+");if(!b||b.disabled||!b.getClientRects().length)return false;b.click();return true})()") == "true") {await Task.Delay(80);return;}
            await Task.Delay(20);
        }
        throw new InvalidOperationException("Current menu control unavailable: "+selector);
    }
    private static void SavePreview(Window window, string variable)
    {
        var output = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(output)) return;
        var bitmap = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(output);
        encoder.Save(stream);
    }
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
}
