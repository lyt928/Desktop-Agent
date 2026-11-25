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
using DesktopAgent.Features.Campus;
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
    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(12) };
    private string stage = "창 표시";
    private readonly PcStatusMonitor pc = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Weather.WeatherService? weather;
    private readonly Action? openWeather;
    private readonly News.NewsService? news;
    private readonly Action? openNews, openNewsSettings;
    private readonly Timer.PomodoroSession? timer;
    private readonly Action? openTimer;
    private string? lastTimer = "";

    public DashboardWindow(IWorkItemProvider workItems, DashboardSettings settings, Window? anchor = null,
        Weather.WeatherService? weather = null, Action? openWeather = null, string? profile = null,
        News.NewsService? news = null, Action? openNews = null, Timer.PomodoroSession? timer = null, Action? openTimer = null,
        Action? openNewsSettings = null)
    {
        this.workItems = workItems; this.settings = settings; this.anchor = anchor;
        this.weather = weather; this.openWeather = openWeather; this.news = news; this.openNews = openNews; this.openNewsSettings = openNewsSettings;
        this.timer = timer; this.openTimer = openTimer;
        this.profile = profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "MenuWebView");
        Title = "한눈에 보기";
        Width = Math.Min(720, SystemParameters.WorkArea.Width); Height = Math.Min(600, SystemParameters.WorkArea.Height - 52);
        MinWidth = Math.Min(360, Width); MinHeight = Math.Min(360, Height);
        ResizeMode = ResizeMode.CanResize;
        ShowPinButton = true; // 7-6b: title bar pin (frame otherwise as before)
        WindowStartupLocation = anchor is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        Content = web;
        Loaded += async (_, _) => { PlaceBesideAnchor(); await InitializeAsync(); };
        Activated += async (_, _) => await PublishAsync();
        refreshTimer.Tick += async (_, _) => await PublishAsync();
        if (weather is not null) weather.Changed += OnWeatherChanged;
        if (news is not null) news.Changed += OnNewsChanged;
        if (timer is not null) { timer.Engine.Updated += PostTimer; timer.Countdown.Updated += PostTimer; }
        pc.Sampled += sample => Post(new { type = "pc", sample });
        PendingCandidates.Changed += OnCandidatesChanged;
        Closed += (_, _) => { closed = true; refreshTimer.Stop(); watchdog.Stop(); pc.Stop(); PendingCandidates.Changed -= OnCandidatesChanged; if (weather is not null) weather.Changed -= OnWeatherChanged; if (news is not null) news.Changed -= OnNewsChanged;
            if (timer is not null) { timer.Engine.Updated -= PostTimer; timer.Countdown.Updated -= PostTimer; }
            web.Dispose(); };
    }

    private async void OnWeatherChanged() => await PublishAsync();
    private void OnNewsChanged() => _ = Dispatcher.InvokeAsync(async () => await PublishAsync());
    private void OnCandidatesChanged() => _ = Dispatcher.InvokeAsync(async () => await PublishAsync());

    /// <summary>The service's own path: reuses the cached issue when current, otherwise fetches within its daily quota.</summary>
    private void RefreshWeather() { if (weather is not null) _ = weather.RefreshAsync(); }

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
        // A page that never reports back must not leave an empty frame: say which step stalled.
        watchdog.Tick += (_, _) => { watchdog.Stop(); if (stage != "표시 완료") Fail($"멈춘 단계: {stage}"); };
        watchdog.Start();
        try
        {
            stage = "WebView 초기화";
            var core = await LocalWebSurface.InitializeAsync(web, profile, TimeSpan.FromSeconds(15), () => closed);
            if (core is null) return;
            LocalWebSurface.Configure(core, Host, Trusted, disableZoom: false);
            core.ProcessFailed += (_, e) => { Common.Services.LocalDiagnostics.Record(Common.Services.FailureArea.DashboardProcess); Fail($"WebView 프로세스 오류: {e.ProcessFailedKind}"); };
            core.WebMessageReceived += async (_, e) => { if (!closed && Trusted(e.Source)) await ReceiveAsync(e.WebMessageAsJson); };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) Fail($"페이지 불러오기 실패: {e.WebErrorStatus}");
                else if (stage == "페이지 이동") stage = "페이지 로드됨, 준비 신호 없음";
            };
            Appearance.WebTheme.Connect(this, core, Trusted);
            stage = "페이지 이동";
            core.Navigate($"https://{Host}/dashboard.html");
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Common.Services.LocalDiagnostics.Record(Common.Services.FailureArea.DashboardInitialize, e); Fail($"{stage} 중 {e.GetType().Name}"); }
    }

    private void Fail(string detail)
    {
        if (closed) return;
        refreshTimer.Stop(); watchdog.Stop();
        Content = new System.Windows.Controls.TextBlock { Text = $"한눈에 보기 화면 열기 실패 · 창을 닫고 다시 열기\n({detail})",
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
                case "ready": stage = "준비 신호 받음, 첫 화면 그리기 전"; pageReady = true; refreshTimer.Start(); await PublishAsync(); lastTimer = ""; PostTimer(); RefreshWeather(); break;
                case "prepared": stage = "표시 완료"; watchdog.Stop(); break;
                case "page-error": stage = $"화면 스크립트 오류: {Text("message")}"; break;
                case "refresh": await PublishAsync(); RefreshWeather(); break;
                case "open-weather": openWeather?.Invoke(); break;
                case "open-news": openNews?.Invoke(); break;
                case "open-news-settings": openNewsSettings?.Invoke(); break;
                case "open-timer": openTimer?.Invoke(); break;
                case "pc-detail":
                    pc.DetailOpen = root.TryGetProperty("open", out var open) && open.ValueKind == JsonValueKind.True;
                    UpdatePcMonitor();
                    break;
                case "pending-confirm":
                case "pending-ignore":
                    if (Text("batch") is string batch)
                    {
                        var items = (await PendingCandidates.ListAsync()).Where(c => c.Batch == batch).ToList();
                        if (items.Count > 0 && type.GetString() == "pending-confirm")
                        {
                            var page = items[0].Page is int p ? $" {p}쪽" : "";
                            Planner.PlannerWindow.OpenNoticeDrafts(PendingCandidates.ToDrafts(items),
                                $"출처: {items[0].Source}{page}\n원문 보관 안 함 · 내용이 더 필요하면 파일을 오리에게 다시 넣기");
                        }
                        // Confirming hands the items to the card screen, ignoring drops them: either way they leave the list.
                        await PendingCandidates.RemoveBatchAsync(batch);
                    }
                    break;
                case "open-taskmgr":
                    Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
                    break;
                case "complete-todo":
                case "reopen-todo":
                    bool done = type.GetString() == "complete-todo";
                    if (!Guid.TryParse(Text("id"), out var todoId) || !await SetTodoCompletedAsync(todoId, done))
                        Post(new { type = "notice", message = "할 일 저장 실패 · 계획 창에서 확인" });
                    else if (done) Post(new { type = "todo-done", id = todoId.ToString("D") });
                    await PublishAsync();
                    break;
                case "close": _ = Dispatcher.BeginInvoke(new Action(Close)); break;
                case "hide":
                case "show":
                    if (Text("tile") is string tile && !await settings.SetTileVisibleAsync(tile, type.GetString() == "show"))
                        Post(new { type = "notice", message = "설정 저장 실패" });
                    await PublishAsync();
                    break;
                case "layout":
                    string[] Ids(string name) => root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                        ? list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToArray() : Array.Empty<string>();
                    if (!await settings.SaveLayoutAsync(Ids("order"), Ids("hidden")))
                        Post(new { type = "notice", message = "편집 저장 실패" });
                    await PublishAsync();
                    break;
                case "reset-layout":
                    if (!await settings.ResetLayoutAsync()) Post(new { type = "notice", message = "기본값 되돌리기 실패" });
                    await PublishAsync();
                    break;
                case "add-shortcut":
                    string? error = await settings.AddShortcutAsync(Text("name"), Text("url"));
                    Post(new { type = "shortcut-result", ok = error is null, message = error });
                    await PublishAsync();
                    break;
                case "remove-shortcut":
                    if (Text("id") is string removeId && !await settings.RemoveShortcutAsync(removeId))
                        Post(new { type = "notice", message = "바로가기 삭제 실패" });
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
        { Post(new { type = "notice", message = "요청 처리 실패" }); }
    }

    /// <summary>
    /// Goes through the to-do window's store so its view state (completed flag, earlier active status) stays consistent
    /// and undo restores exactly what was there.
    /// </summary>
    private static async Task<bool> SetTodoCompletedAsync(Guid id, bool completed)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var store = Features.Todos.TodoView.CreateStore();
                var baseline = await store.LoadAsync();
                var edited = baseline.Items.Select(i => JsonSerializer.Deserialize<Todos.TodoItem>(JsonSerializer.Serialize(i))!).ToList();
                var target = edited.FirstOrDefault(i => i.Id == id);
                if (target is null || target.Deleted || target.Archived) return false;
                if (target.Completed == completed) return true;
                target.Completed = completed;
                await store.SaveAsync(baseline, edited);
                if (completed) Character.DuckReactions.Send(Character.DuckReaction.Success);
                return true;
            }
            catch (IOException) when (attempt == 0) { } // another window saved in between: reload once
            catch (Exception e) when (e is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { return false; }
        }
        return false;
    }

    /// <summary>Measures only while this window is open and the PC tile (or its detail view) is showing.</summary>
    private void UpdatePcMonitor()
    {
        if (closed || !pageReady) return;
        if (pc.DetailOpen || !settings.HiddenTiles.Contains("pc")) pc.Start(); else pc.Stop();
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
                var now = DateTimeOffset.Now;
                var weatherTile = DashboardWeather.Build(weather, now);
                RainStart? rain = weatherTile.State == "fresh" && weather?.Batch is { } batch ? DashboardWeather.FindRainStart(batch, now).Start : null;
                var snapshot = await DashboardData.BuildAsync(workItems, now, rain);
                Post(new
                {
                    type = "model",
                    updated = DateTimeOffset.Now.ToString("o"),
                    hidden = settings.HiddenTiles.ToArray(),
                    order = settings.Order,
                    shortcuts = settings.Shortcuts,
                    maxShortcuts = DashboardSettings.MaxShortcuts,
                    settingsError = settings.LoadError,
                    weather = weatherTile,
                    pending = await PendingCandidates.ListAsync(),
                    news = await BuildNewsAsync(),
                    snapshot
                });
            } while (publishAgain && !closed);
            UpdatePcMonitor();
        }
        finally { publishing = false; }
    }

    /// <summary>
    /// The engines raise Updated about ten times a second while running; the page gets a message only when the shown
    /// second, phase, round or pause state changes, and counts nothing itself. Null means no timer is running.
    /// </summary>
    private void PostTimer()
    {
        if (closed || !pageReady || timer is null) return;
        object? state = null;
        if (timer.Engine.IsActive)
        {
            var e = timer.Engine;
            // total: length of the current phase, for the tile's progress bar (7-6b).
            int minutes = e.Phase switch { Timer.PomodoroPhase.Focus => e.Options.FocusMinutes, Timer.PomodoroPhase.Break => e.Options.BreakMinutes, _ => e.Options.LongBreakMinutes };
            state = new { kind = "pomodoro", phase = e.Phase.ToString().ToLowerInvariant(), round = e.FocusNumber, rounds = e.TotalFocusCount,
                seconds = (long)Math.Ceiling(e.RemainingMilliseconds / 1000d), total = minutes * 60L, paused = e.State == Timer.PomodoroState.Paused };
        }
        else if (timer.Countdown.IsActive)
        {
            var c = timer.Countdown;
            state = new { kind = "countdown", seconds = (long)Math.Ceiling(c.RemainingMilliseconds / 1000d), total = (long)c.DurationSeconds, paused = c.State == Timer.CountdownState.Paused };
        }
        string key = JsonSerializer.Serialize(state, Json);
        if (key == lastTimer) return;
        lastTimer = key;
        Post(new { type = "timer", timer = state });
    }

    /// <summary>
    /// Up to three of the articles NewsService already saved. Never refreshes: opening the newspaper window does that.
    /// States: articles | no-key (nothing saved, no key) | empty (key present, nothing saved) | unavailable.
    /// </summary>
    private async Task<object?> BuildNewsAsync()
    {
        if (settings.HiddenTiles.Contains("news")) return null;
        if (news is null) return new { state = "unavailable" };
        var articles = news.Articles.Take(3).Select(a => new { title = a.Title, source = a.Source, publishedAt = a.PublishedAt }).ToArray();
        if (articles.Length > 0) return new { state = "articles", articles, stale = news.Stale, collectedAt = news.LastUpdated };
        return new { state = await news.HasKeyAsync() ? "empty" : "no-key", message = news.Message };
    }

    private void Post(object model)
    {
        try { if (!closed && web.CoreWebView2 is not null) web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(model, Json)); }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
