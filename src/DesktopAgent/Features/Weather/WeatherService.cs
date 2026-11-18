using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Weather;

// Dispatcher-owned orchestration; disk/HTTP work is asynchronous, with one PC process authority.
public sealed class WeatherService:IAsyncDisposable
{
    private readonly WeatherStore store;
    private readonly IWeatherClient client;
    private readonly Func<Task<string>> readKey;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<DesktopAgent.Common.Notifications.DuckNotice,bool> notify;
    private readonly Func<bool> suppressed;
    private readonly SemaphoreSlim gate=new(1);
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? current;
    private FileStream? lease;
    private WeatherState state=new();
    private bool writable,disposed;
    public Task Ready {get;}
    public bool Busy {get;private set;}
    public string Message {get;private set;}="저장된 날씨 자료를 확인하고 있습니다.";
    public string? ErrorCode {get;private set;}
    public WeatherPreferences Preferences=>state.Preferences;
    public int RequestsToday=>state.QuotaDay==Day(clock())?state.Requests:0;
    public WeatherBatch? Batch=>state.Batches.Values.Where(b=>b.Region==Preferences.Region&&b.IssuedAt<=clock()&&b.CollectedAt<=clock()).OrderByDescending(b=>b.IssuedAt).FirstOrDefault();
    public WeatherDay[] Days=>Batch is {} b?WeatherForecast.Days(b,clock()):[];
    public bool Stale=>Batch is not {} b||b.IssuedAt!=WeatherForecast.LatestIssue(clock());
    public event Action? Changed;
    public WeatherService(WeatherStore store,IWeatherClient client,Func<Task<string>>? readKey=null,Func<DateTimeOffset>? clock=null,
        Func<DesktopAgent.Common.Notifications.DuckNotice,bool>? notify=null,Func<bool>? suppressed=null)
    {
        this.store=store;this.client=client;this.readKey=readKey??(()=>Task.Run(WeatherApiSettings.Read));this.clock=clock??(()=>DateTimeOffset.UtcNow);
        this.notify=notify??(_=>false);this.suppressed=suppressed??(()=>false);Ready=InitializeAsync();
    }
    private static string Day(DateTimeOffset now)=>now.ToOffset(WeatherForecast.Korea).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
    private async Task InitializeAsync()
    {
        try{lease=await store.AcquireAsync();state=await store.LoadAsync();writable=true;Message=Batch is null?"지역을 선택하고 날씨를 조회해 주세요.":"저장된 예보입니다. 발표·조회 시각을 확인해 주세요.";}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {Message="날씨 저장소가 잠겨 있거나 손상/새 버전입니다. 자동 요청을 중지합니다. 다른 실행본과 저장 위치를 확인해 주세요.";ErrorCode="store_unavailable";}
    }
    private void Publish(){if(!disposed)Changed?.Invoke();}
    private async Task SaveAsync(WeatherState next)
    {
        try{await store.SaveAsync(next);state=next;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        {writable=false;throw new WeatherException("store_unavailable","날씨 설정·사용량을 저장하지 못해 추가 요청을 중지했습니다. 저장 위치를 확인해 주세요.");}
    }
    public async Task<bool> SavePreferencesAsync(string region,bool daily,string time)
    {
        await Ready;Cancel();await gate.WaitAsync();
        try
        {
            if(disposed||!writable)return false;
            bool same=Preferences.Daily&&Preferences.Region==region&&Preferences.Time==time;
            var next=new WeatherPreferences(region,daily,time,daily?same?Preferences.EnabledAt:clock():null);
            if(!next.Valid){Message="지원 지역과 안내 시각(HH:mm)을 확인해 주세요.";return false;}
            await SaveAsync(state with{Preferences=next});Message="지역·안내 설정을 저장했습니다. 안내 시각이 지났다면 내일부터 적용합니다.";ErrorCode=null;return true;
        }
        catch(WeatherException e){Message=e.Message;ErrorCode=e.Code;return false;}
        finally{gate.Release();Publish();}
    }
    private async Task ReserveAsync(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();string day=Day(clock());
        // Clock rollback must not reopen an earlier quota day.
        if(string.CompareOrdinal(state.QuotaDay,day)>0)throw new WeatherException("clock_changed","PC 시각이 이전 날짜로 바뀌어 요청을 보류합니다.");
        int count=state.QuotaDay==day?state.Requests:0;
        if(count>=60)throw new WeatherException("quota","이 PC의 날씨 조회 한도(하루60회)에 도달했습니다.");
        await SaveAsync(state with{QuotaDay=day,Requests=count+1});
    }
    private async Task<bool> FetchCoreAsync(CancellationToken stop)
    {
        var now=clock();var issue=WeatherForecast.LatestIssue(now);string region=Preferences.Region;
        if(state.Batches.TryGetValue(WeatherStore.Key(region,issue),out var cache)&&cache.CollectedAt<=now)
        {Message="같은 발표의 저장된 예보를 사용합니다. 추가 조회 없음.";ErrorCode=null;return true;}
        if(state.RetryAfter>now){Message="이전 조회 오류로 재요청을 잠시 보류합니다. 저장된 자료는 이전 예보입니다.";return false;}
        string key;
        try{key=await readKey();if(string.IsNullOrWhiteSpace(key))throw new WeatherConfigurationException("");}
        catch(Exception e)when(e is not OutOfMemoryException)
        {throw new WeatherException("key_missing","날씨 API 키를 읽지 못했습니다. weather-api.local.json의 일반 인증키(Decoding)를 확인해 주세요.");}
        stop.ThrowIfCancellationRequested();
        var batch=await client.FetchAsync(WeatherRegion.Get(region),issue,key,ReserveAsync,stop);
        if(!WeatherForecast.Valid(batch)||batch.Region!=region||batch.IssuedAt!=issue||batch.CollectedAt>clock().AddMinutes(1))throw new WeatherException("invalid_response","지역/발표 시각이 다른 자료를 새 예보로 표시하지 않습니다.");
        if(!WeatherForecast.HasUpcoming(batch,clock()))throw new WeatherException("no_data","오늘부터 모레까지 사용할 수 있는 예보가 없습니다. 새 예보로 표시하지 않습니다.");
        stop.ThrowIfCancellationRequested();
        var batches=state.Batches.Where(x=>x.Value.CollectedAt>=now.AddDays(-2)).ToDictionary();batches[WeatherStore.Key(region,issue)]=batch;
        batches=batches.OrderByDescending(x=>x.Value.IssuedAt).Take(18).ToDictionary();
        await SaveAsync(state with{Batches=batches,RetryAfter=default});Message="기상청 예보를 갱신했습니다.";ErrorCode=null;return true;
    }
    private async Task RunAsync(bool scheduled,CancellationToken stop)
    {
        await Ready;if(disposed||!writable||!await gate.WaitAsync(0))return;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop,lifetime.Token);current=linked;
        string scheduledDay=Day(clock());
        try
        {
            if(scheduled)
            {
                if(!Preferences.Daily||suppressed())return;
                var now=clock().ToOffset(WeatherForecast.Korea);var time=TimeOnly.ParseExact(Preferences.Time,"HH:mm",System.Globalization.CultureInfo.InvariantCulture);
                var due=new DateTimeOffset(now.Year,now.Month,now.Day,time.Hour,time.Minute,0,WeatherForecast.Korea);
                if(now<due||due<Preferences.EnabledAt||string.CompareOrdinal(state.LastNotifiedDay,Day(now))>=0)return;
            }
            Busy=true;Message="기상청 예보를 조회하고 있습니다. 취소할 수 있습니다.";Publish();
            if(!await FetchCoreAsync(linked.Token))return;
            linked.Token.ThrowIfCancellationRequested();
            if(scheduled&&Day(clock())==scheduledDay&&!suppressed()&&Batch is {} batch&&Days.FirstOrDefault() is {} today)
            {
                // Cache + request counters are already durable; receipt follows actual display.
                string date=Day(clock());
                if(today.Morning=="예보 없음"&&today.Afternoon=="예보 없음"){Message="오늘 남은 시간대의 예보가 없어 안내를 보류합니다.";return;}
                string temperature=today.OfficialTemperatures+(today.HourlyRange==""?"":" · "+today.HourlyRange);
                // 7-7a: sky icon + temperatures + rain chance; the old sentence is the tooltip / screen-reader text.
                string speech=$"{batch.Region} 오늘 예보 · {temperature} · 오전 {today.Morning} · 오후 {today.Afternoon} · 기상청 {batch.IssuedAt:MM-dd HH:mm} 발표";
                if(Preferences.Daily&&batch.Region==Preferences.Region&&notify(WeatherForecast.MorningNotice(today,speech)))
                    await SaveAsync(state with{LastNotifiedDay=date});
            }
        }
        catch(OperationCanceledException){Message="날씨 조회를 취소했습니다. 이전 자료는 보존됩니다.";ErrorCode="cancelled";}
        catch(WeatherException e)
        {
            Message=e.Message;ErrorCode=e.Code;
            if(writable&&e.Code is not ("key_missing" or "store_unavailable"))
            {
                var now=clock().ToOffset(WeatherForecast.Korea);var retry=e.Code=="quota"?new DateTimeOffset(now.Year,now.Month,now.Day,0,0,0,WeatherForecast.Korea).AddDays(1):now.AddMinutes(15);
                try{await SaveAsync(state with{RetryAfter=retry});}catch(WeatherException save){Message=save.Message;ErrorCode=save.Code;}
            }
        }
        catch{Message="날씨 처리 상태를 확인하지 못했습니다. 새 예보로 표시하지 않습니다.";ErrorCode="unavailable";}
        finally{Busy=false;current=null;gate.Release();Publish();}
    }
    public Task RefreshAsync(CancellationToken stop=default)=>RunAsync(false,stop);
    public Task TickAsync()=>RunAsync(true,CancellationToken.None);
    public void Cancel()=>current?.Cancel();
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();
        try{await Ready;await gate.WaitAsync();gate.Release();}
        finally{try{client.Dispose();}finally{try{lease?.Dispose();}finally{lifetime.Dispose();}}}
    }
}
