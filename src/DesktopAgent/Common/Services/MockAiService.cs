using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Services;

public class AiRequestService
{
    private readonly UsageLedger ledger;
    private readonly MockPolicy policy;
    private readonly IAiProvider provider;
    private readonly string mode;
    private readonly Func<AiRequest, bool>? allowedInput;
    private readonly bool allowTaskScope;
    private readonly Func<DateTimeOffset> clock;
    private readonly ConcurrentDictionary<string, Task<AiResult>> inFlight = new();

    protected AiRequestService(UsageLedger ledger, IAiProvider provider,
        MockPolicy? policy = null, Func<DateTimeOffset>? clock = null,
        string mode = "mock", Func<AiRequest, bool>? allowedInput = null, bool allowTaskScope = false)
    {
        this.ledger = ledger;
        this.provider = provider;
        this.policy = policy ?? new MockPolicy();
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.mode = mode;
        this.allowedInput = allowedInput;
        this.allowTaskScope = allowTaskScope;
    }

    public async Task<AiResult> SendAsync(MockAccess access, AiRequest request, CancellationToken cancellationToken = default)
        => (await SendCoreAsync(access, request, cancellationToken).ConfigureAwait(false)) with
            { CostBasis = mode == "mock" ? "simulated" : "provider_usage_estimate" };

