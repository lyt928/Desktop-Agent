using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DesktopAgent.Features.Weather;

public sealed class WeatherException(string code,string message):Exception(message){public string Code {get;}=code;}
public interface IWeatherClient:IDisposable
{
    Task<WeatherBatch> FetchAsync(WeatherRegion region,DateTimeOffset issue,string key,Func<CancellationToken,Task> reserve,CancellationToken stop);
}
public sealed class KmaWeatherClient: IWeatherClient
{
    private readonly HttpClient http;
    private readonly Func<DateTimeOffset> clock;
    public KmaWeatherClient(HttpMessageHandler? handler=null,Func<DateTimeOffset>? clock=null)
    {http=new(handler??new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(20)};this.clock=clock??(()=>DateTimeOffset.UtcNow);}
    private static WeatherException Error(string? code)=>code switch
    {
        "03"=>new("no_data","기상청의 해당 발표 자료가 아직 없습니다. 잠시 뒤 다시 확인해 주세요."),
        "20" or "21" or "30" or "31" or "32" or "33"=>new("key_rejected","인증키 또는 서비스 활용 승인을 확인하세요. 일반 인증키(Decoding)를 사용해야 합니다."),
        "22"=>new("quota","기상청 호출 한도를 초과했습니다. 다음 날 다시 확인해 주세요."),
        "10" or "11" or "12"=>new("request_rejected","기상청이 조회 조건을 거부했습니다. 앱의 지역·발표 시각 처리를 확인해야 합니다."),
        _=>new("provider_error","기상청 서비스에서 자료를 제공하지 못했습니다. 잠시 뒤 다시 확인해 주세요.")
    };
    public async Task<WeatherBatch> FetchAsync(WeatherRegion region,DateTimeOffset issue,string key,Func<CancellationToken,Task> reserve,CancellationToken stop)
    {
        if(WeatherRegion.Get(region.Id)!=region||string.IsNullOrWhiteSpace(key)||issue.Offset!=WeatherForecast.Korea||WeatherForecast.LatestIssue(issue.AddMinutes(20))!=issue)
            throw new WeatherException("invalid_request","지역·발표 시각·키 설정을 확인하세요.");
        var points=new List<WeatherPoint>();int? total=null;var seen=new HashSet<(DateTimeOffset,string)>();
        try
        {
            for(int page=1;page<=6;page++)
            {
                stop.ThrowIfCancellationRequested();await reserve(stop);stop.ThrowIfCancellationRequested();
                string url="https://apis.data.go.kr/1360000/VilageFcstInfoService_2.0/getVilageFcst?serviceKey="+Uri.EscapeDataString(key)+
                    $"&numOfRows=1000&pageNo={page}&dataType=JSON&base_date="+issue.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"&base_time="+issue.ToString("HHmm",CultureInfo.InvariantCulture)+$"&nx={region.X}&ny={region.Y}";
                using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,stop);
                if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw Error("30");
                if(response.StatusCode==HttpStatusCode.TooManyRequests)throw Error("22");
                if(!response.IsSuccessStatusCode)throw Error(null);
                using var bytes=new MemoryStream();await using var stream=await response.Content.ReadAsStreamAsync(stop);byte[] chunk=new byte[8192];
                while(true){int n=await stream.ReadAsync(chunk,stop);if(n==0)break;if(bytes.Length+n>2_000_000)throw new InvalidDataException();bytes.Write(chunk,0,n);}
                var payload=bytes.ToArray();
                if(System.Text.Encoding.UTF8.GetString(payload).TrimStart().StartsWith('<'))
                {
                    using var xml=XmlReader.Create(new MemoryStream(payload),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2_000_000});
                    var doc=XDocument.Load(xml);throw Error(doc.Descendants().FirstOrDefault(x=>x.Name.LocalName is "returnReasonCode" or "resultCode")?.Value);
                }
                using var json=JsonDocument.Parse(payload);var root=json.RootElement.GetProperty("response");
                string? code=root.GetProperty("header").GetProperty("resultCode").GetString();if(code!="00")throw Error(code);
                var body=root.GetProperty("body");int count=body.GetProperty("totalCount").GetInt32();
                if(count is <1 or >6000||total.HasValue&&total!=count||body.GetProperty("pageNo").GetInt32()!=page)throw new InvalidDataException();total=count;
                var items=body.GetProperty("items").GetProperty("item");if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()!=Math.Min(1000,count-(page-1)*1000))throw new InvalidDataException();
                foreach(var item in items.EnumerateArray())
                {
                    if(item.GetProperty("baseDate").GetString()!=issue.ToString("yyyyMMdd",CultureInfo.InvariantCulture)||item.GetProperty("baseTime").GetString()!=issue.ToString("HHmm",CultureInfo.InvariantCulture)||
                        item.GetProperty("nx").GetInt32()!=region.X||item.GetProperty("ny").GetInt32()!=region.Y)throw new InvalidDataException();
                    string category=item.GetProperty("category").GetString()!;
                    if(category is not ("TMP" or "TMN" or "TMX" or "SKY" or "PTY" or "POP"))continue;
                    if(!DateTimeOffset.TryParseExact(item.GetProperty("fcstDate").GetString()+item.GetProperty("fcstTime").GetString()+"+09:00","yyyyMMddHHmmzzz",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)||
                        !double.TryParse(item.GetProperty("fcstValue").GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double value))throw new InvalidDataException();
                    if(!WeatherForecast.ValidValue(category,value))continue; // Provider missing/sentinel values never become plausible weather.
                    if(!seen.Add((time,category)))throw new InvalidDataException();points.Add(new(time,category,value));
                }
                if(page*1000>=total)break;
            }
            var result=new WeatherBatch(region.Id,issue,clock(),points.ToArray());
            if(!WeatherForecast.Valid(result)||!points.Any(x=>x.Category is "TMP" or "SKY" or "PTY"))throw new InvalidDataException();return result;
        }
        catch(WeatherException){throw;}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){throw;}
        catch(OperationCanceledException){throw new WeatherException("timeout","기상청 응답 시간이 초과됐습니다. 저장된 자료가 있으면 이전 예보로 표시합니다.");}
        catch(HttpRequestException){throw new WeatherException("network","기상청에 연결하지 못했습니다. 인터넷 연결을 확인해 주세요.");}
        catch(Exception e)when(e is JsonException or XmlException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {throw new WeatherException("invalid_response","기상청 자료의 형식·지역·발표 시각을 확인하지 못했습니다. 새 예보로 표시하지 않습니다.");}
    }
    public void Dispose()=>http.Dispose();
}
