using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Platform;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;

namespace DesktopAgent.Features.Dashboard;

/// <summary>Glance board. Reads only stored local data; external values reach the page as text, never markup.</summary>
public sealed class DashboardWindow : Appearance.ProductWindow
{
    private const string Host = "menu.local";
    private readonly IWorkItemProvider workItems;
    private readonly DashboardSettings settings;
    private readonly Window? anchor;
    private readonly WebView2CompositionControl web = new();
    private readonly string profile;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool closed, pageReady, publishing, publishAgain;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public DashboardWindow(IWorkItemProvider workItems, DashboardSettings settings, Window? anchor = null, string? profile = null)
    {
        this.workItems = workItems; this.settings = settings; this.anchor = anchor;
        this.profile = profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "MenuWebView");
        Title = "한눈에 보기";
        Width = Math.Min(720, SystemParameters.WorkArea.Width); Height = Math.Min(540, SystemParameters.WorkArea.Height - 52);
        MinWidth = Math.Min(360, Width); MinHeight = Math.Min(360, Height);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = anchor is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        Content = web;
        Loaded += async (_, _) => { PlaceBesideAnchor(); await InitializeAsync(); };
        Activated += async (_, _) => await PublishAsync();
        refreshTimer.Tick += async (_, _) => await PublishAsync();
        Closed += (_, _) => { closed = true; refreshTimer.Stop(); web.Dispose(); };
    }

    public void Open()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show(); Activate();
    }

    /// <summary>Uses the menu's free-space search so the board sits next to the duck without covering it.</summary>
    private void PlaceBesideAnchor()
    {
        if (anchor is null || !anchor.IsVisible) return;
        try
        {
            var duckHandle = new WindowInteropHelper(anchor).Handle;
            var handle = new WindowInteropHelper(this).Handle;
            if (duckHandle == IntPtr.Zero || handle == IntPtr.Zero) return;
            var duck = NativeWindow.Bounds(duckHandle);
            var own = NativeWindow.Bounds(handle);
            var work = Forms.Screen.FromHandle(duckHandle).WorkingArea;
            int gap = (int)Math.Round(12 * VisualTreeHelper.GetDpi(this).DpiScaleX);
            var center = new System.Drawing.Point(duck.Left + duck.Width / 2, duck.Top + duck.Height / 2);
            var place = MenuPlacement.Calculate(work, duck, center, own.Width, own.Height, gap);
            NativeWindow.PlaceMenu(handle, place.X, place.Y, work);
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static bool Trusted(string source) => LocalWebSurface.IsTrusted(source, Host, "/dashboard.html");

    private async Task InitializeAsync()
    {
        try
        {
            var core = await LocalWebSurface.InitializeAsync(web, profile, TimeSpan.FromSeconds(15), () => closed);
            if (core is null) return;
            LocalWebSurface.Configure(core, Host, Trusted, disableZoom: false);
            core.ProcessFailed += (_, _) => { Common.Services.LocalDiagnostics.Record(Common.Services.FailureArea.DashboardProcess); Fail(); };
            core.WebMessageReceived += async (_, e) => { if (!closed && Trusted(e.Source)) await ReceiveAsync(e.WebMessageAsJson); };
            Appearance.WebTheme.Connect(this, core, Trusted);
            core.Navigate($"https://{Host}/dashboard.html");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Common.Services.LocalDiagnostics.Record(Common.Services.FailureArea.DashboardInitialize, e); Fail(); }
    }

    private void Fail()
    {
        if (closed) return;
        refreshTimer.Stop();
        Content = new System.Windows.Controls.TextBlock { Text = "대시보드 화면을 열지 못했습니다. 창을 닫고 다시 열어 주세요.",
            Foreground = Appearance.AppTheme.Brush("ink"), Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
    }

    private async Task ReceiveAsync(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) return;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            switch (type.GetString())
            {
                case "ready": pageReady = true; refreshTimer.Start(); await PublishAsync(); break;
                case "refresh": await PublishAsync(); break;
                case "close": _ = Dispatcher.BeginInvoke(new Action(Close)); break;
                case "hide":
                case "show":
                    if (Text("tile") is string tile && !await settings.SetTileVisibleAsync(tile, type.GetString() == "show"))
                        Post(new { type = "notice", message = "설정을 저장하지 못했습니다." });
                    await PublishAsync();
                    break;
                case "add-shortcut":
                    string? error = await settings.AddShortcutAsync(Text("name"), Text("url"));
                    Post(new { type = "shortcut-result", ok = error is null, message = error });
                    await PublishAsync();
                    break;
                case "remove-shortcut":
                    if (Text("id") is string removeId && !await settings.RemoveShortcutAsync(removeId))
                        Post(new { type = "notice", message = "바로가기를 지우지 못했습니다." });
                    await PublishAsync();
                    break;
                case "open-shortcut":
                    // The page only names a stored id; the address always comes from the settings file.
                    var shortcut = settings.Shortcuts.FirstOrDefault(s => s.Id == Text("id"));
                    if (shortcut is not null && DashboardSettings.TryNormalize(shortcut.Name, shortcut.Url, out _, out var url) is null)
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { Post(new { type = "notice", message = "요청을 처리하지 못했습니다." }); }
    }

    private async Task PublishAsync()
    {
        if (closed || !pageReady) return;
        // A request arriving mid-build (e.g. several tiles restored at once) triggers one more pass.
        if (publishing) { publishAgain = true; return; }
        publishing = true;
        try
        {
            do
            {
                publishAgain = false;
                var snapshot = await DashboardData.BuildAsync(workItems, DateTimeOffset.Now);
                Post(new
                {
                    type = "model",
                    updated = DateTimeOffset.Now.ToString("o"),
                    hidden = settings.HiddenTiles.ToArray(),
                    shortcuts = settings.Shortcuts,
                    maxShortcuts = DashboardSettings.MaxShortcuts,
                    settingsError = settings.LoadError,
                    snapshot
                });
            } while (publishAgain && !closed);
        }
        finally { publishing = false; }
    }

    private void Post(object model)
    {
        try { if (!closed && web.CoreWebView2 is not null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(model, Json)); }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
