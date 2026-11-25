using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Services;

public sealed class LocalRecordingRelayClient : IRecordingAiClient,IDisposable
{
    private readonly HttpClient http;
    public LocalRecordingRelayClient(Uri address,string token)
    {
        if(address.Scheme!="http"||address.Host!="127.0.0.1"||address.AbsolutePath!="/")throw new ArgumentException();
        http=new(new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false}){BaseAddress=address,Timeout=TimeSpan.FromSeconds(115)};
        http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token);
        http.MaxResponseContentBufferSize=1_000_000;
    }
    public async Task<RecordingAiResult> SendAsync(RecordingAiRequest request,CancellationToken stop)
    {
        if(stop.IsCancellationRequested)return new(request.RequestId,AiStatus.NotSent,ErrorCode:"cancelled_before_send",SettledMicroUsd:0);
        try
        {
            using var response=await http.PostAsJsonAsync("v1/recordings/requests",request,stop);
            if(response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or
                System.Net.HttpStatusCode.RequestEntityTooLarge or System.Net.HttpStatusCode.UnsupportedMediaType)
                return new(request.RequestId,AiStatus.NotSent,ErrorCode:"relay_rejected_before_send",SettledMicroUsd:0);
            response.EnsureSuccessStatusCode();
            var result=await response.Content.ReadFromJsonAsync<RecordingAiResult>(cancellationToken:stop);
            if(result?.RequestId!=request.RequestId)throw new JsonException();return result;
        }
        catch{return new(request.RequestId,stop.IsCancellationRequested?AiStatus.Cancelled:AiStatus.PendingSettlement,ErrorCode:"relay_outcome_unknown");}
    }
    public void Dispose()=>http.Dispose();
}
