using System.Text.Json;
using DesktopAgent.Common.Services;

namespace DesktopAgent.AiRelay;

public static class ChatTrialChecks
{
    public static async Task<int> RunAsync(string directory, string token)
    {
        // Same durable authority as T12. Never clear, repair, or rotate this ledger.
        var rows = new LiveUsageLedger(Path.Combine(directory, "live-usage.db")).Read(LiveTrial.Policy, DateTimeOffset.UtcNow);
        if (rows.Sum(x => x.Attempts) > 7 || rows.Sum(x => x.CommittedMicroUsd) + 3 * 4800 > 100000) return 2;
        using var client = new LocalAiRelayClient(new Uri("http://127.0.0.1:47831/"), token,
            new LocalAiResultStore(Path.Combine(directory, "..", "AiClient", "task-trial-results.db")), cacheResults: false);
        var fixtures = new[]
        {
            ("todo", "합성 시험: 2026년 10월 22일 오후 3시에 합성 보고서 제출을 할 일로 추가할 초안을 만들어줘."),
            ("timer", "합성 시험: 25분짜리 집중 타이머 설정 초안을 만들어줘. 시작하지 마."),
            ("file_rule", "합성 시험: 창고에 등록된 PDF 자료를 보고서 분류로 넣는 파일 규칙 초안을 만들어줘. 원본은 바꾸지 마.")
        };
        foreach (var (kind, text) in fixtures)
        {
            var now = DateTimeOffset.UtcNow;
            var request = new AiRequest(AiRequestIds.Create(now), "task.draft", 1, text, now,
                "Asia/Seoul", now.AddSeconds(100), TaskAiContract.Scope, Mode: "live");
            var result = await client.SendAsync(request);
            var draft = result.TaskDraft;
            bool valid = result.Status == AiStatus.Draft && draft?.Valid() == true && draft.Kind == kind && (kind switch
            {
                "todo" => draft.Date == "2026-10-22" && draft.Time == "15:00",
                "timer" => draft.Seconds == 1500,
                _ => draft.Extension?.Equals(".pdf", StringComparison.OrdinalIgnoreCase) == true && draft.Category == "보고서"
            });
            Console.WriteLine(JsonSerializer.Serialize(new { request.RequestId, result.Status, result.ErrorCode, result.Usage,
                result.ReservedMicroUsd, result.SettledMicroUsd, result.CostBasis, result.ProviderRequestId, qualityPass = valid, kind }));
            if (!valid) return 1; // Never retry uncertain/rejected/low quality output.
        }
        return 0;
    }
}
