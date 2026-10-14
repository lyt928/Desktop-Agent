using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopAgent.Features.News;

public sealed record NewsState
{
    public NewsPreferences Preferences { get; init; } = new();
    public Dictionary<string, NewsBatch> Batches { get; init; } = new();
    public string QuotaDay { get; init; } = "";
    public int Requests { get; init; }
    public DateTimeOffset RetryAfter { get; init; }
}

public sealed class NewsStore(string path)
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "news.json");
    public string? Error { get; private set; }
    public Task<FileStream?> AcquireAsync() => Task.Run(() =>
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Error = "다른 실행본이 뉴스를 사용 중이거나 저장 위치에 접근할 수 없습니다."; return null; }
    });
    public Task<NewsState> LoadAsync() => Task.Run(() =>
    {
        try
        {
            if (!File.Exists(path)) return new NewsState();
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new JsonException();
            var state = JsonSerializer.Deserialize<NewsState>(File.ReadAllText(path)) ?? throw new JsonException();
            if (state.Preferences is null || !state.Preferences.IsValid || state.Batches is null || state.Requests < 0 || state.Requests > 100)
                throw new JsonException();
            if (state.Batches.Count > 9 || state.Batches.Any(pair => pair.Value is null || pair.Value.Articles is null || pair.Value.Articles.Length > 10
                || pair.Value.Articles.Any(a => a is null || string.IsNullOrWhiteSpace(a.Title) || !NewsArticles.SafeUrl(a.Url)
                    || a.Categories is null || a.Categories.Length == 0))) throw new JsonException();
            return state;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Do not reset a damaged request ledger and accidentally spend another daily allowance.
            Error = "뉴스 저장 파일을 읽지 못했습니다. 오늘 자동 요청을 중지합니다.";
            return new NewsState { QuotaDay = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd"), Requests = 100 };
        }
    });
    public Task<bool> SaveAsync(NewsState state) => Task.Run(async () =>
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(state)).ConfigureAwait(false);
            File.Move(temp, path, true); Error = null; return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Error = "뉴스 설정·캐시를 저장하지 못했습니다. 저장 위치를 확인하세요."; return false; }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    });
}
