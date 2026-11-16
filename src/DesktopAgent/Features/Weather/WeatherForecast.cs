using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DesktopAgent.Features.Weather;

public sealed record WeatherRegion(string Id,int X,int Y)
{
    public static readonly WeatherRegion[] All=[new("서울",60,127),new("부산",98,76),new("인천",55,124),new("대구",89,90),
        new("대전",67,100),new("광주",58,74),new("울산",102,84),new("화성",60,120),new("제주",52,38)];
    public static WeatherRegion Get(string id)=>All.SingleOrDefault(x=>x.Id==id)??throw new ArgumentException("지원 지역 목록에서 선택해 주세요.");
}
public sealed record WeatherPoint(DateTimeOffset Time,string Category,double Value);
public sealed record WeatherBatch(string Region,DateTimeOffset IssuedAt,DateTimeOffset CollectedAt,WeatherPoint[] Points);
public sealed record WeatherDay(DateOnly Date,string Morning,string Afternoon,double? Minimum,double? Maximum,double? RangeMinimum,double? RangeMaximum)
{
    private static string Temperature(double? n)=>n?.ToString("0.#",CultureInfo.InvariantCulture)+ (n.HasValue?"℃":"정보 없음");
    public string OfficialTemperatures=>$"일 최저 {Temperature(Minimum)} / 최고 {Temperature(Maximum)}";
    public string HourlyRange=>Minimum.HasValue&&Maximum.HasValue?"":RangeMinimum.HasValue?$"제공 시간대 기온 {Temperature(RangeMinimum)} ~ {Temperature(RangeMaximum)}":"기온 자료 없음";
}
public static class WeatherForecast
{
    public static readonly TimeSpan Korea=TimeSpan.FromHours(9);
    // Conservative availability margin, not a claim about provider latency guarantees.
    public static DateTimeOffset LatestIssue(DateTimeOffset now)
    {
        var ready=now.ToOffset(Korea).AddMinutes(-20);
        var day=new DateTimeOffset(ready.Year,ready.Month,ready.Day,0,0,0,Korea);
        return Enumerable.Range(-1,2).SelectMany(d=>new[]{2,5,8,11,14,17,20,23}.Select(h=>day.AddDays(d).AddHours(h))).Where(x=>x<=ready).Max();
    }
    public static bool Valid(WeatherBatch b)
    {
        if(b is null||!WeatherRegion.All.Any(x=>x.Id==b.Region)||b.Points is null||b.Points.Length is <1 or >6000||
            b.IssuedAt.Offset!=Korea||LatestIssue(b.IssuedAt.AddMinutes(20))!=b.IssuedAt||b.CollectedAt<b.IssuedAt)return false;
        var keys=new HashSet<(DateTimeOffset,string)>();
        return b.Points.All(p=>p is not null&&p.Time.Offset==Korea&&p.Time>=b.IssuedAt&&p.Time<=b.IssuedAt.AddDays(6)&&
            p.Time.Minute==0&&p.Time.Second==0&&keys.Add((p.Time,p.Category))&&ValidValue(p.Category,p.Value));
    }
    public static bool ValidValue(string category,double value)=>double.IsFinite(value)&&category switch
    {
        "TMP" or "TMN" or "TMX"=>value is >=-80 and <=65,
        "SKY"=>value is 1 or 3 or 4,"PTY"=>value is 0 or 1 or 2 or 3 or 4,"POP"=>value is >=0 and <=100&&value==Math.Truncate(value),_=>false
    };
    public static WeatherDay[] Days(WeatherBatch b,DateTimeOffset now)
    {
        var today=DateOnly.FromDateTime(now.ToOffset(Korea).DateTime);
        return Enumerable.Range(0,3).Select(i=>
        {
            var date=today.AddDays(i);var all=b.Points.Where(p=>DateOnly.FromDateTime(p.Time.DateTime)==date).ToArray();
            var future=all.Where(p=>p.Time>=now.AddMinutes(-59)).ToArray();
            double? Official(string cat){var values=all.Where(p=>p.Category==cat).Select(p=>p.Value).Distinct().ToArray();return values.Length==1?values[0]:null;}
            var temperatures=future.Where(p=>p.Category=="TMP").Select(p=>p.Value).ToArray();
            double? minimum=Official("TMN"),maximum=Official("TMX");if(minimum>maximum){minimum=null;maximum=null;}
            return new WeatherDay(date,Period(future.Where(p=>p.Time.Hour<12).ToArray()),Period(future.Where(p=>p.Time.Hour>=12).ToArray()),
                minimum,maximum,temperatures.Length==0?null:temperatures.Min(),temperatures.Length==0?null:temperatures.Max());
        }).ToArray();
    }
    /// <summary>
    /// Lucide icon for a period sentence built by <see cref="Days"/> (7-6a cards, 7-7a duck): rain or shower beats snow
    /// (sleet counts as snow), then the cloudiest sky; null when there is no forecast for the period.
    /// </summary>
    public static string? PeriodIcon(string period)
    {
        if(period=="예보 없음")return null;
        var parts=period.Split(" · ");
        string sky=parts[0],rain=parts.Length>1?parts[1]:"";
        if(rain.Contains("비/눈"))return "cloud-snow";
        if(rain.Contains('비')||rain.Contains("소나기"))return "cloud-rain";
        if(rain.Contains('눈'))return "cloud-snow";
        if(sky.StartsWith("맑음",StringComparison.Ordinal))return "sun";
        if(sky.StartsWith("구름 많음",StringComparison.Ordinal))return "cloud-sun";
        if(sky.StartsWith("흐림",StringComparison.Ordinal))return "cloud";
        return "cloud-off";
    }
    /// <summary>Highest rain chance in the day's two period sentences ('강수확률 최대 N%').</summary>
    public static int? MaxChance(WeatherDay day)
    {
        int? best=null;
        foreach(var period in new[]{day.Morning,day.Afternoon})
        {
            var match=System.Text.RegularExpressions.Regex.Match(period,@"강수확률 최대 (\d+)%");
            if(match.Success&&int.TryParse(match.Groups[1].Value,out int value))best=Math.Max(best??0,value);
        }
        return best;
    }
    /// <summary>The day's icon: rain or snow in either half first, then the cloudier sky.</summary>
    public static string DayIcon(WeatherDay day)
    {
        string?[] icons=[PeriodIcon(day.Morning),PeriodIcon(day.Afternoon)];
        string[] order=["cloud-rain","cloud-snow","cloud","cloud-sun","sun","cloud-off"];
        return order.FirstOrDefault(o=>icons.Contains(o))??"cloud-off";
    }
    /// <summary>Morning duck notice (7-7a): sky icon, 'min°/max°', rain chance (left out at 0%).</summary>
    public static DesktopAgent.Common.Notifications.DuckNotice MorningNotice(WeatherDay day,string speech)
    {
        var values=new List<DesktopAgent.Common.Notifications.DuckNoticeValue>();
        double? low=day.Minimum??day.RangeMinimum,high=day.Maximum??day.RangeMaximum;
        if(low is double l&&high is double h)values.Add(new($"{DesktopAgent.Common.Notifications.DuckNotice.Degrees(l)}/{DesktopAgent.Common.Notifications.DuckNotice.Degrees(h)}"));
        if(MaxChance(day) is int chance&&chance>0)values.Add(new($"{chance}%","accent-2-text"));
        return new("weather",DayIcon(day),"accent-2-text",values,speech,DesktopAgent.Common.Notifications.DuckNoticeTarget.Weather);
    }
    public static bool HasUpcoming(WeatherBatch batch,DateTimeOffset now)
    {
        var local=now.ToOffset(Korea);var end=new DateTimeOffset(local.Year,local.Month,local.Day,0,0,0,Korea).AddDays(3);
        return batch.Points.Any(p=>p.Time>=now.AddMinutes(-59)&&p.Time<end&&p.Category is "TMP" or "SKY" or "PTY");
    }
    private static string Period(WeatherPoint[] points)
    {
        int times=points.Where(p=>p.Category is "TMP" or "SKY" or "PTY").Select(p=>p.Time).Distinct().Count();
        if(times==0)return "예보 없음";
        var skies=points.Where(p=>p.Category=="SKY").Select(p=>p.Value).ToArray();
        string sky=skies.Length==0?"하늘 정보 없음":skies.Max() switch{1=>"맑음",3=>"구름 많음",4=>"흐림",_=>"하늘 정보 없음"};
        var rain=points.Where(p=>p.Category=="PTY").Select(p=>p.Value).Distinct().Order().ToArray();
        string label=rain.Length==0?"강수 정보 없음":rain.All(x=>x==0)?"강수 없음":string.Join("·",rain.Where(x=>x!=0).Select(x=>x switch{1=>"비",2=>"비/눈",3=>"눈",4=>"소나기",_=>"정보 없음"}));
        int rainCount=points.Count(p=>p.Category=="PTY");
        if(rainCount>0&&rainCount<times)label=rain.All(x=>x==0)?"강수 자료 일부 없음":label+" · 강수 자료 일부 없음";
        if(skies.Length>0&&skies.Length<times)sky+=" (일부 자료 없음)";
        var chances=points.Where(p=>p.Category=="POP").Select(p=>p.Value).ToArray();
        return sky+" · "+label+(chances.Length==0?"":" · 강수확률 최대 "+chances.Max().ToString("0",CultureInfo.InvariantCulture)+"%");
    }
}
