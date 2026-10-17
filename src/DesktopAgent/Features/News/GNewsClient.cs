using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.News;

public sealed class NewsException(string message, bool quota = false, bool halt = false) : Exception(message)
{
    public bool Quota { get; } = quota;
    public bool Halt { get; } = quota || halt;
}

public static class NewsApiSettings
{
    public const string Variable = "DESKTOP_AGENT_GNEWS_API_KEY";
    public static string LocalPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "news-api.local.json");
    public static Task<string?> ReadAsync() => Task.Run(() => Read(LocalPath, Environment.GetEnvironmentVariable(Variable)));
    public static string? Read(string path, string? environmentKey)
    {
        if (!string.IsNullOrWhiteSpace(environmentKey)) return environmentKey.Trim();
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("ApiKey", out var key) && key.ValueKind == JsonValueKind.String)
                return string.IsNullOrWhiteSpace(key.GetString()) ? null : key.GetString()!.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return null;
    }
}

public sealed class GNewsClient : IDisposable
{
    private readonly HttpClient http;
    private readonly SemaphoreSlim requests = new(1);
    private readonly TimeSpan interval;
    private long lastRequest;
    public GNewsClient(HttpMessageHandler? handler = null) : this(handler, TimeSpan.FromMilliseconds(1100)) { }
    internal GNewsClient(HttpMessageHandler? handler, TimeSpan interval)
    {
        this.interval = interval;
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false });
        http.Timeout = TimeSpan.FromSeconds(15);
        http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
    }
    public async Task<NewsBatch> FetchAsync(string key, NewsPreferences preferences, string category, DateTimeOffset now, CancellationToken token)
    {
        if (!preferences.IsValid || !Array.Exists(NewsOptions.Categories, x => x.Code == category)) throw new NewsException("뉴스 설정을 확인하세요.");
        await requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (lastRequest != 0)
            {
                var remaining = interval - Stopwatch.GetElapsedTime(lastRequest);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token).ConfigureAwait(false);
            }
            var url = "https://gnews.io/api/v4/top-headlines?category=" + category + "&country=" + preferences.Country
                + "&lang=" + preferences.Language + "&max=10&nullable=image,description,content&truncate=content";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!request.Headers.TryAddWithoutValidation("X-Api-Key", key) || key.Contains('\r') || key.Contains('\n')) throw new NewsException("GNews API 키 형식을 확인하세요.");
            lastRequest = Stopwatch.GetTimestamp();
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.BadRequest) throw new NewsException("GNews API 키 또는 조회 설정을 확인하세요.", halt: true);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new NewsException("GNews API 키를 확인하세요.", halt: true);
            if (response.StatusCode == HttpStatusCode.Forbidden) throw new NewsException("GNews 이용 권한 또는 일일 한도를 확인하세요. 다음 UTC 날짜에 다시 시도합니다.", true);
            if ((int)response.StatusCode == 429) throw new NewsException("요청이 많습니다. 잠시 후 다시 시도하세요.", halt: true);
            if (!response.IsSuccessStatusCode) throw new NewsException("뉴스 서버에 연결하지 못했습니다. 이전 결과가 있으면 표시합니다.");
            return Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), category, now);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new NewsException("뉴스 요청 시간이 초과되었습니다."); }
        catch (HttpRequestException) { throw new NewsException("네트워크 연결을 확인하세요. 이전 결과가 있으면 표시합니다."); }
        catch (JsonException) { throw new NewsException("뉴스 응답 형식을 확인할 수 없습니다."); }
        finally { requests.Release(); }
    }
    public static NewsBatch Parse(string json, string category, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("articles", out var articles) || articles.ValueKind != JsonValueKind.Array)
            throw new NewsException("뉴스 응답 형식을 확인할 수 없습니다.");
        static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var result = new List<NewsArticle>();
        foreach (var item in articles.EnumerateArray())
        {
            if (result.Count == 10) break;
            var title = Text(item, "title"); var url = Text(item, "url");
            if (string.IsNullOrWhiteSpace(title) || title.Length > 2000 || !NewsArticles.SafeUrl(url)
                || !DateTimeOffset.TryParse(Text(item, "publishedAt"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var published)) continue;
            var image = Text(item, "image");
            var source = item.TryGetProperty("source", out var s) ? Text(s, "name") : null;
            result.Add(new(NewsArticles.Id(url!), title.Trim(), NewsArticles.SafeUrl(image) ? image : null,
                url!, string.IsNullOrWhiteSpace(source) ? "출처 미제공" : source, published, [category], now));
        }
        return new(now, result.ToArray());
    }
    public void Dispose() => http.Dispose();
}
