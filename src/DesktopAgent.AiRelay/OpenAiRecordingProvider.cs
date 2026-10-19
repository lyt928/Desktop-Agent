using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Recording;

namespace DesktopAgent.AiRelay;

// Fixed endpoints/models, no retries, redirects, conversations, tools or file names from disk.
public sealed class OpenAiRecordingProvider(HttpClient http,Func<string> readKey) : IRecordingAiProvider
{
    public async Task<RecordingProviderReply> SendAsync(RecordingAiRequest request,CancellationToken stop)
    {
        if(RecordingAiPolicy.Validate(request,DateTimeOffset.UtcNow) is not null)throw new AiNotSentException();
        string key;try{key=readKey();}catch{throw new AiNotSentException();}
        if(stop.IsCancellationRequested)throw new AiNotSentException();
        bool audio=request.Operation=="recording.transcribe";
        using var message=new HttpRequestMessage(HttpMethod.Post,audio?"https://api.openai.com/v1/audio/transcriptions":"https://api.openai.com/v1/responses");
        message.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        message.Headers.Add("X-Client-Request-Id",request.RequestId.Replace(':','-'));
        if(audio)
        {
            var content=new MultipartFormDataContent();
            content.Add(new StringContent(RecordingAiPolicy.AudioModel),"model");
            content.Add(new StringContent("verbose_json"),"response_format");
            content.Add(new StringContent("segment"),"timestamp_granularities[]");
            var file=new ByteArrayContent(request.Audio!);file.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
            content.Add(file,"file","selected.wav");message.Content=content;
        }
        else message.Content=new StringContent(RecordingAiPolicy.SummaryBody(request),Encoding.UTF8,"application/json");
        using var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,stop);
        response.EnsureSuccessStatusCode();
        await using var stream=await response.Content.ReadAsStreamAsync(stop);
        using var buffer=new MemoryStream();byte[] chunk=new byte[8192];
        while(true){int n=await stream.ReadAsync(chunk,stop);if(n==0)break;if(buffer.Length+n>262144)throw new InvalidDataException();buffer.Write(chunk,0,n);}
        using var doc=JsonDocument.Parse(buffer.ToArray());var root=doc.RootElement;var u=root.GetProperty("usage");
        AiUsage usage=audio
            ?u.GetProperty("type").GetString()=="duration"?new(0,0,u.GetProperty("seconds").GetDecimal()):throw new InvalidDataException()
            :new(u.GetProperty("input_tokens").GetInt32(),u.GetProperty("output_tokens").GetInt32());
        string? providerId=audio?(response.Headers.TryGetValues("x-request-id",out var headers)?headers.FirstOrDefault():null):root.GetProperty("id").GetString();
        // Malformed/refused output must still settle observed billable usage.
        try
        {
            if(audio)
            {
                var segments=root.GetProperty("segments").EnumerateArray().Select((x,i)=>
                {
                    double start=x.GetProperty("start").GetDouble(),end=x.GetProperty("end").GetDouble();
                    if(end>request.SourceSeconds+.05)throw new InvalidDataException();
                    return new TranscriptSegment(request.RecordingId+":"+i,start,Math.Min(end,request.SourceSeconds),x.GetProperty("text").GetString()!.Trim());
                }).ToArray();
                return new(segments,null,usage,providerId);
            }
            if(root.GetProperty("status").GetString()!="completed")return new(null,null,usage,providerId);
            var text=string.Concat(root.GetProperty("output").EnumerateArray().Where(x=>x.GetProperty("type").GetString()=="message")
                .SelectMany(x=>x.GetProperty("content").EnumerateArray()).Where(x=>x.GetProperty("type").GetString()=="output_text").Select(x=>x.GetProperty("text").GetString()));
            var parsed=JsonSerializer.Deserialize<SummaryEnvelope>(text,new JsonSerializerOptions(JsonSerializerDefaults.Web){UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow});
            return new(null,parsed?.Items,usage,providerId);
        }
        catch(Exception e)when(e is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or ArgumentException)
        {return new(null,null,usage,providerId);}
    }
    private sealed record SummaryEnvelope(SummaryItem[] Items);
}
