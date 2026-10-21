using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.AiRelay;
using DesktopAgent.Common.Services;

internal static class AiRelayTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UtcNow.AddMinutes(-1);
    private const string Token = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
    private static AiRequest Request(string operation = "chat.answer", string? text = null) =>
        new(AiRequestIds.Create(Epoch), operation, 1, text ?? LiveTrial.Chat, Epoch, "Asia/Seoul", Epoch.AddMinutes(1), Mode: "live");

    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-AiRelayTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Secrets(root);
            await FirstConnectionAsync(root);
            KeyDialog();
            await ProviderAsync(root);
            await HttpBoundaryAsync(root);
            await ConcurrencyAsync(root);
            await TrialBudgetAsync(root);
            await InterruptionDiagnosticsAsync(root);
        }
        finally
        {
            if (!Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(root).StartsWith("DesktopAgent-AiRelayTests-", StringComparison.Ordinal)) throw new Exception("Unsafe test cleanup.");
            Directory.Delete(root, true);
        }
    }

    private static async Task InterruptionDiagnosticsAsync(string root)
    {
        string directory = Path.Combine(root, "diagnostics");
        var checks = await TrialInterruptionChecks.RunAsync(directory, () => "sk-synthetic-only",
            mode => new TrialFaultHandler(new DiagnosticTransport(mode), mode));
        Check(checks.Length == 2 && checks.All(x => x.Passed), "interruption harness exercises upload cancellation and response loss using provider model");
        var rows = new LiveUsageLedger(Path.Combine(directory, "live-usage.db")).Read(LiveTrial.Policy, DateTimeOffset.UtcNow);
        Check(rows.Length == 2 && rows.Sum(x => x.CommittedMicroUsd) == 8000 && rows.All(x => x.SettledMicroUsd == null),
            "interruption diagnostics retain both unknown reservations without inventing zero cost");
        string report = JsonSerializer.Serialize(TrialInterruptionChecks.Inspect(directory));
        Check(report.Contains("\"remainingAttempts\":8") && !report.Contains("sk-synthetic") && !report.Contains(LiveTrial.ExactSchedule),
            "restart inspection reports remaining grant without keys or input text");
        using var lease = new FileStream(Path.Combine(directory, "relay.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        bool blocked = false;
        try { await TrialInterruptionChecks.RunAsync(directory, () => throw new Exception("Must not read key")); }
        catch (IOException) { blocked = true; }
        Check(blocked, "diagnostic runner cannot bypass a running relay authority lock");
    }

    private sealed class DiagnosticTransport(TrialFaultMode mode) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await request.Content!.CopyToAsync(Stream.Null, ct);
            if (mode == TrialFaultMode.CancelAfterUpload) await Task.Delay(Timeout.Infinite, ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("unused synthetic provider body") };
        }
    }

    private static void Secrets(string root)
    {
        var secrets = new RelaySecrets(root);
        secrets.Write("openai-key.dpapi", "sk-synthetic-credential-never-real");
        Check(secrets.ReadKey() == "sk-synthetic-credential-never-real", "DPAPI roundtrip under current Windows user");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "openai-key.dpapi"))).Contains("synthetic"), "key is not stored as plaintext");
        string token = secrets.EnsureClientToken();
        Check(token.Length == 64 && secrets.EnsureClientToken() == token && token != secrets.ReadKey(), "relay token is separate and durable");
        File.WriteAllBytes(Path.Combine(root, "openai-key.dpapi"), new byte[] { 1, 2, 3 });
        bool rejected = false;
        try { secrets.ReadKey(); } catch (System.Security.Cryptography.CryptographicException) { rejected = true; }
        Check(rejected, "corrupt protected key fails closed");
    }

    private static async Task FirstConnectionAsync(string root)
    {
        string directory = Path.Combine(root, "first-key");
        var secrets = new RelaySecrets(directory);
        secrets.SaveKey("sk-synthetic-first-setup-only");
        string initial = secrets.ReadClientToken();
        Check(initial.Length == 64 && secrets.ReadKey() == "sk-synthetic-first-setup-only",
            "first key setup persists both encrypted provider key and local authentication");
        byte[] original = File.ReadAllBytes(Path.Combine(directory, "client-token.dpapi"));
        secrets.SaveKey("sk-synthetic-replacement-only");
        Check(secrets.ReadClientToken() == initial && original.SequenceEqual(File.ReadAllBytes(Path.Combine(directory, "client-token.dpapi"))),
            "replacing provider key preserves the existing relay authentication");

        string legacy = Path.Combine(root, "key-only-upgrade");
        var oldSecrets = new RelaySecrets(legacy);
        oldSecrets.Write("openai-key.dpapi", "sk-synthetic-existing-key-only");
        byte[] key = File.ReadAllBytes(Path.Combine(legacy, "openai-key.dpapi"));
        string appToken = LocalAiRelayToken.Ensure(legacy);
        Check(appToken == oldSecrets.EnsureClientToken() && key.SequenceEqual(File.ReadAllBytes(Path.Combine(legacy, "openai-key.dpapi"))),
            "app first connection repairs older key-only setup without replacing or reading the provider key");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(legacy, "client-token.dpapi"))).Contains(appToken),
            "new local authentication is protected with Windows DPAPI");

        var provider = new Probe();
        await using (var host = RelayHost.Build(legacy, oldSecrets.EnsureClientToken(), provider, 0, () => Epoch))
        {
            await host.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", appToken);
            using var response = await client.GetAsync("v1/usage");
            Check(response.IsSuccessStatusCode && provider.Calls == 0,
                "repaired first connection authenticates against real loopback without a provider request");
            await host.StopAsync();
        }

        string concurrent = Path.Combine(root, "first-connection-race");
        string[] tokens = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => LocalAiRelayToken.Ensure(concurrent))));
        Check(tokens.Distinct().Count() == 1 && !Directory.EnumerateFiles(concurrent, "*.tmp").Any(),
            "concurrent first connections publish one durable token and clean temporary files");

        string tokenPath = Path.Combine(legacy, "client-token.dpapi");
        byte[] damaged = [1, 2, 3];
        File.WriteAllBytes(tokenPath, damaged);
        bool rejected = false;
        try { LocalAiRelayToken.Ensure(legacy); } catch (System.Security.Cryptography.CryptographicException) { rejected = true; }
        Check(rejected && damaged.SequenceEqual(File.ReadAllBytes(tokenPath)),
            "corrupt existing authentication is rejected without silently replacing it");
    }

    private static void KeyDialog()
    {
        Exception? failure = null;
        Action checkDialog = () =>
        {
            try
            {
                string? saved = null;
                var window = KeySetup.CreateWindow(value => saved = value);
                window.Show();
                window.UpdateLayout();
                var panel = (System.Windows.Controls.StackPanel)window.Content;
                var password = panel.Children.OfType<System.Windows.Controls.PasswordBox>().Single();
                var buttons = panel.Children.OfType<System.Windows.Controls.StackPanel>().Single();
                var save = buttons.Children.OfType<System.Windows.Controls.Button>().Single(x => x.Name == "SaveApiKey");
                password.Password = "x";
                save.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(saved == null && password.IsEnabled, "actual key dialog rejects incomplete input without saving");
                password.Password = "  sk-synthetic-dialog-credential  ";
                save.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(saved == "sk-synthetic-dialog-credential" && password.Password.Length == 0 && !save.IsEnabled,
                    "actual key dialog trims pasted whitespace, saves once, clears masked input");
                Check(Math.Abs(window.ActualWidth - 490) < 2 && window.ActualHeight > 200 && window.ActualHeight < 600,
                    $"actual WPF key dialog lays out Korean instructions and controls ({window.ActualWidth:F1}x{window.ActualHeight:F1})");
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
        };
        if (System.Windows.Application.Current is { } application)
        {
            application.Dispatcher.Invoke(checkDialog);
            if (failure != null) throw failure;
            return;
        }
        var thread = new Thread(() => checkDialog());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
    }

    private static string ProviderBody(string output, string status = "completed", object? usage = null) => JsonSerializer.Serialize(new
    {
        id = "resp_synthetic", status, usage = usage ?? new { input_tokens = 100, output_tokens = 40 },
        output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = output } } } }
    });

    private static async Task ProviderAsync(string root)
    {
        var handler = new Handler(message =>
        {
            Check(message.RequestUri!.AbsoluteUri == "https://api.openai.com/v1/responses", "provider endpoint is fixed HTTPS OpenAI");
            Check(message.Headers.Authorization?.Parameter == "sk-synthetic-only", "only provider HTTP gets billing credential");
            string body = message.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using var json = JsonDocument.Parse(body);
            var b = json.RootElement;
            Check(!b.GetProperty("store").GetBoolean() && !b.GetProperty("background").GetBoolean() && !b.GetProperty("stream").GetBoolean(), "store/background/stream disabled");
            Check(b.GetProperty("model").GetString() == LiveTrial.Model && b.GetProperty("tools").GetArrayLength() == 0, "approved model only and tools empty");
            Check(!body.Contains("sk-synthetic") && !body.Contains("previous_response_id"), "body has no credential or conversation linkage");
            return new(HttpStatusCode.OK) { Content = new StringContent(ProviderBody("합성 답변")) };
        });
        using var http = new HttpClient(handler);
        var provider = new OpenAiTextProvider(http, () => "sk-synthetic-only");
        var ledger = new LiveUsageLedger(Path.Combine(root, "provider.db"));
        var service = new LiveAiService(ledger, provider, () => Epoch);
        var result = await service.SendAsync(new MockAccess("team"), Request());
        Check(result.Status == AiStatus.Answer && result.SettledMicroUsd == 104 && !result.IsExecutionSuccess,
            "live adapter settles measured usage without claiming execution");
        Check(result.CostBasis == "provider_usage_estimate" && ledger.Read(LiveTrial.Policy, Epoch).Single().CostBasis == result.CostBasis,
            "real usage estimates and simulated cost remain distinct");
        var denied = await service.SendAsync(new MockAccess("team"), Request(text: "개인자료 예시"));
        Check(denied.ErrorCode == "synthetic_fixture_required" && handler.Calls == 1, "scope label alone cannot authorize arbitrary content");
        Check((await service.SendAsync(new MockAccess("team"), Request() with { Mode = "mock" })).ErrorCode == "scope_denied", "live route rejects mock mode");
        var expired = new LiveAiService(ledger, provider, () => LiveTrial.ExpiresAt);
        Check((await expired.SendAsync(new MockAccess("team"), Request())).Status == AiStatus.Rejected && handler.Calls == 1, "trial expiry blocks send before accounting retention can reset it");

        string draft = """{"title":"합성 회의","start":"2026-10-22T15:30:00+09:00","end":"2026-10-22T16:00:00+09:00","missingFields":[]}""";
        var scheduleHandler = new Handler(message =>
        {
            using var body = JsonDocument.Parse(message.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Check(body.RootElement.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean(), "schedule requests use strict JSON schema");
            return new(HttpStatusCode.OK) { Content = new StringContent(ProviderBody(draft)) };
        });
        using var scheduleHttp = new HttpClient(scheduleHandler);
        var scheduleService = new LiveAiService(new LiveUsageLedger(Path.Combine(root, "schedule.db")), new OpenAiTextProvider(scheduleHttp, () => "sk-synthetic-only"), () => Epoch);
        var exact = await scheduleService.SendAsync(new MockAccess("team"), Request("schedule.draft", LiveTrial.ExactSchedule));
        Check(exact.Status == AiStatus.Draft && exact.Draft?.Start?.Hour == 15 && exact.Draft?.SourceRef == exact.RequestId, "strict draft parsed with server-owned source and timezone");
        draft = """{"title":"합성 회의","start":null,"end":null,"missingFields":["start","end"]}""";
        Check((await scheduleService.SendAsync(new MockAccess("team"), Request("schedule.draft", LiveTrial.AmbiguousSchedule))).Status == AiStatus.NeedsInput, "ambiguous synthetic schedule asks for missing input");
        draft = """{"title":"합성 회의","start":"2026-10-22T15:30:00","end":"2026-10-22T16:00:00","missingFields":[]}""";
        var bad = await scheduleService.SendAsync(new MockAccess("team"), Request("schedule.draft", LiveTrial.ExactSchedule));
        Check(bad.ErrorCode == "invalid_output" && bad.SettledMicroUsd == 104, "ambiguous output timezone rejected after billable usage settlement");

        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError, HttpStatusCode.Redirect })
        {
            var errors = new Handler(_ => new(code) { Content = new StringContent("sensitive provider error") });
            using var errorHttp = new HttpClient(errors);
            var errorLedger = new LiveUsageLedger(Path.Combine(root, "http-" + (int)code + ".db"));
            var errorService = new LiveAiService(errorLedger, new OpenAiTextProvider(errorHttp, () => "sk-synthetic-only"), () => Epoch);
            var request = Request();
            var failure = await errorService.SendAsync(new MockAccess("team"), request);
            await errorService.SendAsync(new MockAccess("team"), request);
            Check(failure.Status == AiStatus.PendingSettlement && failure.Answer == null && errors.Calls == 1 &&
                errorLedger.Read(LiveTrial.Policy, Epoch).Single().CommittedMicroUsd == 4800, "HTTP " + (int)code + " reserves cost, redacts body, never retries");
        }
        foreach (string body in new[] { "{}", new string('x', 65_537), ProviderBody("", "incomplete"), ProviderBody("", usage: new { input_tokens = -1, output_tokens = 1 }) })
        {
            var invalid = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(body) });
            using var invalidHttp = new HttpClient(invalid);
            var invalidService = new LiveAiService(new LiveUsageLedger(Path.Combine(root, Guid.NewGuid() + ".db")),
                new OpenAiTextProvider(invalidHttp, () => "sk-synthetic-only"), () => Epoch);
            var invalidResult = await invalidService.SendAsync(new MockAccess("team"), Request());
            Check(invalidResult.Answer == null && invalidResult.Status is AiStatus.PendingSettlement or AiStatus.Rejected, "missing/oversized/incomplete/invalid provider output cannot claim success");
        }
        int before = handler.Calls;
        var noKey = new LiveAiService(new LiveUsageLedger(Path.Combine(root, "no-key.db")), new OpenAiTextProvider(http, () => throw new IOException()), () => Epoch);
        Check((await noKey.SendAsync(new MockAccess("team"), Request())).Status == AiStatus.NotSent && handler.Calls == before, "key failure is proven not sent and releases reservation");
    }

    private static async Task HttpBoundaryAsync(string root)
    {
        string path = Path.Combine(root, "host");
        var provider = new Probe();
        await using var host = RelayHost.Build(path, Token, provider, 0, () => Epoch);
        await host.StartAsync();
        var uri = new Uri(host.Urls.Single());
        using var raw = new HttpClient { BaseAddress = uri };
        Check((await raw.GetAsync("v1/usage")).StatusCode == HttpStatusCode.Unauthorized, "real loopback requires bearer authentication");
        raw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using (var origin = new HttpRequestMessage(HttpMethod.Get, "v1/usage"))
        {
            origin.Headers.Add("Origin", "https://untrusted.example");
            Check((await raw.SendAsync(origin)).StatusCode == HttpStatusCode.Forbidden, "browser-origin requests rejected even with a token");
        }
        using (var hostHeader = new HttpRequestMessage(HttpMethod.Get, "v1/usage"))
        {
            hostHeader.Headers.Host = "untrusted.example";
            Check((await raw.SendAsync(hostHeader)).StatusCode == HttpStatusCode.Forbidden, "DNS rebinding host rejected");
        }
        Check((await raw.GetAsync("v1/usage")).IsSuccessStatusCode, "authorized body-free usage endpoint works");
        using (var malformed = await raw.PostAsync("v1/requests", new StringContent("{", Encoding.UTF8, "application/json")))
            Check(malformed.StatusCode == HttpStatusCode.BadRequest, "malformed JSON rejected before provider");
        string forged = JsonSerializer.Serialize(Request()).TrimEnd('}') + ",\"TeamId\":\"forged\"}";
        using (var unknown = await raw.PostAsync("v1/requests", new StringContent(forged, Encoding.UTF8, "application/json")))
            Check(unknown.StatusCode == HttpStatusCode.BadRequest && provider.Calls == 0, "client team/policy fields cannot override host authority");
        using (var oversized = await raw.PostAsync("v1/requests", new StringContent(new string('x', 33000), Encoding.UTF8, "application/json")))
            Check(oversized.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, "oversized request rejected before provider");
        // Live client cache uses real now for retention. Epoch remains within the same day.
        var request = Request();
        using var client = new LocalAiRelayClient(uri, Token, new LocalAiResultStore(Path.Combine(root, "client.db")));
        var result = await client.SendAsync(request);
        Check(result.Status == AiStatus.Answer && result.CostBasis == "provider_usage_estimate", "real HTTP client routes through service and records cost basis");
        var replay = await client.SendAsync(request);
        Check(replay.Answer == result.Answer && provider.Calls == 1, "duplicate verified by server replays only the local result");
        Check((await client.SendAsync(request with { InputVersion = 2 })).ErrorCode == "request_conflict" && provider.Calls == 1, "local cached response cannot bypass fingerprint conflicts");
        bool locked = false;
        try { await using var other = RelayHost.Build(path, Token, provider, 0, () => Epoch); }
        catch (IOException) { locked = true; }
        Check(locked, "second process/host cannot own the same authority directory");
        await host.StopAsync();
        await using var restarted = RelayHost.Build(path, Token, provider, 0, () => Epoch);
        await restarted.StartAsync();
        using var restartClient = new LocalAiRelayClient(new Uri(restarted.Urls.Single()), Token, new LocalAiResultStore(Path.Combine(root, "empty-client.db")));
        Check((await restartClient.SendAsync(request)).Status == AiStatus.ResultUnavailable && provider.Calls == 1, "restart never resends a settled request when local result is absent");
        await restarted.StopAsync();
        string database = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(path, "live-usage.db")));
        Check(!database.Contains(LiveTrial.Chat) && !database.Contains("합성 응답") && !database.Contains(Token), "real ledger has no input, answer, or access token");
    }

    private static async Task ConcurrencyAsync(string root)
    {
        string path = Path.Combine(root, "concurrent");
        var gate = new TaskCompletionSource<MockReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Probe { Reply = _ => gate.Task };
        await using var host = RelayHost.Build(path, Token, provider, 0, () => Epoch);
        await host.StartAsync();
        using var raw = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        raw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var request = Request();
        using var cancel = new CancellationTokenSource();
        var pending = raw.PostAsJsonAsync("v1/requests", request, cancel.Token);
        await Until(() => provider.Calls == 1);
        using var duplicate = await raw.PostAsJsonAsync("v1/requests", request);
        var result = await duplicate.Content.ReadFromJsonAsync<AiResult>();
        Check(result?.Status == AiStatus.PendingSettlement && provider.Calls == 1, "concurrent HTTP duplicate calls provider once");
        cancel.Cancel();
        try { using var ignored = await pending; } catch (OperationCanceledException) { }
        gate.SetResult(Reply());
        var ledger = new LiveUsageLedger(Path.Combine(path, "live-usage.db"));
        await Until(() => ledger.Read(LiveTrial.Policy, Epoch).Single().SettledMicroUsd == 104);
        Check(ledger.Read(LiveTrial.Policy, Epoch).Single().SettledMicroUsd == 104, "late usage settles after actual HTTP client cancellation");
        await host.StopAsync();
    }

    private static async Task TrialBudgetAsync(string root)
    {
        string path = Path.Combine(root, "budget.db");
        var provider = new Probe();
        for (int i = 0; i < 10; i++)
        {
            // New service/ledger each send verifies durable, not process-memory, trial accounting.
            var service = new LiveAiService(new LiveUsageLedger(path), provider, () => Epoch);
            Check((await service.SendAsync(new MockAccess("team-" + i), Request())).Status == AiStatus.Answer, "trial send within shared grant " + (i + 1));
        }
        var restarted = new LiveAiService(new LiveUsageLedger(path), provider, () => Epoch);
        Check((await restarted.SendAsync(new MockAccess("different-team"), Request())).ErrorCode == "budget_exceeded" && provider.Calls == 10,
            "eleventh send blocked across restart and changing client team labels");
        var ledger = new LiveUsageLedger(path);
        Check(ledger.Read(LiveTrial.Policy, Epoch).Sum(x => x.CommittedMicroUsd) == 1040 && LiveTrial.Policy.TotalLimit == 100_000,
            "trial total and USD 0.10 hard ceiling recorded separately from team period limits");
        bool refused = false;
        try { ledger.Read(LiveTrial.Policy with { TotalRequestLimit = null }, Epoch); } catch (InvalidOperationException) { refused = true; }
        Check(refused, "changing frozen policy cannot reopen trial budget");
    }

    private static MockReply Reply() => new(AiStatus.Answer, "합성 응답", null, new(100, 40), "resp_synthetic");
    private sealed class Probe : IAiProvider
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Func<CancellationToken, Task<MockReply>> Reply { get; init; } = _ => Task.FromResult(AiRelayTests.Reply());
        public Task<MockReply> SendAsync(AiRequest r, CancellationToken ct) { Interlocked.Increment(ref calls); return Reply(ct); }
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Calls++; return Task.FromResult(response(request)); }
    }
    private static async Task Until(Func<bool> predicate)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!predicate()) { if (DateTime.UtcNow > until) throw new Exception("Relay observation timeout."); await Task.Delay(10); }
    }
    private static void Check(bool value, string message)
    { if (!value) throw new Exception("FAIL AI RELAY: " + message); Console.WriteLine("PASS AI RELAY: " + message); }
}
