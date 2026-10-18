using System.Net;
using System.Text.Json;
using DesktopAgent.Common.Services;

namespace DesktopAgent.AiRelay;

public enum TrialFaultMode { CancelAfterUpload, LoseResponseAfterHeaders }

// Test instrumentation only. The normal relay never injects transport faults.
public sealed class TrialFaultHandler(HttpMessageHandler inner, TrialFaultMode mode) : DelegatingHandler(inner)
{
    public TaskCompletionSource Uploaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool TransportCancelled { get; private set; }
    public int? ResponseStatus { get; private set; }
    public int Sends { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Sends++;
        request.Content = new ObservedContent(request.Content!, Uploaded);
        using var registration = ct.Register(() => TransportCancelled = true);
        var response = await base.SendAsync(request, ct).ConfigureAwait(false);
        ResponseStatus = (int)response.StatusCode;
        if (mode == TrialFaultMode.LoseResponseAfterHeaders)
        {
            response.Dispose();
            throw new IOException("Injected response loss after headers.");
        }
        return response;
    }

    private sealed class ObservedContent : HttpContent
    {
        private readonly HttpContent inner;
        private readonly TaskCompletionSource uploaded;
        public ObservedContent(HttpContent inner, TaskCompletionSource uploaded)
        {
            this.inner = inner;
            this.uploaded = uploaded;
            foreach (var header in inner.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        protected override bool TryComputeLength(out long length)
        { length = inner.Headers.ContentLength ?? -1; return length >= 0; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            await inner.CopyToAsync(stream, ct).ConfigureAwait(false);
            uploaded.TrySetResult();
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

public sealed record InterruptionEvidence(string Scenario, string RequestId, AiStatus ReturnedStatus,
    bool UploadObserved, bool TransportCancellationObserved, int? ResponseStatus,
    int TransportSends, string LedgerState, long ReservedMicroUsd, long? SettledMicroUsd,
    AiStatus ReplayStatus, bool Passed);

public static class TrialInterruptionChecks
{
    public static object Inspect(string directory)
    {
        var entries = new LiveUsageLedger(Path.Combine(directory, "live-usage.db")).Read(LiveTrial.Policy, DateTimeOffset.UtcNow);
        return new
        {
            requestAttempts = entries.Sum(e => e.Attempts),
            remainingAttempts = Math.Max(0, 10 - entries.Sum(e => e.Attempts)),
            settledMicroUsdEstimate = entries.Sum(e => e.SettledMicroUsd ?? 0),
            unknownReservedMicroUsd = entries.Where(e => e.State == "pending").Sum(e => e.ReservedMicroUsd),
            committedMicroUsd = entries.Sum(e => e.CommittedMicroUsd),
            trialLimitMicroUsd = LiveTrial.Policy.TotalLimit,
            costBasis = "provider_usage_estimate_not_invoice",
            entries = entries.Select(e => new { e.RequestId, e.Operation, e.State, e.Attempts,
                e.ReservedMicroUsd, e.SettledMicroUsd, e.Usage, e.ProviderRequestId })
        };
    }

    public static async Task<InterruptionEvidence[]> RunAsync(string directory, Func<string> readKey,
        Func<TrialFaultMode, TrialFaultHandler>? handlerFactory = null)
    {
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(Path.Combine(directory, "relay.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (DateTimeOffset.UtcNow >= LiveTrial.ExpiresAt) throw new InvalidOperationException("Trial expired.");
        var ledger = new LiveUsageLedger(Path.Combine(directory, "live-usage.db"));
        var baseline = ledger.Read(LiveTrial.Policy, DateTimeOffset.UtcNow);
        // Both scenarios must fit before starting. Never grant a new budget or delete pending entries.
        if (baseline.Sum(e => e.Attempts) > 8 ||
            baseline.Sum(e => e.CommittedMicroUsd) + 8000 > LiveTrial.Policy.TotalLimit)
            throw new InvalidOperationException("Insufficient remaining trial grant.");
        var evidence = new List<InterruptionEvidence>();
        foreach (var mode in new[] { TrialFaultMode.CancelAfterUpload, TrialFaultMode.LoseResponseAfterHeaders })
        {
            var handler = handlerFactory?.Invoke(mode) ?? new TrialFaultHandler(new SocketsHttpHandler
                { AllowAutoRedirect = false, UseCookies = false }, mode);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
            var service = new LiveAiService(ledger, new OpenAiTextProvider(http, readKey));
            var now = DateTimeOffset.UtcNow;
            var request = new AiRequest(AiRequestIds.Create(now), "schedule.draft", 1, LiveTrial.ExactSchedule,
                now, "Asia/Seoul", now.AddSeconds(45), Mode: "live", MaxOutputTokens: 500);
            using var cancel = new CancellationTokenSource();
            var active = service.SendAsync(new MockAccess("development-team"), request, cancel.Token);
            if (mode == TrialFaultMode.CancelAfterUpload)
            {
                // Stop if upload failed; do not wait indefinitely or invent a successful cancellation.
                var observed = await Task.WhenAny(handler.Uploaded.Task, active).WaitAsync(TimeSpan.FromSeconds(20));
                if (observed == handler.Uploaded.Task)
                {
                    await Task.Delay(150);
                    cancel.Cancel();
                }
            }
            AiResult result = await active.WaitAsync(TimeSpan.FromSeconds(50));
            await service.WaitForObservedRequestsAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var entry = ledger.Read(LiveTrial.Policy, DateTimeOffset.UtcNow).SingleOrDefault(e => e.RequestId == request.RequestId);
            // Recreate the service and read the durable ledger. A pending replay must not reach HTTP.
            var restarted = new LiveAiService(new LiveUsageLedger(Path.Combine(directory, "live-usage.db")),
                new OpenAiTextProvider(http, readKey));
            int beforeReplay = handler.Sends;
            var replay = await restarted.SendAsync(new MockAccess("development-team"), request);
            bool passed = handler.Uploaded.Task.IsCompletedSuccessfully && handler.Sends == 1 && handler.Sends == beforeReplay &&
                entry is { State: "pending", SettledMicroUsd: null, ReservedMicroUsd: 4000 } &&
                result.Answer == null && result.Draft == null && replay.Status == AiStatus.PendingSettlement &&
                (mode == TrialFaultMode.CancelAfterUpload ? result.Status == AiStatus.Cancelled && handler.TransportCancelled :
                    result.Status == AiStatus.PendingSettlement && handler.ResponseStatus is >= 200 and < 300);
            var row = new InterruptionEvidence(mode.ToString(), request.RequestId, result.Status,
                handler.Uploaded.Task.IsCompletedSuccessfully, handler.TransportCancelled, handler.ResponseStatus,
                handler.Sends, entry?.State ?? "absent", entry?.ReservedMicroUsd ?? 0, entry?.SettledMicroUsd,
                replay.Status, passed);
            evidence.Add(row);
            Console.WriteLine(JsonSerializer.Serialize(row)); // Metadata only; never keys, bodies, or exception text.
            if (!passed) break; // No hidden repetition if the intended timing was not exercised.
        }
        return evidence.ToArray();
    }
}
