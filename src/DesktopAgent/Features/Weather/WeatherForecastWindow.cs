using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace DesktopAgent.Features.Weather;

public sealed class WeatherForecastWindow:DesktopAgent.Appearance.ProductWindow
{
    private readonly WeatherService service;
    private readonly ComboBox region=new(){ItemsSource=WeatherRegion.All.Select(x=>x.Id).ToArray(),Width=100};
    private readonly CheckBox daily=new(){Content="매일 날씨 안내",Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBox time=new(){Width=100,Text="08:00",VerticalContentAlignment=VerticalAlignment.Center};
    private readonly TextBlock status=Text("",13),source=Text("",12),freshness=Text("",14);
    private readonly StackPanel forecasts=new();
    private readonly Button refresh,save;
    private bool closed;
    public Task Ready {get;}
    public WeatherForecastWindow(WeatherService service)
    {
        this.service=service;Title="날씨 안내";Width=Math.Min(510,SystemParameters.WorkArea.Width-24);Height=Math.Min(720,SystemParameters.WorkArea.Height-24);
        MinWidth=Math.Min(370,Width);MinHeight=Math.Min(480,Height);WindowStartupLocation=WindowStartupLocation.CenterScreen;
        var layout=new Grid{Margin=new Thickness(20)};
        layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var header=new StackPanel();header.Children.Add(Text("지역별 3일 예보",21));
        header.Children.Add(Text("선택 지역 대표 지점의 기상청 단기예보입니다.",13));
        var selection=new WrapPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,8)};
        AutomationProperties.SetName(region,"날씨 조회 지역");AutomationProperties.SetName(time,"매일 날씨 안내 시각 HH:mm");AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        selection.Children.Add(region);refresh=Button("선택 지역 조회",QueryAsync);refresh.Margin=new Thickness(8,0,0,0);selection.Children.Add(refresh);
        var cancel=Button("조회 취소",()=>{service.Cancel();return Task.CompletedTask;});cancel.Margin=new Thickness(8,0,0,0);selection.Children.Add(cancel);header.Children.Add(selection);
        header.Children.Add(freshness);header.Children.Add(source);layout.Children.Add(header);
        var scroll=new ScrollViewer{Content=forecasts,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,12,0,12)};Grid.SetRow(scroll,1);layout.Children.Add(scroll);
        var footer=new StackPanel();var settings=new WrapPanel{Orientation=Orientation.Horizontal};settings.Children.Add(daily);settings.Children.Add(time);
        save=Button("안내 설정 저장",SaveAsync);save.Margin=new Thickness(8,0,0,0);settings.Children.Add(save);footer.Children.Add(settings);
        footer.Children.Add(Text("매일 안내는 켠 경우에만 동작합니다. 시각이 지났으면 내일부터 적용합니다.\n앱 실행 중 한국시간 기준이며 숨김·집중 중에는 안내를 보류합니다.",12));
        status.Margin=new Thickness(0,10,0,0);footer.Children.Add(status);Grid.SetRow(footer,2);layout.Children.Add(footer);Content=layout;
        service.Changed+=Render;Closed+=(_,_)=>{closed=true;service.Changed-=Render;service.Cancel();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){if(service.Busy)service.Cancel();else Close();e.Handled=true;}};
        Ready=InitializeAsync();
    }
    private async Task InitializeAsync()
    {
        await service.Ready;if(closed)return;region.SelectedValue=service.Preferences.Region;daily.IsChecked=service.Preferences.Daily;time.Text=service.Preferences.Time;Render();
    }
    private static TextBlock Text(string value,double size)=>new(){Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)};
    private static Button Button(string label,Func<Task> action)
    {
        var button=new Button{Content=label,Padding=new Thickness(9,6,9,6)};
        button.Click+=async(_,_)=>{try{await action();}catch{ /* Service owns secret-free diagnostics. */ }};return button;
    }
    private async Task QueryAsync()
    {
        if(service.Busy)return;
        if(await service.SavePreferencesAsync(region.SelectedValue as string??"",service.Preferences.Daily,service.Preferences.Time))await service.RefreshAsync();
    }
    private Task SaveAsync()=>service.SavePreferencesAsync(region.SelectedValue as string??"",daily.IsChecked==true,time.Text.Trim());
    private void Render()
    {
        if(closed)return;
        if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(Render);return;}
        refresh.IsEnabled=save.IsEnabled=region.IsEnabled=daily.IsEnabled=time.IsEnabled=!service.Busy;
        status.Text=service.Message;forecasts.Children.Clear();
        if(service.Batch is not {} batch)
        {freshness.Text="아직 저장된 예보가 없습니다.";source.Text="지역을 선택해 조회하세요. 기상특보는 이 화면에 포함되지 않습니다.";return;}
        freshness.Text=service.Stale?"이전 발표의 예보 · 최신 자료가 아닙니다.":"앱 갱신 기준의 최신 발표 예보";
        source.Text=$"{batch.Region} · 출처: 기상청\n발표 {batch.IssuedAt.ToOffset(WeatherForecast.Korea):yyyy-MM-dd HH:mm} · 조회 {batch.CollectedAt.ToOffset(WeatherForecast.Korea):MM-dd HH:mm} (한국시간)";
        int index=0;
        foreach(var day in service.Days)
        {
            string label=new[]{"오늘","내일","모레"}[index++];var row=new StackPanel{Margin=new Thickness(0,0,0,14)};
            row.Children.Add(Text(label+" · "+day.Date.ToString("MM-dd ddd",CultureInfo.GetCultureInfo("ko-KR")),17));
            row.Children.Add(Text("오전  "+day.Morning,14));row.Children.Add(Text("오후  "+day.Afternoon,14));row.Children.Add(Text(day.OfficialTemperatures,14));
            if(day.HourlyRange!="")row.Children.Add(Text(day.HourlyRange,12));
            forecasts.Children.Add(row);
        }
        forecasts.Children.Add(Text("하늘은 각 시간대 중 가장 흐린 상태, 강수는 예보된 종류와 최대 확률을 표시합니다. ‘제공 시간대 기온’은 하루 전체의 최저·최고와 다릅니다.",12));
        forecasts.Children.Add(Text("기상특보는 별도 후속 기능입니다.",12));
        forecasts.Children.Add(Text("자료 준비 시간을 고려해 발표 후20분이 지난 회차를 조회합니다.",12));
    }
}
