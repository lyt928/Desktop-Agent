using DesktopAgent.Common.Services;

namespace DesktopAgent.AiRelay;

// Session approval: 2026-10-19, fixed fixtures by default; explicitly opted-in current chat text
// shares the SAME <=10 sends and <=USD 0.10 grant. Never rotate the policy/ledger for a new scope.
// Expiry prevents reusing the grant after the 90-day accounting retention window.
public static class LiveTrial
{
    public const string Model = "gpt-4.1-mini";
    public static readonly DateTimeOffset ExpiresAt = new(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(9));
    public const string Chat = "합성 시험입니다. '안녕하세요'라고 한 문장으로 답해주세요.";
    public const string ExactSchedule = "2026-10-22 오후 3시 30분 합성 회의, 30분";
    public const string AmbiguousSchedule = "언젠가 합성 회의";
    public static MockPolicy Policy { get; } = new(Version: "live-synthetic-2026-10-19-v1",
        PriceVersion: "openai-gpt-4.1-mini-2026-10-19-standard-upper-bound",
        InputMicroUsdPerToken: 0.4m, OutputMicroUsdPerToken: 1.6m,
        TotalRequestLimit: 10, TotalLimit: 100_000);

    public static bool Allows(AiRequest request) => request.Operation switch
    {
        "chat.answer" => request.SelectedText == Chat,
        "schedule.draft" => request.SelectedText is ExactSchedule or AmbiguousSchedule,
        _ => false
    };
}

public sealed class LiveUsageLedger(string path) : UsageLedger(path, "live");

public sealed class LiveAiService : AiRequestService
{
    public LiveAiService(LiveUsageLedger ledger, IAiProvider provider, Func<DateTimeOffset>? clock = null, bool allowChatTasks = false)
        : base(ledger, provider, LiveTrial.Policy, clock, "live",
            r => (clock?.Invoke() ?? DateTimeOffset.UtcNow) < LiveTrial.ExpiresAt &&
                (LiveTrial.Allows(r) || allowChatTasks && TaskAiContract.Allows(r)), allowChatTasks) { }
}
