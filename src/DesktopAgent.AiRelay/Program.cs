using System.Net.Http.Headers;
using System.Net.Http.Json;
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
            if (args.Length == 1 && args[0] == "inspect-approved-trial")
            {
                Console.WriteLine(JsonSerializer.Serialize(TrialInterruptionChecks.Inspect(RelaySecrets.DefaultDirectory)));
                return 0;
            }
            // No default activation. No app startup hook, no key probing in ordinary WPF runs.
            if (args.Length != 1 || args[0] is not ("serve-desktop-trial" or "test-recording-trial" or "serve-approved-trial" or "serve-chat-trial" or "test-chat-trial" or "test-approved-trial" or "test-interruption-approved-trial"))
            {
                Console.WriteLine("configure-key | inspect-approved-trial | serve-approved-trial | serve-chat-trial | serve-desktop-trial | test-recording-trial | test-chat-trial | test-approved-trial | test-interruption-approved-trial");
                return 2;
            }
            if (DateTimeOffset.UtcNow >= LiveTrial.ExpiresAt) throw new InvalidOperationException();
            string directory = RelaySecrets.DefaultDirectory;
            var secrets = new RelaySecrets(directory);
            if (args[0] == "test-interruption-approved-trial")
            {
                var checks = await TrialInterruptionChecks.RunAsync(directory, secrets.ReadKey);
                return checks.Length == 2 && checks.All(x => x.Passed) ? 0 : 1;
            }
            if(args[0]=="test-recording-trial")return await RecordingTrialChecks.RunAsync(directory,secrets.ReadClientToken());
            if (args[0] is "serve-approved-trial" or "serve-chat-trial" or "serve-desktop-trial")
            {
                secrets.ReadKey(); // Fail before opening a listener when key storage is unavailable.
                string token = secrets.EnsureClientToken();
                using var http = OpenAiTextProvider.CreateHttpClient();
                bool tasks = args[0] != "serve-approved-trial";
                await using var host = RelayHost.Build(directory, token, new OpenAiTextProvider(http, secrets.ReadKey, tasks), allowChatTasks: tasks,
                    recordingProvider:args[0]=="serve-desktop-trial"?new OpenAiRecordingProvider(http,secrets.ReadKey):null);
                Console.WriteLine("로컬 승인 시험 중계: 127.0.0.1:47831 · 채팅 최대 10건/$0.10"+
                    (args[0]=="serve-desktop-trial"?" · 별도 T13 최대 10건/$0.10":"")+" · 본문 로그 없음");
                await host.RunAsync();
                return 0;
            }

            if (args[0] == "test-chat-trial") return await ChatTrialChecks.RunAsync(directory, secrets.ReadClientToken());

            // Fixed three-case harness. Re-running consumes the same durable grant; never resets it.
            using var client = new LocalAiRelayClient(new Uri("http://127.0.0.1:47831/"), secrets.ReadClientToken(),
                new LocalAiResultStore(Path.Combine(directory, "..", "AiClient", "trial-results.db")));
            await client.PruneAsync();
            bool success = true;
            foreach (var fixture in new[] { ("chat.answer", LiveTrial.Chat), ("schedule.draft", LiveTrial.ExactSchedule),
                         ("schedule.draft", LiveTrial.AmbiguousSchedule) })
            {
                var now = DateTimeOffset.UtcNow;
                var request = new AiRequest(AiRequestIds.Create(now), fixture.Item1, 1, fixture.Item2, now,
                    "Asia/Seoul", now.AddSeconds(60), Mode: "live", MaxOutputTokens: 500);
                var result = await client.SendAsync(request);
                bool valid = fixture.Item1 == "chat.answer" ? result.Status == AiStatus.Answer :
                    fixture.Item2 == LiveTrial.ExactSchedule ? result.Status == AiStatus.Draft &&
                        result.Draft?.Start == new DateTimeOffset(2026, 10, 22, 15, 30, 0, TimeSpan.FromHours(9)) &&
                        result.Draft?.End == new DateTimeOffset(2026, 10, 22, 16, 0, 0, TimeSpan.FromHours(9)) :
                        result.Status == AiStatus.NeedsInput;
                Console.WriteLine(JsonSerializer.Serialize(new { request.RequestId, result.Status, result.ErrorCode,
                    result.Usage, result.ReservedMicroUsd, result.SettledMicroUsd, result.CostBasis, result.ProviderRequestId, qualityPass = valid }));
                success &= valid;
                if (!valid) break; // Stop at first uncertain outcome; no retry or model fallback.
            }
            return success ? 0 : 1;
        }
        catch
        {
            Console.Error.WriteLine("중계를 시작/완료하지 못했습니다. 키 저장·중계 실행·원장·시험 만료를 확인하세요. 자동 재시도하지 않습니다.");
            return 1; // Never print credential/HTTP/provider exception details.
        }
    }
}
