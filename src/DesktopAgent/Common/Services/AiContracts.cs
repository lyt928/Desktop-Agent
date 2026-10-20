using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Services;

// T12 phase 1 is deliberately an in-process, network-free simulation boundary.
public sealed record AiRequest(string RequestId, string Operation, int InputVersion,
    string SelectedText, DateTimeOffset ReferenceTime, string TimeZone,
    DateTimeOffset Deadline, string ConsentScopeId = "synthetic-text-v1",
    int MaxOutputTokens = 1000, string Mode = "mock", int ContractVersion = 1);

public static class AiRequestIds
{
    public static string Create(DateTimeOffset now) =>
        now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ":" + Guid.NewGuid().ToString("N");

    public static bool TryGetIssuedAt(string id, out DateTimeOffset issuedAt)
    {
        issuedAt = default;
        var parts = id.Split(':');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[1], "N", out _) ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long stamp)) return false;
        try { issuedAt = DateTimeOffset.FromUnixTimeMilliseconds(stamp); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}

public enum AiStatus { Answer, Draft, NeedsInput, PendingSettlement, Cancelled, NotSent, Rejected, ResultUnavailable }
public enum AiCostKind { Text, Search, Transcription, StreamingAudio }
public sealed record AiUsage(int InputTokens, int OutputTokens, decimal AudioSeconds = 0, int SearchCalls = 0);
public sealed record ScheduleDraft(string Title, DateTimeOffset? Start, DateTimeOffset? End,
    string TimeZone, string[] MissingFields, string SourceRef);
public sealed record AiResult(string RequestId, AiStatus Status, string? Answer = null,
    ScheduleDraft? Draft = null, string? ErrorCode = null, AiUsage? Usage = null,
    long ReservedMicroUsd = 0, long? SettledMicroUsd = null, string? ProviderRequestId = null)
{
    public string CostBasis { get; init; } = "simulated";
    public AiTaskDraft? TaskDraft { get; init; }
    public bool IsExecutionSuccess => false; // A model response never registers a calendar event.
}

// Constructed by the host, never accepted as request fields. Not real authentication.
public sealed record MockAccess(string TeamId, bool Allowed = true);
public sealed record MockPolicy(long RequestLimit = 250_000, long DayLimit = 1_000_000,
    long MonthLimit = 10_000_000, int InputTokenLimit = 8000, int OutputTokenLimit = 1000,
    decimal? InputMicroUsdPerToken = 0.4m, decimal? OutputMicroUsdPerToken = 1.6m,
    string Version = "mock-policy-v1", string PriceVersion = "simulation-v1",
    int? TotalRequestLimit = null, long? TotalLimit = null)
{
    public long Price(int input, int output) => checked((long)Math.Ceiling(
        input * InputMicroUsdPerToken!.Value + output * OutputMicroUsdPerToken!.Value));

    public bool Valid => RequestLimit is > 0 and <= 250_000 && DayLimit is > 0 and <= 1_000_000 &&
        MonthLimit is > 0 and <= 10_000_000 && InputTokenLimit is > 0 and <= 8000 &&
        OutputTokenLimit is > 0 and <= 1000 && InputMicroUsdPerToken is >= 0 and <= 1000 &&
        OutputMicroUsdPerToken is >= 0 and <= 1000 &&
        (TotalRequestLimit == null || TotalRequestLimit is > 0 and <= 10) &&
        (TotalLimit == null || TotalLimit is > 0 and <= 100_000) &&
        !string.IsNullOrWhiteSpace(Version) && !string.IsNullOrWhiteSpace(PriceVersion);
}

public sealed record MockReply(AiStatus Status, string? Answer, ScheduleDraft? Draft,
    AiUsage Usage, string ProviderRequestId)
{
    public AiTaskDraft? TaskDraft { get; init; }
}

public interface IAiProvider
{
    Task<MockReply> SendAsync(AiRequest request, CancellationToken cancellationToken);
}

public interface IMockAiProvider : IAiProvider { }

// Only a provider that knows no transmission occurred may throw this exception.
public sealed class AiNotSentException : Exception { }

public sealed class FixedMockAiProvider : IMockAiProvider
{
    public const string ExactSchedule = "2026-10-12 오후 3시 30분 회의, 30분";
    public Task<MockReply> SendAsync(AiRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var usage = new AiUsage(100, 40);
        if (request.Operation == "chat.answer")
            return Task.FromResult(new MockReply(AiStatus.Answer, "합성 시험 답변입니다.", null, usage, "mock-response"));
        bool exact = request.SelectedText == ExactSchedule;
        var start = new DateTimeOffset(2026, 10, 12, 15, 30, 0, TimeSpan.FromHours(9));
        return Task.FromResult(new MockReply(exact ? AiStatus.Draft : AiStatus.NeedsInput, null,
            new ScheduleDraft("합성 회의", exact ? start : null, exact ? start.AddMinutes(30) : null,
                request.TimeZone, exact ? Array.Empty<string>() : new[] { "start", "end" }, request.RequestId),
            usage, "mock-response"));
    }
}
