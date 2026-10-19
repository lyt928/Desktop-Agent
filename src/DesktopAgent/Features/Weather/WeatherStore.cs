using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Weather;

public sealed record WeatherPreferences(string Region="서울",bool Daily=false,string Time="08:00",DateTimeOffset? EnabledAt=null)
{
    public bool Valid=>WeatherRegion.All.Any(x=>x.Id==Region)&&TimeOnly.TryParseExact(Time,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)&&(!Daily||EnabledAt.HasValue);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WeatherState
{
    public int Version {get;init;}=1;
    public WeatherPreferences Preferences {get;init;}=new();
    public Dictionary<string,WeatherBatch> Batches {get;init;}=new();
    public string QuotaDay {get;init;}="";
    public int Requests {get;init;}
    public DateTimeOffset RetryAfter {get;init;}
    public string LastNotifiedDay {get;init;}="";
}
public sealed class WeatherStore(string path)
{
    public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopAgent","weather.json");
    public Task<FileStream> AcquireAsync()=>Task.Run(()=>
    {Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);return new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);});
    public Task<WeatherState> LoadAsync()=>Task.Run(()=>
    {
        if(!File.Exists(path))return new WeatherState();
        if(new FileInfo(path).Length>5_000_000)throw new InvalidDataException();
        var state=JsonSerializer.Deserialize<WeatherState>(File.ReadAllBytes(path))??throw new InvalidDataException();
        bool Day(string d)=>d==""||DateOnly.TryParseExact(d,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _);
        if(state.Version!=1||state.Preferences?.Valid!=true||state.Requests is <0 or >60||state.Requests>0&&state.QuotaDay==""||!Day(state.QuotaDay)||!Day(state.LastNotifiedDay)||
            state.Batches is null||state.Batches.Count>18||state.Batches.Any(p=>!WeatherForecast.Valid(p.Value)||p.Key!=Key(p.Value.Region,p.Value.IssuedAt)))throw new InvalidDataException();
        return state;
    });
    public static string Key(string region,DateTimeOffset issue)=>region+"/"+issue.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
    public Task SaveAsync(WeatherState state)=>Task.Run(()=>
    {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,state);file.Flush(true);}
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    });
}
