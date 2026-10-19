using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Chat;

// Started only by an explicit AI send. The app reads only the local access token.
internal sealed class ChatAiConnection : IDisposable
{
    private Process? relay;
    private LocalAiRelayClient? client;
    private LocalRecordingRelayClient? recordingClient;
    private readonly SemaphoreSlim gate = new(1, 1);
    internal static string RelayExecutable()
    {
        string packaged = Path.Combine(AppContext.BaseDirectory, "AiRelay", "DesktopAgent.AiRelay.exe");
        if (File.Exists(packaged)) return packaged;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; directory is not null && i < 8; i++, directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "DesktopAgent.slnx")))
            {
                string built = Path.Combine(directory.FullName, "src", "DesktopAgent.AiRelay", "bin", "Release", "net10.0-windows10.0.19041.0", "DesktopAgent.AiRelay.exe");
                if (File.Exists(built)) return built;
                break;
            }
        throw new IOException("AI 중계 실행 파일이 없습니다. 전체 빌드를 먼저 완료하세요.");
    }

    public async Task<AiResult> SendAsync(AiRequest request, CancellationToken cancellationToken)
    {
        if (!TaskAiContract.Allows(request) || DateTimeOffset.UtcNow >= TaskAiContract.ExpiresAt)
            return new(request.RequestId, AiStatus.Rejected, ErrorCode: "scope_or_trial_expired");
        await EnsureAsync(cancellationToken);
        return await client!.SendAsync(request,cancellationToken);
    }

    public async Task<RecordingAiResult> SendRecordingAsync(RecordingAiRequest request,CancellationToken cancellationToken)
    {
        if(DateTimeOffset.UtcNow>=RecordingAiPolicy.ExpiresAt)return new(request.RequestId,AiStatus.Rejected,ErrorCode:"scope_or_trial_expired");
        // Connection failures before entering the HTTP client prove that this request was not sent.
        try{await EnsureAsync(cancellationToken);}
        catch{return new(request.RequestId,AiStatus.NotSent,ErrorCode:"relay_not_connected",SettledMicroUsd:0);}
        return await recordingClient!.SendAsync(request,cancellationToken);
    }
    private async Task EnsureAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (client is null)
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent");
                string secretRoot = Path.Combine(root, "AiRelay");
                // No provider key is read or placed in arguments/environment by this process.
                string token = await Task.Run(() =>
                {
                    var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(secretRoot, "client-token.dpapi")), null, DataProtectionScope.CurrentUser);
                    try { return Encoding.UTF8.GetString(bytes); }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }, cancellationToken);
                if (token.Length != 64 || !System.Text.RegularExpressions.Regex.IsMatch(token, "^[A-F0-9]{64}$")) throw new IOException();
                using var probe = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                    { BaseAddress = new Uri("http://127.0.0.1:47831/"), Timeout = TimeSpan.FromSeconds(1) };
                probe.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (!await ReadyAsync(probe, cancellationToken))
                {
                    string executable = await Task.Run(RelayExecutable, cancellationToken);
                    var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = Path.GetDirectoryName(executable)! };
                    start.ArgumentList.Add("serve-desktop-trial");
                    relay = Process.Start(start) ?? throw new IOException();
                    bool ready = false;
                    for (int i = 0; i < 50 && !relay.HasExited; i++)
                    {
                        if (await ReadyAsync(probe, cancellationToken)) { ready = true; break; }
                        await Task.Delay(100, cancellationToken);
                    }
                    if (!ready) throw new IOException();
                }
                client = await Task.Run(() => new LocalAiRelayClient(new Uri("http://127.0.0.1:47831/"), token,
                    new LocalAiResultStore(Path.Combine(root, "AiClient", "chat-results.db")), cacheResults: false), cancellationToken);
                recordingClient = new LocalRecordingRelayClient(new Uri("http://127.0.0.1:47831/"),token);
            }
        }
        finally { gate.Release(); }
    }

    private static async Task<bool> ReadyAsync(HttpClient http, CancellationToken stop)
    {
        try { using var response = await http.GetAsync("v1/usage", stop); return response.IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return false; }
    }

    public void Dispose()
    {
        client?.Dispose();
        recordingClient?.Dispose();
        if (relay is not null) { try { if (!relay.HasExited) relay.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } relay.Dispose(); }
    }
}
