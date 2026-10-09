using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Services;
using Microsoft.Data.Sqlite;

internal static class AiServiceTests
{
    private static readonly MockAccess Access = new("test-team");
    private static DateTimeOffset Epoch => new(2026, 10, 9, 12, 0, 0, TimeSpan.FromHours(9));
    private static AiRequest Request(DateTimeOffset now, string text = "합성 입력", string operation = "chat.answer") =>
        new(AiRequestIds.Create(now), operation, 1, text, now, "Asia/Seoul", now.AddMinutes(1));

    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-AiTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await BasicAsync(root);
            await BudgetsAsync(root);
            await FailureAsync(root);
            await ProcessRestartAsync(root);
            await RetentionAsync(root);
        }
        finally
        {
            string full = Path.GetFullPath(root);
            if (!full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(full).StartsWith("DesktopAgent-AiTests-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe test cleanup path.");
            Directory.Delete(full, recursive: true);
        }
    }

    private static async Task BasicAsync(string root)
    {
        var ledger = new MockUsageLedger(Path.Combine(root, "basic.db"));
        var policy = new MockPolicy();
        var provider = new ProbeProvider();
        var service = new MockAiService(ledger, provider, clock: () => Epoch);
        var request = Request(Epoch);
        var answer = await service.SendAsync(Access, request);
        Check(answer.Status == AiStatus.Answer && answer.CostBasis == "simulated" && !answer.IsExecutionSuccess,
            "answer is simulated, never execution success");
        Check(answer.ReservedMicroUsd == 4800 && answer.SettledMicroUsd == 104, "maximum reserve then actual usage settlement");
        var again = await service.SendAsync(Access, request);
        Check(again.Status == AiStatus.ResultUnavailable && provider.Calls == 1, "settled duplicate cannot resend or replay server body");
        var conflict = await service.SendAsync(Access, request with { SelectedText = "다른 합성 입력" });
        Check(conflict.ErrorCode == "request_conflict", "same ID different body rejected");
        Check((await service.SendAsync(Access, request with { InputVersion = 2 })).ErrorCode == "request_conflict", "input version bound to ID");
        Check((await service.SendAsync(new MockAccess("other-team"), request)).ErrorCode == "request_conflict", "ID bound to trusted mock team");

        var exact = await service.SendAsync(Access, Request(Epoch, FixedMockAiProvider.ExactSchedule, "schedule.draft"));
        var vague = await service.SendAsync(Access, Request(Epoch, "금요일쯤 미팅", "schedule.draft"));
        Check(exact.Status == AiStatus.Draft && exact.Draft?.Start?.Hour == 15 && !exact.IsExecutionSuccess,
            "exact fixture produces draft only");
        Check(vague.Status == AiStatus.NeedsInput && vague.Draft?.MissingFields.Length == 2, "ambiguous fixture asks for input");
        int sent = provider.Calls;
        foreach (var invalid in new[] {
            Request(Epoch) with { Mode = "live" }, Request(Epoch) with { Operation = "audio.transcribe" },
            Request(Epoch) with { Operation = "search" }, Request(Epoch) with { ConsentScopeId = "personal-files" },
            Request(Epoch) with { SelectedText = new string('가', 8000) }, Request(Epoch) with { MaxOutputTokens = 1001 },
            Request(Epoch) with { ContractVersion = 2 }, Request(Epoch) with { TimeZone = "UTC" },
            Request(Epoch) with { Deadline = Epoch }, Request(Epoch) with { RequestId = "bad" },
            Request(Epoch) with { RequestId = AiRequestIds.Create(Epoch.AddDays(-90)) } })
            Check((await service.SendAsync(Access, invalid)).Status == AiStatus.Rejected, "invalid/scope/expired request rejected");
        Check((await service.SendAsync(new MockAccess("test-team", false), Request(Epoch))).ErrorCode == "access_denied",
            "mock access denied before provider");
        Check(provider.Calls == sent, "all policy denials send zero requests");
        var noPrice = new MockAiService(ledger, provider, new MockPolicy(InputMicroUsdPerToken: null), () => Epoch);
        Check((await noPrice.SendAsync(Access, Request(Epoch))).ErrorCode == "policy_unavailable", "missing price fails closed");
        var differentPolicy = new MockAiService(ledger, provider, new MockPolicy(DayLimit: 500_000), () => Epoch);
        Check((await differentPolicy.SendAsync(Access, Request(Epoch))).ErrorCode == "ledger_unavailable", "inconsistent host policy fails closed");
        string metadata = string.Join("\n", ledger.Read(policy, Epoch).Select(e => System.Text.Json.JsonSerializer.Serialize(e,
            new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
        Check(!metadata.Contains("합성 입력") && !metadata.Contains("합성 시험 답변") && !metadata.Contains("합성 회의"),
            "service ledger contains no request/answer/draft body");
    }

    private static async Task BudgetsAsync(string root)
    {
        var policy = new MockPolicy(RequestLimit: 8000, DayLimit: 10_000, MonthLimit: 10_000,
            InputMicroUsdPerToken: 1m, OutputMicroUsdPerToken: 0m);
        string path = Path.Combine(root, "concurrent.db");
        var ledger = new MockUsageLedger(path);
        var gate = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new ProbeProvider((r, ct) => gate.Task);
        var firstService = new MockAiService(ledger, provider, policy, () => Epoch);
        var secondService = new MockAiService(new MockUsageLedger(path), provider, policy, () => Epoch);
        var request = Request(Epoch);
        var first = firstService.SendAsync(Access, request);
        await WaitUntil(() => provider.Calls == 1);
        var duplicate = await secondService.SendAsync(Access, request);
        Check(duplicate.Status == AiStatus.PendingSettlement && provider.Calls == 1, "concurrent duplicate calls provider once across instances");
        var denied = await secondService.SendAsync(new MockAccess("second-team"), Request(Epoch));
        Check(denied.ErrorCode == "budget_exceeded" && provider.Calls == 1, "$0.01 balance blocks second $0.008 reservation across team labels");
        var snapshot = ledger.Snapshot(policy, Epoch);
        Check(snapshot.DayMicroUsd == 8000 && snapshot.Warn80Percent, "pending costs count toward 80 percent warning");
        gate.SetResult(Reply(8000, 0));
        await first;
        Check(ledger.Snapshot(policy, Epoch).DayMicroUsd == 8000, "settled usage replaces reservation");

        var raceLedger = new MockUsageLedger(Path.Combine(root, "race.db"));
        var release = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var racer = new ProbeProvider((r, ct) => release.Task);
        var raceA = new MockAiService(raceLedger, racer, policy, () => Epoch);
        var raceB = new MockAiService(new MockUsageLedger(Path.Combine(root, "race.db")), racer, policy, () => Epoch);
        var a = Task.Run(() => raceA.SendAsync(Access, Request(Epoch)));
        var b = Task.Run(() => raceB.SendAsync(Access, Request(Epoch)));
        var rejected = await (await Task.WhenAny(a, b).WaitAsync(TimeSpan.FromSeconds(5)));
        release.SetResult(Reply(8000, 0));
        var raced = await Task.WhenAll(a, b);
        Check(rejected.ErrorCode == "budget_exceeded" && raced.Count(r => r.Status == AiStatus.Answer) == 1 && racer.Calls == 1,
            "simultaneous distinct requests atomically share remaining budget");

        var exactPolicy = policy with { DayLimit = 8000, MonthLimit = 8000 };
        var exactLedger = new MockUsageLedger(Path.Combine(root, "exact.db"));
        var exactProvider = new ProbeProvider((r, ct) => Task.FromResult(Reply(8000, 0)));
        var exactService = new MockAiService(exactLedger, exactProvider, exactPolicy, () => Epoch);
        Check((await exactService.SendAsync(Access, Request(Epoch))).Status == AiStatus.Answer, "exact budget boundary allowed");
        Check((await exactService.SendAsync(Access, Request(Epoch))).ErrorCode == "budget_exceeded", "above exact limit rejected");
        var nextDay = Epoch.AddDays(1);
        var dayService = new MockAiService(exactLedger, exactProvider, exactPolicy, () => nextDay);
        Check((await dayService.SendAsync(Access, Request(nextDay))).ErrorCode == "budget_exceeded", "month cap survives day reset");
        nextDay = Epoch.AddMonths(1);
        Check((await dayService.SendAsync(Access, Request(nextDay))).Status == AiStatus.Answer, "new month permits new budget");
        var perRequest = new MockAiService(new MockUsageLedger(Path.Combine(root, "request-limit.db")), exactProvider,
            policy with { RequestLimit = 7999 }, () => Epoch);
        Check((await perRequest.SendAsync(Access, Request(Epoch))).ErrorCode == "budget_exceeded", "per-request maximum enforced");

        // Start at Seoul month-end; late usage belongs to its original reservation period.
        var now = new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.FromHours(9));
        var periodLedger = new MockUsageLedger(Path.Combine(root, "period.db"));
        var late = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var periodProvider = new ProbeProvider((r, ct) => late.Task);
        var periodService = new MockAiService(periodLedger, periodProvider, policy, () => now);
        var pending = periodService.SendAsync(Access, Request(now));
        await WaitUntil(() => periodProvider.Calls == 1);
        now = now.AddSeconds(2);
        Check(periodLedger.Snapshot(policy, now).MonthMicroUsd == 0, "Seoul month/day boundary starts new period");
        late.SetResult(Reply(8000, 0));
        await pending;
        Check(periodLedger.Read(policy, now).Single().Month == "2026-10" &&
            periodLedger.Snapshot(policy, now.AddDays(-1)).MonthMicroUsd == 8000, "late settlement retained in original period");
    }

    private static async Task FailureAsync(string root)
    {
        var policy = new MockPolicy();
        var ledger = new MockUsageLedger(Path.Combine(root, "failures.db"));
        var provider = new ProbeProvider((r, ct) => throw new AiNotSentException());
        var service = new MockAiService(ledger, provider, clock: () => Epoch);
        var r = Request(Epoch);
        Check((await service.SendAsync(Access, r)).Status == AiStatus.NotSent, "known unsent releases reservation");
        Check((await service.SendAsync(Access, r)).Status == AiStatus.NotSent && provider.Calls == 2, "explicit safe retry allowed once");
        Check((await service.SendAsync(Access, r)).Status == AiStatus.ResultUnavailable && provider.Calls == 2, "safe retry bounded, no automatic retries");
        Check(ledger.Snapshot(policy, Epoch).DayMicroUsd == 0, "known unsent has zero simulated usage");

        var uncertain = new ProbeProvider((request, ct) => throw new IOException("synthetic secret must not be returned"));
        var broken = new MockAiService(ledger, uncertain, clock: () => Epoch);
        var unknownRequest = Request(Epoch);
        var unknown = await broken.SendAsync(Access, unknownRequest);
        Check(unknown.Status == AiStatus.PendingSettlement && unknown.ErrorCode == "provider_outcome_unknown", "provider exception sanitized and reservation retained");
        var restarted = new MockAiService(new MockUsageLedger(Path.Combine(root, "failures.db")), uncertain, clock: () => Epoch);
        Check((await restarted.SendAsync(Access, unknownRequest)).Status == AiStatus.PendingSettlement && uncertain.Calls == 1,
            "restart restores unknown reservation and never resends");

        var late = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateProvider = new ProbeProvider((request, ct) => late.Task);
        var lateService = new MockAiService(ledger, lateProvider, clock: () => Epoch);
        var timeoutRequest = Request(Epoch) with { Deadline = Epoch.AddMilliseconds(100) };
        var timeout = await lateService.SendAsync(Access, timeoutRequest);
        Check(timeout.Status == AiStatus.PendingSettlement && timeout.ErrorCode == "timeout_unknown", "deadline returns without waiting for ignoring provider");
        late.SetResult(Reply());
        await lateService.WaitForObservedRequestsAsync();
        Check(ledger.Read(policy, Epoch).Single(e => e.RequestId == timeoutRequest.RequestId).SettledMicroUsd == 104,
            "usage arriving after timeout settles");

        var cancelledReply = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledProvider = new ProbeProvider((request, ct) => cancelledReply.Task);
        var cancelledService = new MockAiService(ledger, cancelledProvider, clock: () => Epoch);
        using var cancel = new CancellationTokenSource();
        var cancelRequest = Request(Epoch);
        var active = cancelledService.SendAsync(Access, cancelRequest, cancel.Token);
        await WaitUntil(() => cancelledProvider.Calls == 1);
        cancel.Cancel();
        var cancelled = await active;
        Check(cancelled.Status == AiStatus.Cancelled && cancelled.Answer == null && cancelled.Draft == null, "cancellation hides results, keeps accounting pending");
        cancelledReply.SetResult(Reply());
        await cancelledService.WaitForObservedRequestsAsync();
        Check(ledger.Read(policy, Epoch).Single(e => e.RequestId == cancelRequest.RequestId).SettledMicroUsd == 104,
            "usage after cancellation still charged in simulation");
        int sent = cancelledProvider.Calls;
        Check((await cancelledService.SendAsync(Access, Request(Epoch), cancel.Token)).Status == AiStatus.Cancelled &&
            cancelledProvider.Calls == sent, "pre-cancel sends nothing");

        foreach (var badUsage in new[] { new AiUsage(-1, 0), new AiUsage(8001, 0), new AiUsage(1, 1001),
            new AiUsage(1, 1, 1), new AiUsage(1, 1, SearchCalls: 1) })
        {
            var invalid = new MockAiService(ledger, new ProbeProvider((request, ct) => Task.FromResult(Reply() with { Usage = badUsage })), clock: () => Epoch);
            Check((await invalid.SendAsync(Access, Request(Epoch))).ErrorCode == "invalid_usage", "invalid/unapproved usage retains reservation");
        }
        var badOutput = new MockAiService(ledger, new ProbeProvider((request, ct) => Task.FromResult(Reply() with { Status = AiStatus.Draft })), clock: () => Epoch);
        var badResult = await badOutput.SendAsync(Access, Request(Epoch));
        Check(badResult.ErrorCode == "invalid_output" && badResult.Answer == null && badResult.SettledMicroUsd == 104,
            "invalid output rejected but legitimate usage settled");

        string corruptPath = Path.Combine(root, "corrupt.db");
        var corruptLedger = new MockUsageLedger(corruptPath);
        File.WriteAllText(corruptPath, "not a database");
        var corruptProvider = new ProbeProvider();
        var corruptService = new MockAiService(corruptLedger, corruptProvider, clock: () => Epoch);
        Check((await corruptService.SendAsync(Access, Request(Epoch))).ErrorCode == "ledger_unavailable" && corruptProvider.Calls == 0,
            "corrupt ledger fails closed without provider call");

        string writePath = Path.Combine(root, "write-failure.db");
        var writeLedger = new MockUsageLedger(writePath);
        var writeGate = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeProvider = new ProbeProvider((request, ct) => writeGate.Task);
        var writeService = new MockAiService(writeLedger, writeProvider, clock: () => Epoch);
        var writing = writeService.SendAsync(Access, Request(Epoch));
        await WaitUntil(() => writeProvider.Calls == 1);
        using (var db = new SqliteConnection("Data Source=" + writePath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER reject_settlement BEFORE DELETE ON mock_ai_usage BEGIN SELECT RAISE(ABORT,'test failure'); END";
            cmd.ExecuteNonQuery();
            writeGate.SetResult(Reply());
            var failed = await writing;
            Check(failed.ErrorCode == "settlement_write_failed" && failed.Answer == null, "settlement storage failure cannot show successful result");
            cmd.CommandText = "DROP TRIGGER reject_settlement";
            cmd.ExecuteNonQuery();
        }
        Check(writeLedger.Read(policy, Epoch).Single().CommittedMicroUsd == 4800, "failed settlement transaction preserves reservation");
    }

    public static int CrashAfterReservation(string path, string requestId)
    {
        var service = new MockAiService(new MockUsageLedger(path), new ProbeProvider((r, ct) =>
        {
            Environment.Exit(73);
            throw new Exception("unreachable");
        }), clock: () => Epoch);
        service.SendAsync(Access, Request(Epoch) with { RequestId = requestId }).GetAwaiter().GetResult();
        return 74;
    }

    private static async Task ProcessRestartAsync(string root)
    {
        string path = Path.Combine(root, "process-restart.db");
        var request = Request(Epoch);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--ai-crash");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(request.RequestId);
        using (var process = Process.Start(start)!)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(); throw; }
            Check(process.ExitCode == 73, "separate process exits during provider execution");
        }
        var ledger = new MockUsageLedger(path);
        var provider = new ProbeProvider();
        var service = new MockAiService(ledger, provider, clock: () => Epoch);
        Check((await service.SendAsync(Access, request)).Status == AiStatus.PendingSettlement && provider.Calls == 0 &&
            ledger.Snapshot(new MockPolicy(), Epoch).DayMicroUsd == 4800, "durable reservation survives real process exit without replay");
    }

    private static async Task RetentionAsync(string root)
    {
        var ledger = new MockUsageLedger(Path.Combine(root, "retention-ledger.db"));
        var provider = new ProbeProvider();
        var now = Epoch;
        var service = new MockAiService(ledger, provider, clock: () => now);
        var request = Request(now);
        var result = await service.SendAsync(Access, request);
        string localPath = Path.Combine(root, "client-results.db");
        var store = new LocalAiResultStore(localPath);
        store.Save(result, now);
        store.Save(result, now.AddDays(29));
        Check(new LocalAiResultStore(localPath).Read(request.RequestId, now.AddDays(29))?.Answer == result.Answer,
            "client result replay survives restart");
        string recording = Path.Combine(root, "synthetic-recording.txt");
        File.WriteAllText(recording, "unrelated recording/export sentinel");
        using (var db = new SqliteConnection("Data Source=" + localPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TABLE confirmed_events(id INTEGER); INSERT INTO confirmed_events VALUES(1)";
            cmd.ExecuteNonQuery();
        }
        Check(store.Read(request.RequestId, now.AddDays(30)) == null, "30-day result expiry cannot be extended by duplicate save/read");
        using (var db = new SqliteConnection("Data Source=" + localPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM confirmed_events";
            Check((long)cmd.ExecuteScalar()! == 1 && File.Exists(recording), "retention leaves confirmed data and recording/export alone");
        }
        Check(ledger.Read(new MockPolicy(), now.AddDays(30)).Length == 1, "result expiry does not remove usage ledger");
        var other = await service.SendAsync(Access, Request(now));
        store.Save(other, now);
        store.Delete(other.RequestId);
        Check(store.Read(other.RequestId, now) == null, "explicit result deletion");
        now = now.AddDays(90);
        Check(ledger.Read(new MockPolicy(), now).Length == 0, "90-day ledger metadata expiry");
        Check((await service.SendAsync(Access, request with { Deadline = now.AddMinutes(1) })).ErrorCode == "request_expired_or_invalid" && provider.Calls == 2,
            "expired ID cannot resurrect after ledger pruning");
    }

    private static MockReply Reply(int input = 100, int output = 40) =>
        new(AiStatus.Answer, "합성 시험 답변입니다.", null, new AiUsage(input, output), "mock-reply");
    private sealed class ProbeProvider : IMockAiProvider
    {
        private readonly Func<AiRequest, CancellationToken, Task<MockReply>> send;
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public ProbeProvider(Func<AiRequest, CancellationToken, Task<MockReply>>? send = null) =>
            this.send = send ?? new FixedMockAiProvider().SendAsync;
        public Task<MockReply> SendAsync(AiRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return send(request, cancellationToken);
        }
    }
    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new Exception("Provider observation timed out.");
            await Task.Delay(5);
        }
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL AI: " + message);
        Console.WriteLine("PASS AI: " + message);
    }
}
