using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Services;

// The WPF side holds a local relay access token, never the provider billing key.
// Feature UI/consent and actual calendar writes remain T14/T24 responsibilities.
public sealed class LocalAiRelayClient : IDisposable
{
    private readonly HttpClient http;
    private readonly LocalAiResultStore results;
    private readonly Timer cleanup;
    private readonly bool cacheResults;
    public LocalAiRelayClient(Uri endpoint, string accessToken, LocalAiResultStore results, bool cacheResults = true)
    {
        if (endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" || endpoint.AbsolutePath != "/" ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Only the local relay is supported.");
        http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            { BaseAddress = endpoint, Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        this.results = results;
        this.cacheResults = cacheResults;
        cleanup = new Timer(_ =>
        {
            try { results.Prune(DateTimeOffset.UtcNow); }
            catch { /* A later read/write reports storage failure; never retry a provider request. */ }
        }, null, TimeSpan.Zero, TimeSpan.FromDays(1));
    }

    public async Task<AiResult> SendAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("v1/requests", request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new(request.RequestId, (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    ? AiStatus.PendingSettlement : AiStatus.Rejected, ErrorCode: "relay_http_" + (int)response.StatusCode) { CostBasis = "provider_usage_estimate" };
            var result = await response.Content.ReadFromJsonAsync<AiResult>(cancellationToken).ConfigureAwait(false)
                ?? throw new HttpRequestException();
            cancellationToken.ThrowIfCancellationRequested();
            if (result.RequestId != request.RequestId) throw new HttpRequestException();
            // Server verifies the full request fingerprint before a cached result may be replayed.
            if (cacheResults && result.Status == AiStatus.ResultUnavailable)
                return await Task.Run(() => results.Read(request.RequestId, DateTimeOffset.UtcNow), cancellationToken) ?? result;
            if (cacheResults && result.Status is AiStatus.Answer or AiStatus.Draft or AiStatus.NeedsInput)
            {
                try { await Task.Run(() => results.Save(result, DateTimeOffset.UtcNow), cancellationToken); }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or UnauthorizedAccessException or ArgumentException)
                { return result with { ErrorCode = "local_result_write_failed" }; }
            }
            return result;
        }
        catch (OperationCanceledException)
        { return new(request.RequestId, cancellationToken.IsCancellationRequested ? AiStatus.Cancelled : AiStatus.PendingSettlement,
            ErrorCode: "relay_outcome_unknown") { CostBasis = "provider_usage_estimate" }; }
        catch (HttpRequestException)
        { return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "relay_outcome_unknown") { CostBasis = "provider_usage_estimate" }; }
        catch (System.Text.Json.JsonException)
        { return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "invalid_relay_response") { CostBasis = "provider_usage_estimate" }; }
    }

    public Task PruneAsync() => Task.Run(() => results.Prune(DateTimeOffset.UtcNow));
    public void Dispose() { cleanup.Dispose(); http.Dispose(); }
}
