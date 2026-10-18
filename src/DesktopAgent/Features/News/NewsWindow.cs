using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DesktopAgent.Features.News;

public sealed class NewsWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly NewsService service;
    private readonly WebView2CompositionControl web = new();
    private readonly string profile;
    private readonly Action<string> openArticle;
    private readonly TaskCompletionSource ready = new();
    private bool closed, pageReady;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    public Task Ready => ready.Task;
    public NewsWindow(NewsService service, string? profile = null, Action<string>? openArticle = null)
    {
        this.service = service;
        this.profile = profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "MenuWebView");
        this.openArticle = openArticle ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
        Title = "데일리 신문"; Width = Math.Min(760, SystemParameters.WorkArea.Width); Height = Math.Min(680, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(380, Width); MinHeight = Math.Min(420, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Transparent;
        web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        Content = web;
        Loaded += async (_, _) => await InitializeAsync();
        service.Changed += Publish;
        Closed += (_, _) => { closed = true; service.Changed -= Publish; ready.TrySetCanceled(); web.Dispose(); };
    }
    private static bool Trusted(string source) => Uri.TryCreate(source, UriKind.Absolute, out var u)
        && u.Scheme == "https" && u.Host == "menu.local" && u.IsDefaultPort && u.AbsolutePath == "/news.html";
    private async Task InitializeAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, profile).WaitAsync(TimeSpan.FromSeconds(15));
            if (closed) return;
            await web.EnsureCoreWebView2Async(env).WaitAsync(TimeSpan.FromSeconds(15));
            if (closed) return;
            var core = web.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false; core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) => { if (!Trusted(e.Uri)) e.Cancel = true; };
            core.ProcessFailed += (_, _) => Fail();
            core.SetVirtualHostNameToFolderMapping("menu.local", Path.Combine(AppContext.BaseDirectory, "WebUI"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += async (_, e) => { if (!closed && Trusted(e.Source)) await ReceiveAsync(e.WebMessageAsJson); };
            Appearance.WebTheme.Connect(this,core,Trusted);
            core.Navigate("https://menu.local/news.html");
            await Ready.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!closed) Fail(); }
    }
    private void Fail()
    {
        if (closed) return;
        Content = new System.Windows.Controls.TextBlock { Text = "뉴스 화면을 열지 못했습니다. 창을 닫고 다시 열어 주세요.",
            Foreground = DesktopAgent.Appearance.AppTheme.Brush("ink"), Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
        ready.TrySetException(new InvalidOperationException("뉴스 화면 초기화 실패"));
    }
    private async Task ReceiveAsync(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "ready": pageReady = true; Publish(); ready.TrySetResult(); break;
                case "refresh": await service.RefreshAsync(); break;
                case "save":
                    var preferences = root.GetProperty("preferences").Deserialize<NewsPreferences>(Json);
                    bool saved = preferences is not null && await service.SavePreferencesAsync(preferences);
                    Post(new { type = "saved", ok = saved });
                    if (saved) await service.RefreshAsync();
                    break;
                case "open":
                    string? id = root.GetProperty("id").GetString();
                    var article = service.Articles.FirstOrDefault(a => a.Id == id);
                    if (article is not null && NewsArticles.SafeUrl(article.Url)) openArticle(article.Url);
                    break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { Post(new { type = "error", message = "요청을 처리하지 못했습니다. 설정이나 기본 브라우저를 확인하세요." }); }
    }
    private void Publish()
    {
        if (closed || !pageReady) return;
        Post(new { type = "model", preferences = service.Preferences, articles = service.Articles,
            busy = service.Busy, message = service.Message, stale = service.Stale, updated = service.LastUpdated,
            categories = NewsOptions.Categories, countries = NewsOptions.Countries, languages = NewsOptions.Languages });
    }
    private void Post(object model)
    { if (!closed && web.CoreWebView2 is not null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(model, Json)); }
    public Task<string> EvaluateScriptAsync(string script) => web.CoreWebView2.ExecuteScriptAsync(script);
    public Task CaptureAsync(Stream output) => web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
}