    private async Task<AiResult> SendCoreAsync(MockAccess access, AiRequest request, CancellationToken cancellationToken)
    {
        var now = clock();
        string? error = Validate(access, request, now);
        if (error != null) return new(request.RequestId, AiStatus.Rejected, ErrorCode: error);
        if (cancellationToken.IsCancellationRequested) return new(request.RequestId, AiStatus.Cancelled);
        long reserve = policy.Price(policy.InputTokenLimit, request.MaxOutputTokens);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        AiResult? duplicate;
        try
        {
            duplicate = await Task.Run(() => ledger.Update(policy, now, entries =>
            {
                var old = entries.FirstOrDefault(e => e.RequestId == request.RequestId);
                if (old != null)
                {
                    if (old.TeamId != access.TeamId || old.Fingerprint != fingerprint)
                        return new AiResult(request.RequestId, AiStatus.Rejected, ErrorCode: "request_conflict");
                    if (old.State != "not_sent" || old.Attempts >= 2)
                        return new AiResult(request.RequestId,
                            old.State == "pending" ? AiStatus.PendingSettlement : AiStatus.ResultUnavailable,
                            ErrorCode: old.State == "pending" ? "do_not_resend" : "use_local_result_or_result_lost",
                            Usage: old.Usage, ReservedMicroUsd: old.ReservedMicroUsd,
                            SettledMicroUsd: old.SettledMicroUsd, ProviderRequestId: old.ProviderRequestId);
                }
                var (day, month) = MockUsageLedger.Period(now);
                // Aggregate the whole ledger: team labels must not create fresh budget pools.
                if ((policy.TotalRequestLimit.HasValue && entries.Sum(e => e.Attempts) >= policy.TotalRequestLimit.Value) ||
                    (policy.TotalLimit.HasValue && entries.Sum(e => e.CommittedMicroUsd) + reserve > policy.TotalLimit.Value) ||
                    reserve > policy.RequestLimit ||
                    entries.Where(e => e.Day == day).Sum(e => e.CommittedMicroUsd) + reserve > policy.DayLimit ||
                    entries.Where(e => e.Month == month).Sum(e => e.CommittedMicroUsd) + reserve > policy.MonthLimit)
                    return new AiResult(request.RequestId, AiStatus.Rejected, ErrorCode: "budget_exceeded");
                AiRequestIds.TryGetIssuedAt(request.RequestId, out var issued);
                if (old != null) entries.Remove(old);
                entries.Add(new UsageEntry(request.RequestId, access.TeamId, fingerprint, request.Operation,
                    issued, now, day, month, reserve, null, "pending", (old?.Attempts ?? 0) + 1,
                    policy.Version, policy.PriceVersion) { CostBasis = mode == "mock" ? "simulated" : "provider_usage_estimate" });
                return null;
            })).ConfigureAwait(false);
        }
        catch (Exception ex) when (StorageFailure(ex))
        {
            return new(request.RequestId, AiStatus.Rejected, ErrorCode: "ledger_unavailable");
        }
        if (duplicate != null) return duplicate;

        // Reservation is durable before the provider can observe this request.
        if (cancellationToken.IsCancellationRequested || clock() >= request.Deadline)
            return await FinishNotSent(request, reserve, "cancelled_before_send").ConfigureAwait(false);
        var remaining = request.Deadline - clock();
        if (remaining <= TimeSpan.Zero)
            return await FinishNotSent(request, reserve, "deadline_before_send").ConfigureAwait(false);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(remaining);
        Task<AiResult> settlement = Task.Run(() => ObserveAsync(request, reserve, stop));
        inFlight[request.RequestId] = settlement;
        _ = ForgetWhenFinishedAsync(request.RequestId, settlement);
        try
        {
            var result = await settlement.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return result with { Status = AiStatus.Cancelled, Answer = null, Draft = null, TaskDraft = null };
            if (clock() >= request.Deadline)
                return result with { Status = AiStatus.PendingSettlement, Answer = null, Draft = null, TaskDraft = null, ErrorCode = "deadline_elapsed" };
            return result;
        }
        catch (TimeoutException)
        {
            return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "timeout_unknown", ReservedMicroUsd: reserve);
        }
        catch (OperationCanceledException)
        {
            return new(request.RequestId, AiStatus.Cancelled, ErrorCode: "settlement_pending", ReservedMicroUsd: reserve);
        }
    }

    // Allows a host/test to await observed late usage; shutdown need not block on an unresponsive provider.
    public Task WaitForObservedRequestsAsync() => Task.WhenAll(inFlight.Values);

    private async Task ForgetWhenFinishedAsync(string id, Task<AiResult> task)
    {
        await task.ConfigureAwait(false);
        inFlight.TryRemove(new System.Collections.Generic.KeyValuePair<string, Task<AiResult>>(id, task));
    }

    private async Task<AiResult> ObserveAsync(AiRequest request, long reserve, CancellationTokenSource stop)
    {
        try
        {
            MockReply reply;
            try { reply = await provider.SendAsync(request, stop.Token).ConfigureAwait(false); }
            catch (AiNotSentException) { return await FinishNotSent(request, reserve, "provider_not_sent").ConfigureAwait(false); }
            catch (Exception) { return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "provider_outcome_unknown", ReservedMicroUsd: reserve); }
            var usage = reply.Usage;
            if (usage == null || usage.InputTokens < 0 || usage.InputTokens > policy.InputTokenLimit ||
                usage.OutputTokens < 0 || usage.OutputTokens > request.MaxOutputTokens || usage.AudioSeconds != 0 || usage.SearchCalls != 0 ||
                string.IsNullOrWhiteSpace(reply.ProviderRequestId) || reply.ProviderRequestId.Length > 128)
                return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "invalid_usage", ReservedMicroUsd: reserve);
            long cost = policy.Price(usage.InputTokens, usage.OutputTokens);
            try
            {
                bool saved = await Task.Run(() => ledger.Update(policy, clock(), entries =>
                {
                    int index = entries.FindIndex(e => e.RequestId == request.RequestId);
                    if (index < 0) return false;
                    entries[index] = entries[index] with { State = "settled", SettledMicroUsd = cost,
                        Usage = usage, ProviderRequestId = reply.ProviderRequestId };
                    return true;
                })).ConfigureAwait(false);
                if (!saved) return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "ledger_expired");
            }
            catch (Exception ex) when (StorageFailure(ex))
            {
                return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "settlement_write_failed", ReservedMicroUsd: reserve);
            }
            if (stop.IsCancellationRequested)
                return new(request.RequestId, AiStatus.Cancelled, Usage: usage, ReservedMicroUsd: reserve,
                    SettledMicroUsd: cost, ProviderRequestId: reply.ProviderRequestId);
            bool valid = request.Operation == "task.draft"
                ? reply.Status == AiStatus.Draft && reply.TaskDraft?.Valid() == true && reply.Answer is null && reply.Draft is null
                : reply.TaskDraft is null && (request.Operation == "chat.answer"
                ? reply.Status == AiStatus.Answer && !string.IsNullOrWhiteSpace(reply.Answer) && reply.Answer.Length <= 8000 && reply.Draft == null
                : ValidDraft(reply, request));
            return new(request.RequestId, valid ? reply.Status : AiStatus.Rejected,
                valid ? reply.Answer : null, valid ? reply.Draft : null, valid ? null : "invalid_output",
                usage, reserve, cost, reply.ProviderRequestId) { TaskDraft = valid ? reply.TaskDraft : null };
        }
        finally { stop.Dispose(); }
    }

    private async Task<AiResult> FinishNotSent(AiRequest request, long reserve, string error)
    {
        try
        {
            await Task.Run(() => ledger.Update(policy, clock(), entries =>
            {
                int index = entries.FindIndex(e => e.RequestId == request.RequestId);
                if (index < 0) throw new InvalidDataException("Missing reservation.");
                entries[index] = entries[index] with { State = "not_sent", SettledMicroUsd = 0 };
                return true;
            })).ConfigureAwait(false);
            return new(request.RequestId, AiStatus.NotSent, ErrorCode: error, SettledMicroUsd: 0);
        }
        catch (Exception ex) when (StorageFailure(ex))
        {
            return new(request.RequestId, AiStatus.PendingSettlement, ErrorCode: "settlement_write_failed", ReservedMicroUsd: reserve);
        }
    }

    private string? Validate(MockAccess access, AiRequest r, DateTimeOffset now)
    {
        if (!access.Allowed || string.IsNullOrWhiteSpace(access.TeamId) || access.TeamId.Length > 64) return "access_denied";
        if (!policy.Valid) return "policy_unavailable";
        bool legacyScope = r.ConsentScopeId == "synthetic-text-v1" && r.Operation is "chat.answer" or "schedule.draft";
        if (r.ContractVersion != 1 || r.Mode != mode || !(legacyScope || allowTaskScope && TaskAiContract.Allows(r))) return "scope_denied";
        if (allowedInput != null && !allowedInput(r)) return "synthetic_fixture_required";
        if (string.IsNullOrEmpty(r.RequestId) || !AiRequestIds.TryGetIssuedAt(r.RequestId, out var issued) ||
            issued > now || issued.AddDays(90) <= now) return "request_expired_or_invalid";
        if (r.InputVersion < 1 || string.IsNullOrWhiteSpace(r.SelectedText) ||
            Encoding.UTF8.GetByteCount(r.SelectedText) + 256 > policy.InputTokenLimit ||
            r.MaxOutputTokens < 1 || r.MaxOutputTokens > policy.OutputTokenLimit || r.TimeZone != "Asia/Seoul" ||
            r.Deadline <= now || r.Deadline - now > TimeSpan.FromMinutes(2)) return "invalid_input";
        return null;
    }

    private static bool ValidDraft(MockReply reply, AiRequest r)
    {
        var d = reply.Draft;
        if (d == null || reply.Answer != null || string.IsNullOrWhiteSpace(d.Title) || d.Title.Length > 300 ||
            d.TimeZone != r.TimeZone || d.SourceRef != r.RequestId || d.MissingFields == null) return false;
        if (reply.Status == AiStatus.NeedsInput) return d.MissingFields.Length is > 0 and <= 8;
        return reply.Status == AiStatus.Draft && d.MissingFields.Length == 0 && d.Start.HasValue &&
            d.End.HasValue && d.End > d.Start;
    }

    private static bool StorageFailure(Exception ex) => ex is SqliteException or IOException or
        UnauthorizedAccessException or JsonException or InvalidOperationException or OverflowException;
}

public sealed class MockAiService : AiRequestService
{
    public MockAiService(MockUsageLedger ledger, IMockAiProvider provider,
        MockPolicy? policy = null, Func<DateTimeOffset>? clock = null) : base(ledger, provider, policy, clock) { }
}
