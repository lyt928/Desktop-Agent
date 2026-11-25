using System.Text.Json;
using DesktopAgent.Common.Services;

namespace DesktopAgent.AiRelay;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == "configure-key") return KeySetup.Run();
            if (args.Length == 1 && args[0] == "diagnose-pc-event") return await PcDiagnosticAiRelay.RunAsync();
            if (args.Length == 1 && args[0] == "inspect-approved-trial")
            {
                Console.WriteLine(JsonSerializer.Serialize(InspectUsage(RelaySecrets.DefaultDirectory)));
                return 0;
            }
            // No default activation. No app startup hook, no key probing in ordinary WPF runs.
            if (args.Length != 1 || args[0] is not ("serve-desktop-trial" or "serve-approved-trial" or "serve-chat-trial"))
            {
                Console.WriteLine("configure-key | inspect-approved-trial | serve-approved-trial | serve-chat-trial | serve-desktop-trial");
                return 2;
            }
            if (DateTimeOffset.UtcNow >= LiveTrial.ExpiresAt) throw new InvalidOperationException();
            string directory = RelaySecrets.DefaultDirectory;
            var secrets = new RelaySecrets(directory);
            secrets.ReadKey(); // Fail before opening a listener when key storage is unavailable.
            string token = secrets.EnsureClientToken();
            using var http = OpenAiTextProvider.CreateHttpClient();
            bool tasks = args[0] != "serve-approved-trial";
            await using var host = RelayHost.Build(directory, token, new OpenAiTextProvider(http, secrets.ReadKey, tasks), allowChatTasks: tasks,
                recordingProvider: args[0] == "serve-desktop-trial" ? new OpenAiRecordingProvider(http, secrets.ReadKey) : null);
            Console.WriteLine("로컬 승인 시험 중계: 127.0.0.1:47831 · 채팅 최대 10건/$0.10" +
                (args[0] == "serve-desktop-trial" ? " · 회의록 " + RecordingAiPolicy.GrantSummary : "") + " · 본문 로그 없음");
            await host.RunAsync();
            return 0;
        }
        catch
        {
            Console.Error.WriteLine("중계를 시작/완료하지 못했습니다. 키 저장·중계 실행·원장·시험 만료를 확인하세요. 자동 재시도하지 않습니다.");
            return 1; // Never print credential/HTTP/provider exception details.
        }
    }

    private static object InspectUsage(string directory)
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
}
