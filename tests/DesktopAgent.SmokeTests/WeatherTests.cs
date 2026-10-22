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
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features.Weather;

internal static class WeatherTests
{
    private static readonly DateTimeOffset Reference=new(2026,10,19,10,0,0,WeatherForecast.Korea);
    private static void Check(bool ok,string message){if(!ok)throw new Exception("T25: "+message);Console.WriteLine("PASS: T25 "+message);}
    private sealed class Client(Func<DateTimeOffset> clock):IWeatherClient
    {
        public int Calls;public bool Disposed;public string? Error;public TaskCompletionSource? Delay;
        public async Task<WeatherBatch> FetchAsync(WeatherRegion region,DateTimeOffset issue,string key,Func<CancellationToken,Task> reserve,CancellationToken stop)
        {await reserve(stop);Calls++;if(Delay is not null)await Delay.Task.WaitAsync(stop);stop.ThrowIfCancellationRequested();if(Error is not null)throw new WeatherException(Error,"합성 조회 오류");return Batch(region.Id,issue,clock());}
        public void Dispose()=>Disposed=true;
    }
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> handler):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken s)=>handler(r,s);}
    private static WeatherBatch Batch(string region,DateTimeOffset issue,DateTimeOffset now)
    {
        var date=new DateTimeOffset(issue.Year,issue.Month,issue.Day,0,0,0,WeatherForecast.Korea);var p=new List<WeatherPoint>();
        for(int day=0;day<5;day++)
        {
            foreach(int hour in new[]{6,9,12,15,21})
            {
                var t=date.AddDays(day).AddHours(hour);if(t<issue)continue;
                p.Add(new(t,"TMP",hour==21?18:25));p.Add(new(t,"SKY",hour==21?1:3));p.Add(new(t,"PTY",hour==15?1:0));p.Add(new(t,"POP",hour==15?70:10));
            }
            if(day>0){p.Add(new(date.AddDays(day).AddHours(6),"TMN",15));p.Add(new(date.AddDays(day).AddHours(15),"TMX",26));}
        }
        return new(region,issue,now,p.ToArray());
    }
    public static async Task RunAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T25-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);File.WriteAllText(Path.Combine(root,"ownership.txt"),"synthetic weather");
        try{WeatherApiSettingsTests.Run();Model();await HttpAsync();await ServiceAsync(root);await ScheduleAsync(root);await UiAsync(root);}
        finally
        {
            if(Path.GetDirectoryName(Path.GetFullPath(root))!=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)||File.ReadAllText(Path.Combine(root,"ownership.txt"))!="synthetic weather"||
                (File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0||Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0))throw new IOException();
            Directory.Delete(root,true);
        }
    }
    private static void Model()
    {
        Check(WeatherRegion.All.Length==9&&WeatherRegion.Get("부산").X==98,"nine explicit regions retain their own grid");
        bool rejected=false;try{WeatherRegion.Get("수원");}catch(ArgumentException){rejected=true;}Check(rejected,"unknown region never silently becomes Seoul");
        foreach(var pair in new[]{("2026-10-19T00:10:00+09:00","2026-10-18T23:00:00+09:00"),("2026-10-19T02:19:59+09:00","2026-10-18T23:00:00+09:00"),("2026-10-19T02:20:00+09:00","2026-10-19T02:00:00+09:00"),("2026-10-19T05:20:00+09:00","2026-10-19T05:00:00+09:00")})
            Check(WeatherForecast.LatestIssue(DateTimeOffset.Parse(pair.Item1,CultureInfo.InvariantCulture))==DateTimeOffset.Parse(pair.Item2,CultureInfo.InvariantCulture),"KST release boundary: "+pair.Item1);
        Check(WeatherForecast.LatestIssue(Reference.ToUniversalTime())==WeatherForecast.LatestIssue(Reference),"host time zone does not change selected KST issue");
        var b=Batch("서울",WeatherForecast.LatestIssue(Reference),Reference);var days=WeatherForecast.Days(b,Reference);
        Check(days.Length==3&&days[0].Date==new DateOnly(2026,10,19)&&days[2].Date==new DateOnly(2026,10,21),"today tomorrow and day-after are selected by date");
        Check(days[0].Minimum is null&&days[0].HourlyRange.Contains("제공 시간대")&&days[1].Minimum==15&&days[1].Maximum==26&&days[1].HourlyRange=="","official daily extrema and partial hourly range are distinct");
        Check(days[0].Afternoon.Contains("비")&&days[0].Afternoon.Contains("70%")&&days[0].Afternoon.StartsWith("구름 많음"),"rain and maximum probability survive a final clear-sky point");
        Check(!WeatherForecast.ValidValue("TMP",-999)&&!WeatherForecast.ValidValue("POP",101)&&!WeatherForecast.ValidValue("PTY",999),"missing and out-of-range values cannot become plausible weather");
        var inverted=b with{Points=b.Points.Select(p=>p.Category=="TMX"?p with{Value=10}:p).ToArray()};
        Check(WeatherForecast.Days(inverted,Reference)[1].Minimum is null&&WeatherForecast.Days(inverted,Reference)[1].Maximum is null,"inverted official daily extrema are not displayed as valid");
        var gap=b with{Points=b.Points.Where(p=>p.Category!="PTY"||p.Time.Hour==12).ToArray()};
        Check(WeatherForecast.Days(gap,Reference)[0].Afternoon.Contains("강수 자료 일부 없음"),"partial precipitation coverage cannot claim a dry period");
        var none=WeatherForecast.Days(b with{Points=[new(b.IssuedAt.AddHours(1),"TMP",20)]},Reference);
        Check(none[2].Morning=="예보 없음"&&none[2].Minimum is null&&!none[2].OfficialTemperatures.Contains("999"),"missing days remain explicit with no invented defaults");
    }
    private static string Payload(WeatherBatch b,int page=1,int? total=null,bool wrongRegion=false,int padding=0)
    {
        var rows=b.Points.Select(p=>(object)new{baseDate=b.IssuedAt.ToString("yyyyMMdd",CultureInfo.InvariantCulture),baseTime=b.IssuedAt.ToString("HHmm",CultureInfo.InvariantCulture),nx=wrongRegion?999:WeatherRegion.Get(b.Region).X,ny=WeatherRegion.Get(b.Region).Y,
            fcstDate=p.Time.ToString("yyyyMMdd",CultureInfo.InvariantCulture),fcstTime=p.Time.ToString("HHmm",CultureInfo.InvariantCulture),category=p.Category,fcstValue=p.Value.ToString(CultureInfo.InvariantCulture)}).ToList();
        if(padding>0)
        {
            var ignored=(object)new{baseDate=b.IssuedAt.ToString("yyyyMMdd",CultureInfo.InvariantCulture),baseTime=b.IssuedAt.ToString("HHmm",CultureInfo.InvariantCulture),nx=WeatherRegion.Get(b.Region).X,ny=WeatherRegion.Get(b.Region).Y,fcstDate=b.IssuedAt.ToString("yyyyMMdd",CultureInfo.InvariantCulture),fcstTime=b.IssuedAt.ToString("HHmm",CultureInfo.InvariantCulture),category="IGNORED",fcstValue="0"};
            for(int i=0;i<padding;i++)rows.Add(ignored);
        }
        return JsonSerializer.Serialize(new{response=new{header=new{resultCode="00",resultMsg="NORMAL_SERVICE"},body=new{totalCount=total??rows.Count,pageNo=page,items=new{item=rows}}}});
    }
    private static async Task HttpAsync()
    {
        var issue=WeatherForecast.LatestIssue(Reference);var b=Batch("서울",issue,Reference);int reserve=0;string? address=null;
        using(var client=new KmaWeatherClient(new Handler((r,s)=>{address=r.RequestUri!.AbsoluteUri;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Payload(b))});}),()=>Reference))
        {
            var result=await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fixture+/=",_=>{reserve++;return Task.CompletedTask;},CancellationToken.None);
            Check(address!.StartsWith("https://apis.data.go.kr/")&&address.Contains("fixture%2B%2F%3D")&&address.Contains("base_time=0800"),"fixed HTTPS endpoint encodes raw key exactly once and selects latest issue");
            Check(reserve==1&&result.Points.Length==b.Points.Length,"request is durably reserved before parsing a successful response");
        }
        foreach(var test in new[]{("{\"response\":{\"header\":{\"resultCode\":\"30\",\"resultMsg\":\"fixture-secret\"}}}","key_rejected"),
            ("<OpenAPI_ServiceResponse><cmmMsgHeader><returnAuthMsg>fixture-secret</returnAuthMsg><returnReasonCode>30</returnReasonCode></cmmMsgHeader></OpenAPI_ServiceResponse>","key_rejected"),
            ("{\"response\":{\"header\":{\"resultCode\":\"03\"}}}","no_data"),("{\"response\":{\"header\":{\"resultCode\":\"22\"}}}","quota"),
            ("broken fixture-secret","invalid_response"),(Payload(b,wrongRegion:true),"invalid_response")})
        {
            using var client=new KmaWeatherClient(new Handler((r,s)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(test.Item1)})),()=>Reference);
            string? code=null;bool safe=false;try{await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fixture-secret",_=>Task.CompletedTask,CancellationToken.None);}
            catch(WeatherException e){code=e.Code;safe=!e.ToString().Contains("fixture-secret")&&!e.ToString().Contains("serviceKey=");}
            Check(code==test.Item2&&safe,"secret-free provider failure: "+test.Item2);
        }
        using(var client=new KmaWeatherClient(new Handler((r,s)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))),()=>Reference))
        {string? error=null;try{await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fake",_=>Task.CompletedTask,CancellationToken.None);}catch(WeatherException e){error=e.Code;}Check(error=="quota","HTTP quota response is classified");}
        using(var client=new KmaWeatherClient(new Handler((r,s)=>throw new HttpRequestException("https://secret-url?serviceKey=fixture-secret")),()=>Reference))
        {bool safe=false;try{await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fake",_=>Task.CompletedTask,CancellationToken.None);}catch(WeatherException e){safe=e.Code=="network"&&!e.ToString().Contains("fixture-secret");}Check(safe,"transport exception never leaks request URL");}
        using(var client=new KmaWeatherClient(new Handler((r,s)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('x',2_000_001))})),()=>Reference))
        {bool limit=false;try{await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fake",_=>Task.CompletedTask,CancellationToken.None);}catch(WeatherException e){limit=e.Code=="invalid_response";}Check(limit,"oversized provider body is bounded");}
        int pages=0,reservations=0;
        using(var all=JsonDocument.Parse(Payload(b,padding:1001-b.Points.Length)))
        using(var client=new KmaWeatherClient(new Handler((r,s)=>
        {
            pages++;var rows=all.RootElement.GetProperty("response").GetProperty("body").GetProperty("items").GetProperty("item").EnumerateArray().Skip((pages-1)*1000).Take(1000).ToArray();
            string body=JsonSerializer.Serialize(new{response=new{header=new{resultCode="00"},body=new{totalCount=1001,pageNo=pages,items=new{item=rows}}}});
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body)});
        }),()=>Reference))
        {
            var complete=await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fake",_=>{reservations++;return Task.CompletedTask;},CancellationToken.None);
            Check(pages==2&&reservations==2&&complete.Points.Length==b.Points.Length,"all response pages are individually reserved and combined without losing later days");
        }
        using(var client=new KmaWeatherClient(new Handler((r,s)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Payload(b,total:1001))})),()=>Reference))
        {bool incomplete=false;try{await client.FetchAsync(WeatherRegion.Get("서울"),issue,"fake",_=>Task.CompletedTask,CancellationToken.None);}catch(WeatherException e){incomplete=e.Code=="invalid_response";}Check(incomplete,"incomplete page cannot masquerade as complete forecast");}
    }
    private static async Task ServiceAsync(string root)
    {
        DateTimeOffset now=Reference;string path=Path.Combine(root,"state.json");var client=new Client(()=>now);int keyReads=0;
        await using(var service=new WeatherService(new WeatherStore(path),client,()=>{keyReads++;return Task.FromResult("fixture");},()=>now))
        {
            await service.Ready;await service.TickAsync();Check(client.Calls==0&&keyReads==0,"default startup and timer never read key or request weather");
            Check(await service.SavePreferencesAsync("부산",false,"08:00"),"selected region is saved");await service.RefreshAsync();
            Check(client.Calls==1&&service.Batch?.Region=="부산"&&!service.Stale,"successful request commits selected region and exact issue");
            await service.RefreshAsync();Check(client.Calls==1&&keyReads==1,"same-issue cache avoids API and key reread");
            Check(!await service.SavePreferencesAsync("수원",false,"08:00")&&service.Preferences.Region=="부산","invalid region cannot replace saved preference");
            Check(!await service.SavePreferencesAsync("서울",true,"25:99"),"invalid daily time is rejected");
            now=now.AddHours(3);client.Error="network";await service.RefreshAsync();
            Check(service.Stale&&service.Batch?.Region=="부산"&&service.ErrorCode=="network","failure preserves previous issue marked stale");
            int before=client.Calls;await service.RefreshAsync();Check(client.Calls==before,"durable backoff blocks immediate repeat failures");
        }
        Check(client.Disposed,"service shutdown disposes transport");
        var process=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};process.ArgumentList.Add("--t25-read");process.ArgumentList.Add(path);
        using(var child=System.Diagnostics.Process.Start(process)!){await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));Check(child.ExitCode==0,"separate process restores region cache and request counters");}
        var otherClient=new Client(()=>now);
        await using(var first=new WeatherService(new WeatherStore(path),otherClient,()=>Task.FromResult("fake"),()=>now))
        {
            await first.Ready;await using var second=new WeatherService(new WeatherStore(path),new Client(()=>now),()=>Task.FromResult("fake"),()=>now);await second.Ready;await second.RefreshAsync();
            Check(second.ErrorCode=="store_unavailable"&&otherClient.Calls==0,"one process authority prevents duplicated background requests");
        }
        string corrupt=Path.Combine(root,"future.json");File.WriteAllText(corrupt,"{\"Version\":99}");string original=File.ReadAllText(corrupt);var blockedClient=new Client(()=>now);
        await using(var broken=new WeatherService(new WeatherStore(corrupt),blockedClient,()=>Task.FromResult("fake"),()=>now))
        {await broken.Ready;await broken.RefreshAsync();Check(broken.ErrorCode=="store_unavailable"&&blockedClient.Calls==0&&File.ReadAllText(corrupt)==original,"future/corrupt store is preserved and cannot reset request budget");}
        string quota=Path.Combine(root,"quota.json");File.WriteAllText(quota,JsonSerializer.Serialize(new WeatherState{QuotaDay="2026-10-19",Requests=60}));var quotaClient=new Client(()=>Reference);
        await using(var capped=new WeatherService(new WeatherStore(quota),quotaClient,()=>Task.FromResult("fake"),()=>Reference))
        {await capped.Ready;await capped.RefreshAsync();Check(capped.ErrorCode=="quota"&&quotaClient.Calls==0,"local daily cap blocks network before call");}
        string failure=Path.Combine(root,"save-failure.json");var failClient=new Client(()=>now);
        await using(var fail=new WeatherService(new WeatherStore(failure),failClient,()=>Task.FromResult("fake"),()=>now))
        {await fail.Ready;Directory.CreateDirectory(failure);await fail.RefreshAsync();Check(fail.ErrorCode=="store_unavailable"&&failClient.Calls==0,"failed durable reservation prevents transmission");}
        var slowClient=new Client(()=>now){Delay=new()};
        await using(var slow=new WeatherService(new WeatherStore(Path.Combine(root,"cancel.json")),slowClient,()=>Task.FromResult("fake"),()=>now))
        {
            var pending=slow.RefreshAsync();await Until(()=>slow.Busy&&slowClient.Calls==1);await slow.RefreshAsync();Check(slowClient.Calls==1,"overlapping refresh does not duplicate request");
            slow.Cancel();await pending;Check(slow.ErrorCode=="cancelled"&&slow.Batch is null&&slow.RequestsToday==1,"cancelled upload stays counted and is never displayed as success");
        }
    }
    public static async Task VerifyRestartAsync(string path)
    {
        await using var service=new WeatherService(new WeatherStore(path),new Client(()=>Reference.AddHours(3)),()=>throw new Exception("no key probe"),()=>Reference.AddHours(3));await service.Ready;
        if(service.Preferences.Region!="부산"||service.Batch?.Region!="부산"||service.RequestsToday!=2||!service.Stale)throw new Exception("Missing weather persistence");
    }
    private static async Task ScheduleAsync(string root)
    {
        DateTimeOffset now=Reference.AddHours(-3);bool suppressed=false,display=false;int notifications=0;string path=Path.Combine(root,"daily.json");var client=new Client(()=>now);
        await using(var service=new WeatherService(new WeatherStore(path),client,()=>Task.FromResult("fake"),()=>now,_=>{notifications++;return display;},()=>suppressed))
        {
            await service.SavePreferencesAsync("서울",true,"08:00");await service.TickAsync();Check(client.Calls==0,"daily request waits until selected KST time");
            now=now.AddHours(1);suppressed=true;await service.TickAsync();Check(client.Calls==0&&notifications==0,"hidden quiet or focus mode defers request and display");
            suppressed=false;await service.TickAsync();Check(client.Calls==1&&notifications==1,"resume after suppression attempts one fresh weather display");
            display=true;await service.TickAsync();await service.TickAsync();Check(client.Calls==1&&notifications==2,"failed display retries from cache then records actual display once");
        }
        await using(var restarted=new WeatherService(new WeatherStore(path),new Client(()=>now),()=>Task.FromResult("fake"),()=>now,_=>{notifications++;return true;}))
        {
            await restarted.TickAsync();Check(notifications==2,"restart on same day does not repeat delivered weather");
            now=now.AddDays(1).AddHours(1);await restarted.TickAsync();await restarted.TickAsync();Check(notifications==3,"missed daily time on resume delivers once for current day");
            now=now.AddDays(-1);await restarted.TickAsync();Check(notifications==3,"clock rollback cannot repeat a previously delivered day");
        }
        now=Reference;var late=new Client(()=>now);
        await using(var service=new WeatherService(new WeatherStore(Path.Combine(root,"late-enable.json")),late,()=>Task.FromResult("fake"),()=>now,_=>true))
        {await service.SavePreferencesAsync("서울",true,"08:00");await service.TickAsync();Check(late.Calls==0,"enabling after time starts tomorrow rather than sending surprise weather");}
    }
    private static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject
    {if(root is T typed)yield return typed;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;}
    private static void Click(Window w,string content)=>Find<Button>(w).Single(b=>Equals(b.Content,content)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Until(Func<bool> condition){var end=DateTime.UtcNow.AddSeconds(15);while(!condition()){if(DateTime.UtcNow>end)throw new TimeoutException("T25 UI condition");await Task.Delay(20);}}
    private static async Task UiAsync(string root)
    {
        DateTimeOffset now=Reference;var client=new Client(()=>now);await using var service=new WeatherService(new WeatherStore(Path.Combine(root,"ui.json")),client,()=>Task.FromResult("fake"),()=>now);
        var window=new WeatherForecastWindow(service);
        try
        {
            window.Show();await window.Ready;Check(client.Calls==0&&Find<ComboBox>(window).Single().Items.Count==9,"native window offers nine regions without automatic request");
            Find<ComboBox>(window).Single().SelectedValue="부산";Click(window,"선택 지역 조회");await Until(()=>client.Calls==1&&!service.Busy&&service.Batch is not null);
            Check(Equals(Find<ComboBox>(window).Single().SelectedItem,"부산"),"region selector displays plain city names rather than record internals");
            Check(Find<TextBlock>(window).Any(t=>t.Text.Contains("부산")&&t.Text.Contains("출처: 기상청")&&t.Text.Contains("발표")&&t.Text.Contains("한국시간")),"actual UI shows correct region source and both timestamps");
            Check(Find<TextBlock>(window).Any(t=>t.Text.StartsWith("오늘"))&&Find<TextBlock>(window).Any(t=>t.Text.StartsWith("모레")),"actual UI shows three dated forecast rows");
            Check(Find<TextBlock>(window).Any(t=>t.Text.Contains("강수확률 최대 70%"))&&Find<TextBlock>(window).Any(t=>t.Text.Contains("제공 시간대 기온")),"actual UI distinguishes rain and partial temperature coverage");
            Check(Find<ComboBox>(window).Where(c=>c.IsVisible).All(c=>!string.IsNullOrEmpty(AutomationProperties.GetName(c)))&&Find<TextBox>(window).Where(t=>t.IsVisible).All(t=>!string.IsNullOrEmpty(AutomationProperties.GetName(t))),"visible region and schedule controls have accessible names");
            window.UpdateLayout();Paint(window,"t25-weather-preview.png");
            window.Width=380;window.Height=520;window.UpdateLayout();Paint(window,"t25-weather-compact.png");
            Check(new[]{"선택 지역 조회","조회 취소","안내 설정 저장"}.All(label=>{var button=Find<Button>(window).Single(b=>Equals(b.Content,label));var point=button.TranslatePoint(new Point(),window);return point.X>=0&&point.X+button.ActualWidth<=window.ActualWidth&&point.Y+button.ActualHeight<=window.ActualHeight;}),"compact window keeps all actions within native bounds");
            var scroll=Find<ScrollViewer>(window).First(s=>s.Content is StackPanel panel&&panel.Children.OfType<StackPanel>().Count()>=3);
            Check(scroll.ScrollableHeight>0&&Find<Button>(window).Single(b=>Equals(b.Content,"안내 설정 저장")).IsVisible,"compact window scrolls forecasts while keeping settings available");
            now=now.AddHours(3);client.Error="network";Click(window,"선택 지역 조회");await Until(()=>client.Calls==2&&!service.Busy);
            Check(service.Stale&&Find<TextBlock>(window).Any(t=>t.Text=="이전 예보"),"failed refresh keeps visibly stale cached forecast");
            Check(FeatureCatalog.Groups.SelectMany(g=>g.Entries).Single(x=>x.Id=="Weather").CanOpen,"weather remains connected to common menu");
        }
        finally{window.Close();}
    }
    private static void Paint(Window window,string name)
    {var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(window);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(AppContext.BaseDirectory,name));png.Save(output);}
    public static async Task<int> LiveAsync()
    {
        string root=Path.Combine(Path.GetTempPath(),"DesktopAgent-T25Live-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var store=new WeatherStore(Path.Combine(root,"weather.json"));int requests=0;
        await using var service=new WeatherService(store,new KmaWeatherClient(),()=>Task.Run(WeatherApiSettings.Read));
        await service.RefreshAsync();requests=service.RequestsToday;
        bool pass=service.ErrorCode is null&&service.Batch is {} b&&b.Region=="서울"&&WeatherForecast.Valid(b)&&service.Days.Length==3&&service.Days.Any(d=>d.RangeMinimum.HasValue);
        if(pass){await service.RefreshAsync();pass&=requests==service.RequestsToday;}
        Console.WriteLine(JsonSerializer.Serialize(new{passed=pass,service.ErrorCode,service.Message,requests,region=service.Batch?.Region,issue=service.Batch?.IssuedAt,points=service.Batch?.Points.Length,dates=service.Days.Select(d=>d.Date),modelCalls=0}));
        return pass?0:1;
    }
}
