using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Features.News;

internal static class NewsTests
{
    private static void Check(bool condition, string name)
    { if (!condition) throw new InvalidOperationException("News: " + name); Console.WriteLine("PASS news: " + name); }
    private sealed class Handler : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public bool NetworkError, Timeout, Block;
        public TaskCompletionSource Entered = new(), Release = new();
        public string? CategoryFailure;
        public string? JsonOverride;
        public Uri? LastUri;
        public bool HeaderKey;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; LastUri = request.RequestUri; HeaderKey = request.Headers.Contains("X-Api-Key"); Entered.TrySetResult();
            if (Block) await Release.Task.WaitAsync(token);
            if (NetworkError) throw new HttpRequestException("secret must not escape");
            if (Timeout) throw new TaskCanceledException("secret must not escape");
            string category = request.RequestUri!.Query.Split('&').First(x => x.Contains("category=")).Split('=')[1];
            return new(CategoryFailure == category ? HttpStatusCode.ServiceUnavailable : Status)
                { Content = new StringContent(JsonOverride ?? Payload(category)) };
        }
    }
    private static string Payload(string category) => JsonSerializer.Serialize(new { articles = Enumerable.Range(0, 10).Select(i => new {
        title = $"{category} 분야 독립 기사 {i} 제목", url = $"https://example.org/{category}/{i}", image = (string?)null,
        source = new { name = "시험 언론사" }, publishedAt = "2026-10-10T02:00:00Z" }) });
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-NewsTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var now = new DateTimeOffset(2026, 10, 12, 1, 0, 0, TimeSpan.Zero);
        Check(NewsOptions.Categories.Length == 9 && NewsOptions.Languages.Length == 41 && NewsOptions.Countries.Length == 71, "official category/language/country lists");
        Check(new NewsPreferences().IsValid && !new NewsPreferences { Categories = [] }.IsValid, "default and minimum category validation");
        Check(!new NewsPreferences { Country = "xx" }.IsValid && !new NewsPreferences { RefreshMode = "bad" }.IsValid, "unsupported settings rejected");
        Check(!NewsArticles.SafeUrl("file:///C:/test") && !NewsArticles.SafeUrl("javascript:alert(1)") && !NewsArticles.SafeUrl("https://localhost/x")
            && !NewsArticles.SafeUrl("https://127.0.0.1/x") && !NewsArticles.SafeUrl("https://user:pass@example.org"), "unsafe URL schemes and local addresses rejected");
        Check(NewsArticles.Id("https://example.org/a?utm_source=x#part") == NewsArticles.Id("https://example.org/a"), "tracking and fragment URL deduplication");
        Check(NewsArticles.Similar("새로운 과학 소식!", "새로운   과학 소식"), "normalized titles deduplicated");
        Check(!NewsArticles.Similar("올해 새로운 기술 연구 결과 발표 100건 달성 소식", "올해 새로운 기술 연구 결과 발표 200건 달성 소식"), "different numeric facts preserved");
        var parsed = GNewsClient.Parse(Payload("science"), "science", now);
        Check(parsed.Articles.Length == 10 && parsed.Articles[0].Source == "시험 언론사" && parsed.Articles[0].Image is null, "response mapping and missing image");
        var withImage = GNewsClient.Parse(Payload("general").Replace("\"image\":null", "\"image\":\"https://images.example.org/photo.jpg\""), "general", now);
        Check(withImage.Articles[0].Image == "https://images.example.org/photo.jpg", "image URL mapped from API");
        Check(GNewsClient.Parse("{\"articles\":[null,{\"title\":\"bad\",\"url\":\"file:///x\"}]}", "general", now).Articles.Length == 0, "malformed individual articles skipped");
        var dup = parsed.Articles[0] with { Categories = ["technology"] };
        var merged = NewsArticles.Merge([parsed, new(now, [dup])]);
        Check(merged.Length == 10 && merged[0].Categories.Length == 2, "cross-category dedup retains memberships");
        Check(NewsApiSettings.Read(Path.Combine(root, "missing.json"), " env-key ") == "env-key", "environment key priority");
        await File.WriteAllTextAsync(Path.Combine(root, "key.json"), "{broken}");
        Check(NewsApiSettings.Read(Path.Combine(root, "key.json"), null) is null, "malformed key file handled without exposing content");
        await File.WriteAllTextAsync(Path.Combine(root, "key.json"), "{\"ApiKey\":\"local-key\"}");
        Check(NewsApiSettings.Read(Path.Combine(root, "key.json"), null) == "local-key", "local key read");

        var handler = new Handler(); var store = new NewsStore(Path.Combine(root, "news.json")); int notifications = 0;
        await using (var service = new NewsService(store, new GNewsClient(handler, TimeSpan.Zero), () => Task.FromResult<string?>("test-key"), () => now, _ => notifications++))
        {
            await service.RefreshAsync();
            Check(handler.Calls == 3 && service.Articles.Length == 30 && service.RequestsToday == 3, "three selected categories collected with persisted budget");
            Check(service.Articles.Take(6).Select(a => a.Categories[0]).Distinct().Count() == 3, "balanced first six");
            Check(notifications == 1 && !service.Stale, "one notification only after successful collection");
            Check(handler.LastUri!.AbsolutePath == "/api/v4/top-headlines" && handler.LastUri.Query.Contains("country=kr") && handler.LastUri.Query.Contains("lang=ko"), "real request path and locale");
            Check(handler.HeaderKey && !handler.LastUri.Query.Contains("key"), "API key only in header not URL");
            var competing = new Handler();
            await using (var second = new NewsService(new NewsStore(Path.Combine(root, "news.json")), new GNewsClient(competing, TimeSpan.Zero), () => Task.FromResult<string?>("test")))
            { await second.RefreshAsync(); Check(competing.Calls == 0 && second.Message.Contains("다른 실행본"), "exclusive ledger prevents multiple app instances spending twice"); }
            await service.RefreshAsync(); await service.TickAsync();
            Check(handler.Calls == 3 && notifications == 1, "valid cache and startup mode avoid extra requests");
            var persisted = await store.LoadAsync();
            Check(persisted.Batches.Count == 3 && persisted.Requests == 3, "cache and ledger restored from disk");
            now = now.AddHours(6); handler.CategoryFailure = "technology";
            await service.RefreshAsync();
            Check(service.Articles.Length == 30 && service.Stale && service.Message.Contains("일부"), "partial failure retains previous category and shows stale state");
            int calls = handler.Calls; await service.RefreshAsync();
            Check(handler.Calls == calls, "failure backoff prevents request storm");
            now = now.AddMinutes(16); handler.CategoryFailure = null; await service.RefreshAsync();
            Check(handler.Calls == calls + 1 && !service.Stale && notifications == 1, "retry only failed category and avoid repeated news notification");
            Check(!await service.SavePreferencesAsync(new() { Categories = [] }), "invalid settings cannot be saved");
            Check(await service.SavePreferencesAsync(service.Preferences with { Thumbnails = false, Notifications = false, RefreshMode = "daily" }), "display and daily preferences saved");
            now = now.AddHours(17); calls = handler.Calls; await service.TickAsync();
            Check(handler.Calls == calls, "daily schedule waits twenty-four hours per category");
            now = now.AddHours(8); await service.TickAsync();
            Check(handler.Calls == calls + 3 && notifications == 1, "daily catchup and notifications off");
            Check(await service.SavePreferencesAsync(service.Preferences with { Country = "us", Language = "en", Categories = ["general"] }), "locale settings saved");
            Check(service.Articles.Length == 0, "old locale results never mislabeled as new locale");
            await service.RefreshAsync();
            Check(service.Articles.Length == 10 && handler.LastUri!.Query.Contains("country=us"), "new locale collected");
            await UiAsync(service, root);
        }
        var restored = await store.LoadAsync();
        Check(restored.Preferences.Country == "us" && restored.Preferences.Thumbnails && restored.Preferences.RefreshMode == "daily", "settings survive service shutdown");
        var restarted = new Handler();
        await using (var service = new NewsService(store, new GNewsClient(restarted, TimeSpan.Zero), () => Task.FromResult<string?>("test"), () => now))
        { await service.RefreshAsync(); Check(restarted.Calls == 0 && service.Articles.Length == 10, "restart uses valid persisted cache without a request"); }
        using (var throttled = new GNewsClient(new Handler()))
        {
            await throttled.FetchAsync("test", new(), "general", now, default);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await throttled.FetchAsync("test", new(), "science", now, default);
            Check(watch.ElapsedMilliseconds >= 950, "free plan requests spaced at least one second");
        }
        var noKey = new Handler();
        await using (var service = new NewsService(new NewsStore(Path.Combine(root, "no-key.json")), new GNewsClient(noKey, TimeSpan.Zero), () => Task.FromResult<string?>(null)))
        { await service.RefreshAsync(); Check(noKey.Calls == 0 && service.Message.Contains("키"), "missing key causes zero network requests"); }
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError })
        {
            var h = new Handler { Status = status };
            await using var service = new NewsService(new NewsStore(Path.Combine(root, status + ".json")), new GNewsClient(h, TimeSpan.Zero), () => Task.FromResult<string?>("secret"), () => now);
            await service.RefreshAsync();
            Check(!service.Message.Contains("secret") && service.Articles.Length == 0 && !service.Busy, "safe HTTP error " + (int)status);
            int calls = h.Calls; await service.RefreshAsync(); Check(h.Calls == calls, "HTTP error backoff " + (int)status);
        }
        foreach (var mode in new[] { "network", "timeout", "malformed", "empty" })
        {
            var h = new Handler { NetworkError = mode == "network", Timeout = mode == "timeout", JsonOverride = mode == "malformed" ? "{}" : mode == "empty" ? "{\"articles\":[]}" : null };
            await using var service = new NewsService(new NewsStore(Path.Combine(root, mode + ".json")), new GNewsClient(h, TimeSpan.Zero), () => Task.FromResult<string?>("secret"), () => now);
            await service.RefreshAsync();
            Check(service.Articles.Length == 0 && !service.Message.Contains("secret") && !service.Busy, "handled " + mode);
            if (mode == "empty") Check(!service.Stale && service.Message.Contains("없습니다"), "successful empty result distinguished from error");
        }
        var quotaStore = new NewsStore(Path.Combine(root, "quota.json"));
        await quotaStore.SaveAsync(new() { QuotaDay = now.UtcDateTime.ToString("yyyy-MM-dd"), Requests = 99 });
        var quota = new Handler();
        await using (var service = new NewsService(quotaStore, new GNewsClient(quota, TimeSpan.Zero), () => Task.FromResult<string?>("test"), () => now))
        {
            await service.RefreshAsync(); Check(quota.Calls == 1 && service.RequestsToday == 100, "daily budget stops at hundred requests");
            now = now.AddDays(1); await service.RefreshAsync(); Check(quota.Calls == 4 && service.RequestsToday == 3, "UTC date rolls daily ledger");
        }
        var blocked = new Handler { Block = true };
        var concurrent = new NewsService(new NewsStore(Path.Combine(root, "parallel.json")), new GNewsClient(blocked, TimeSpan.Zero), () => Task.FromResult<string?>("test"));
        var request = concurrent.RefreshAsync(); await blocked.Entered.Task;
        await concurrent.RefreshAsync(); Check(blocked.Calls == 1, "concurrent refresh coalesced");
        await concurrent.DisposeAsync(); await request; Check(!concurrent.Busy, "shutdown cancels in-flight request");
        await File.WriteAllTextAsync(Path.Combine(root, "broken.json"), "not json");
        var broken = new NewsStore(Path.Combine(root, "broken.json")); var recovered = await broken.LoadAsync();
        Check(recovered.Requests == 100 && broken.Error is not null, "corrupt ledger fails closed");
        Check(!await new NewsStore(root).SaveAsync(new()), "storage failure reported without success");
        Console.WriteLine("News isolated evidence: " + root);
    }
    private static async Task Until(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (!await condition()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("News UI timeout"); await Task.Delay(50); }
    }
    private static async Task UiAsync(NewsService service, string root)
    {
        string? opened = null;
        var window = new NewsWindow(service, Path.Combine(root, "web-profile"), url => opened = url);
        window.Show();
        try
        {
            await window.Ready.WaitAsync(TimeSpan.FromSeconds(35));
            await Until(async () => await window.EvaluateScriptAsync("document.body.dataset.ready") == "\"true\"");
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.article').length") == "6", "actual WebView initial six cards");
            await UiHardeningTests.NewsAsync(window);
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.thumbnail').length") == "0", "thumbnails off creates no image requests");
            await window.EvaluateScriptAsync("document.getElementById('more').click()");
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.article').length") == "10", "actual more shows ten cards");
            await window.EvaluateScriptAsync("document.querySelector('.article').click()");
            await Until(() => Task.FromResult(opened is not null));
            Check(opened == service.Articles[0].Url, "card dispatches exact verified URL to browser boundary");
            await window.EvaluateScriptAsync("window.chrome.webview.postMessage({type:'open',id:'file:///C:/bad'})");
            await Task.Delay(100); Check(opened == service.Articles[0].Url, "unrecognized article ID cannot open arbitrary URL");
            await window.EvaluateScriptAsync("document.getElementById('settings').click();document.querySelectorAll('#choices input').forEach(x=>x.checked=false);document.getElementById('save').click()");
            Check(await window.EvaluateScriptAsync("document.getElementById('form-error').textContent.includes('1개')") == "true", "UI minimum category validation");
            await window.EvaluateScriptAsync("document.querySelector('#choices input').checked=true;document.getElementById('thumbnails').checked=true;document.getElementById('save').click()");
            await Until(async () => await window.EvaluateScriptAsync("document.getElementById('preferences').hidden") == "true");
            Check(service.Preferences.Thumbnails, "UI save bridges preferences to store");
            Check(await window.EvaluateScriptAsync("document.querySelectorAll('.thumbnail').length") == "10", "placeholder dimensions retained when images absent");
            string fixture = Path.Combine(AppContext.BaseDirectory, "WebUI", "news-test-image.png");
            // A generated local image exercises browser image decoding without contacting any publisher.
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            var pixels = Enumerable.Repeat(new byte[] { 190, 130, 80, 255 }, 16 * 36).SelectMany(x => x).ToArray();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(16, 36, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, pixels, 16 * 4)));
            using (var stream = File.Create(fixture)) encoder.Save(stream);
            try
            {
                await window.EvaluateScriptAsync("model.articles[0].image='https://menu.local/news-test-image.png';model.articles[1].image='https://menu.local/missing-image.png';model.articles[2].title='<img src=x onerror=alert(1)> 긴 제목 '.repeat(18);renderCards()");
                await Until(async () => await window.EvaluateScriptAsync("document.querySelector('.thumbnail img').naturalWidth>0") == "true");
                Check(await window.EvaluateScriptAsync("document.querySelector('.thumbnail img').hidden") == "false", "image successfully decoded and shown");
                Check(await window.EvaluateScriptAsync("Math.abs(document.querySelector('.thumbnail').getBoundingClientRect().width/document.querySelector('.thumbnail').getBoundingClientRect().height-16/9)<.02") == "true", "portrait image still uses uniform sixteen-to-nine thumbnail");
                await Until(async () => await window.EvaluateScriptAsync("document.querySelectorAll('.thumbnail img')[1].complete") == "true");
                Check(await window.EvaluateScriptAsync("document.querySelectorAll('.thumbnail')[1].querySelector('span').hidden") == "false", "failed image retains placeholder");
                Check(await window.EvaluateScriptAsync("document.querySelectorAll('.article-title img').length===0 && document.documentElement.scrollWidth<=innerWidth") == "true", "untrusted long titles rendered as text without layout overflow");
                await window.EvaluateScriptAsync("model.articles[2].title='긴 제목이 포함된 과학 기사도 카드 안에서 세 줄로 표시됩니다. '.repeat(4);renderCards()");
                await Until(async () => await window.EvaluateScriptAsync("document.querySelector('.thumbnail img').naturalWidth>0") == "true");
            }
            finally { File.Delete(fixture); }
            using (var capture = File.Create(Path.Combine(root, "news-desktop.png"))) await window.CaptureAsync(capture);
            window.Width = 430; await Task.Delay(200);
            Check(await window.EvaluateScriptAsync("getComputedStyle(document.getElementById('cards')).gridTemplateColumns.split(' ').length") == "1", "narrow window single column");
            Check(await window.EvaluateScriptAsync("document.documentElement.scrollWidth<=innerWidth") == "true", "no horizontal overflow");
            using (var capture = File.Create(Path.Combine(root, "news-narrow.png"))) await window.CaptureAsync(capture);
            window.Width = 760; await window.EvaluateScriptAsync("document.getElementById('settings').click()");
            using (var capture = File.Create(Path.Combine(root, "news-settings.png"))) await window.CaptureAsync(capture);
            var pet = (DesktopAgent.CharacterWindow)System.Windows.Application.Current.MainWindow;
            var menu = new DesktopAgent.GlassMenuWindow(pet, () => { }, () => { }, new System.Drawing.Point(500, 500), "Automation", Path.Combine(root, "web-profile"));
            try
            {
                await menu.PrepareAsync(); Check(menu.Open(group: "Automation"), "existing menu opens alongside news");
                await Task.Delay(500);
                Check(await menu.EvaluateScriptAsync("getComputedStyle(document.documentElement).fontFamily") == await window.EvaluateScriptAsync("getComputedStyle(document.documentElement).fontFamily"), "news and existing menu share font stack");
                Check(await menu.EvaluateScriptAsync("getComputedStyle(document.documentElement).getPropertyValue('--ui-accent')") == await window.EvaluateScriptAsync("getComputedStyle(document.documentElement).getPropertyValue('--ui-accent')"), "news and menu share palette");
                using var capture = File.Create(Path.Combine(root, "existing-menu.png")); await menu.CaptureAsync(capture);
            }
            finally { menu.Close(); }
        }
        finally { window.Close(); }
    }
}
