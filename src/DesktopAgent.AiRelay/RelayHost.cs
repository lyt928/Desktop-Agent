using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopAgent.Common.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace DesktopAgent.AiRelay;

public static class RelayHost
{
    public static WebApplication Build(string directory, string token, IAiProvider provider, int port = 47831,
        Func<DateTimeOffset>? clock = null, bool allowChatTasks = false, IRecordingAiProvider? recordingProvider = null)
    {
        if (token.Length < 64 || port < 0 || port > 65535) throw new ArgumentException("Invalid relay settings.");
        Directory.CreateDirectory(directory);
        // One authoritative ledger/host on this PC. No alternate team budgets per client.
        var lease = new FileStream(Path.Combine(directory, "relay.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            var now = clock ?? (() => DateTimeOffset.UtcNow);
            var ledger = new LiveUsageLedger(Path.Combine(directory, "live-usage.db"));
            ledger.Read(LiveTrial.Policy, now()); // Startup expiry and policy compatibility, before listening.
            var service = new LiveAiService(ledger, provider, now, allowChatTasks);
            var recordingLedger = recordingProvider is null ? null : new RecordingUsageLedger(Path.Combine(directory,"live-usage.db"));
            recordingLedger?.Read();
            var recordingService = recordingProvider is null ? null : new RecordingAiService(recordingLedger!,recordingProvider,now);
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
            builder.Logging.ClearProviders(); // No bodies, headers, key, or provider exception logging.
            builder.WebHost.UseKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, port);
                options.Limits.MaxRequestBodySize = recordingProvider is null ? 32768 : 13_000_000;
                options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                options.Limits.MinRequestBodyDataRate = new MinDataRate(1024, TimeSpan.FromSeconds(5));
            });
            var app = builder.Build();
            app.Lifetime.ApplicationStopped.Register(lease.Dispose);
            var cleanup = new Timer(_ =>
            {
                try { ledger.Read(LiveTrial.Policy, now()); recordingLedger?.Read(); }
                catch { /* All request reservations also fail closed if the ledger is unavailable. */ }
            }, null, TimeSpan.FromDays(1), TimeSpan.FromDays(1));
            app.Lifetime.ApplicationStopped.Register(cleanup.Dispose);
            app.Run(async context =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                    context.Request.Host.Host != "127.0.0.1" || context.Request.Headers.ContainsKey("Origin"))
                { context.Response.StatusCode = 403; return; }
                string actual = context.Request.Headers.Authorization.ToString();
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(actual)),
                        SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token))))
                { context.Response.StatusCode = 401; return; }
                try
                {
                    if (context.Request.Method == "GET" && context.Request.Path == "/v1/usage")
                    {
                        var snapshot = await Task.Run(() => ledger.Snapshot(LiveTrial.Policy, now()));
                        await context.Response.WriteAsJsonAsync(new { snapshot, costBasis = "provider_usage_estimate" });
                        return;
                    }
                    if(context.Request.Method=="GET"&&context.Request.Path=="/v1/recordings/usage"&&recordingLedger is not null)
                    {
                        var rows=await Task.Run(recordingLedger.Read);
                        await context.Response.WriteAsJsonAsync(new { count=rows.Length,committedMicroUsd=rows.Sum(x=>x.CommittedMicroUsd),
                            limit=RecordingAiPolicy.RequestLimit,totalMicroUsd=RecordingAiPolicy.TotalMicroUsd,expiresAt=RecordingAiPolicy.ExpiresAt });return;
                    }
                    bool recording=context.Request.Path=="/v1/recordings/requests"&&recordingService is not null;
                    if (context.Request.Method != "POST" || (!recording&&context.Request.Path != "/v1/requests"))
                    { context.Response.StatusCode = 404; return; }
                    if (context.Request.ContentType?.Split(';')[0].Trim() != "application/json")
                    { context.Response.StatusCode = 415; return; }
                    using var reading = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                    reading.CancelAfter(TimeSpan.FromSeconds(recording?30:5));
                    using var buffer = new MemoryStream();
                    byte[] chunk = new byte[4096];
                    while (true)
                    {
                        int read = await context.Request.Body.ReadAsync(chunk, reading.Token);
                        if (read == 0) break;
                        if (buffer.Length + read > (recording?13_000_000:32768)) { context.Response.StatusCode = 413; return; }
                        buffer.Write(chunk, 0, read);
                    }
                    var jsonOptions = new JsonSerializerOptions
                        { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
                    if(recording)
                    {
                        var input=JsonSerializer.Deserialize<RecordingAiRequest>(buffer.ToArray(),jsonOptions);
                        if(input is null){context.Response.StatusCode=400;return;}
                        var reply=await recordingService!.SendAsync(input,context.RequestAborted);
                        await context.Response.WriteAsJsonAsync(reply,context.RequestAborted);return;
                    }
                    var request = JsonSerializer.Deserialize<AiRequest>(buffer.ToArray(), jsonOptions);
                    if (request == null) { context.Response.StatusCode = 400; return; }
                    var result = await service.SendAsync(new MockAccess("development-team"), request, context.RequestAborted);
                    await context.Response.WriteAsJsonAsync(result, context.RequestAborted);
                }
                catch (OperationCanceledException) { if (!context.Response.HasStarted) context.Response.StatusCode = 408; }
                catch (Exception ex) when (ex is JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException or ArgumentException)
                { if (!context.Response.HasStarted) context.Response.StatusCode = 400; }
                catch
                {
                    if (!context.Response.HasStarted) { context.Response.StatusCode = 503; await context.Response.WriteAsync("relay_unavailable"); }
                }
            });
            return app;
        }
        catch { lease.Dispose(); throw; }
    }
}
