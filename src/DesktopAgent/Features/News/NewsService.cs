using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.News;

// Owned by the WPF dispatcher; asynchronous disk/network work never blocks that dispatcher.
public sealed class NewsService : IAsyncDisposable
{
    private readonly NewsStore store;
    private readonly GNewsClient client;
    private readonly Func<Task<string?>> readKey;
    private readonly Func<DateTimeOffset> clock;
    private readonly Action<DesktopAgent.Common.Notifications.DuckNotice>? notify;
    private readonly SemaphoreSlim gate = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task initialization;
    private NewsState state = new();
    private bool disposed;
    private System.IO.FileStream? lease;
    public NewsPreferences Preferences => state.Preferences;
    public bool Busy { get; private set; }
    public string Message { get; private set; } = "뉴스를 준비하고 있습니다.";
    public event Action? Changed;
    public NewsArticle[] Articles => NewsArticles.Merge(Preferences.Categories.Select(c => state.Batches.GetValueOrDefault(Preferences.Key(c)))
        .Where(b => b is not null).Select(b => b!));
    public DateTimeOffset? LastUpdated => Preferences.Categories.Select(c => state.Batches.GetValueOrDefault(Preferences.Key(c))?.CollectedAt).Min();
    public bool Stale => Preferences.Categories.Any(c => !state.Batches.TryGetValue(Preferences.Key(c), out var b) || !Fresh(b));
    public int RequestsToday => state.QuotaDay == clock().UtcDateTime.ToString("yyyy-MM-dd") ? state.Requests : 0;
    public NewsService(NewsStore store, GNewsClient client, Func<Task<string?>>? readKey = null, Func<DateTimeOffset>? clock = null, Action<DesktopAgent.Common.Notifications.DuckNotice>? notify = null)
    {
        this.store = store; this.client = client; this.readKey = readKey ?? NewsApiSettings.ReadAsync;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow); this.notify = notify;
        initialization = InitializeAsync();
    }
    private async Task InitializeAsync()
    {
        lease = await store.AcquireAsync();
        if (lease is null) { Message = store.Error!; return; }
        state = await store.LoadAsync(); Message = store.Error ?? "저장된 뉴스를 확인했습니다.";
    }
    private bool Fresh(NewsBatch batch) => clock() >= batch.CollectedAt && clock() - batch.CollectedAt < Preferences.Lifetime;
    /// <summary>Whether a key is registered; reads the key source only, never contacts GNews.</summary>
    public async Task<bool> HasKeyAsync() => !string.IsNullOrWhiteSpace(await readKey());
    public async Task TickAsync()
    {
        await initialization;
        if (Preferences.RefreshMode != "startup") await RefreshAsync();
    }
    public async Task<bool> SavePreferencesAsync(NewsPreferences preferences)
    {
        await initialization;
        if (lease is null) { Changed?.Invoke(); return false; }
        if (disposed || !preferences.IsValid) { Message = "관심 분야를 1개 이상 선택하고 설정을 확인하세요."; Changed?.Invoke(); return false; }
        await gate.WaitAsync();
        try
        {
            if (disposed) return false;
            var selected = preferences.Categories.Select(preferences.Key).ToHashSet();
            var next = state with { Preferences = preferences, Batches = state.Batches.Where(p => selected.Contains(p.Key)).ToDictionary() };
            if (!await store.SaveAsync(next)) { Message = store.Error!; Changed?.Invoke(); return false; }
            state = next; Message = "설정을 저장했습니다."; Changed?.Invoke(); return true;
        }
        finally { gate.Release(); }
    }
    public async Task RefreshAsync()
    {
        await initialization;
        if (lease is null) { Changed?.Invoke(); return; }
        if (disposed || !await gate.WaitAsync(0)) return;
        try
        {
            if (disposed) return;
            var missing = Preferences.Categories.Where(c => !state.Batches.TryGetValue(Preferences.Key(c), out var b) || !Fresh(b)).ToArray();
            if (missing.Length == 0) { Message = "저장된 최신 수집 결과입니다."; return; }
            if (clock() < state.RetryAfter) { Message = "재시도 대기 중입니다. 이전 수집 결과를 표시합니다."; return; }
            var key = await readKey();
            if (string.IsNullOrWhiteSpace(key)) { Message = "GNews API 키를 등록해 주세요. 설정에서 등록 방법을 확인할 수 있습니다."; return; }
            Busy = true; Message = "주요 뉴스를 불러오는 중입니다."; Changed?.Invoke();
            var old = Articles;
            int succeeded = 0; var errors = new List<string>();
            foreach (var category in missing)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var now = clock(); string day = now.UtcDateTime.ToString("yyyy-MM-dd");
                int used = state.QuotaDay == day ? state.Requests : 0;
                if (used >= 100) { errors.Add("오늘의 요청 한도에 도달했습니다. UTC 자정 이후 다시 시도하세요."); break; }
                // Persist the reservation before sending, including failed requests and interrupted runs.
                state = state with { QuotaDay = day, Requests = used + 1 };
                if (!await store.SaveAsync(state)) { errors.Add(store.Error!); break; }
                try
                {
                    var batch = await client.FetchAsync(key, Preferences, category, now, lifetime.Token);
                    var batches = new Dictionary<string, NewsBatch>(state.Batches) { [Preferences.Key(category)] = batch };
                    var next = state with { Batches = batches, RetryAfter = default };
                    if (!await store.SaveAsync(next)) { errors.Add(store.Error!); break; }
                    state = next; succeeded++;
                }
                catch (NewsException e)
                {
                    errors.Add(e.Message);
                    state = state with { RetryAfter = e.Quota ? new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) : now.AddMinutes(15), Requests = e.Quota ? 100 : state.Requests };
                    await store.SaveAsync(state);
                    if (e.Halt) break;
                }
            }
            // A later successful category must not clear a failed category's backoff.
            if (errors.Count > 0 && state.RetryAfter < clock())
            { state = state with { RetryAfter = clock().AddMinutes(15) }; await store.SaveAsync(state); }
            Message = errors.Count > 0 ? (succeeded > 0 ? "일부 분야를 갱신했습니다. " : "") + string.Join(" ", errors.Distinct())
                : Articles.Length == 0 ? "선택한 조건의 기사가 없습니다. 국가·언어·분야를 변경해 보세요." : "주요 뉴스를 갱신했습니다.";
            // Same rule as before; 7-7a shows a newspaper icon with the number of new articles.
            int fresh = Articles.Count(a => !old.Any(b => b.Id == a.Id || NewsArticles.Similar(a.Title, b.Title)));
            if (succeeded > 0 && Preferences.Notifications && fresh > 0)
                notify?.Invoke(new("news", "newspaper", "accent-text", [new(fresh.ToString(System.Globalization.CultureInfo.InvariantCulture))],
                    $"새 주요 뉴스 {fresh}건", DesktopAgent.Common.Notifications.DuckNoticeTarget.News));
        }
        catch (OperationCanceledException) { Message = "뉴스 갱신을 중지했습니다."; }
        finally { Busy = false; gate.Release(); if (!disposed) Changed?.Invoke(); }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try { lifetime.Cancel(); await initialization; await gate.WaitAsync(); gate.Release(); }
        finally { try { client.Dispose(); } finally { try { lifetime.Dispose(); } finally { lease?.Dispose(); } } }
    }
}
