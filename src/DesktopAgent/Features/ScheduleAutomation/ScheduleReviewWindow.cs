using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed class ScheduleReviewWindow : Window
{
    internal ScheduleRegistration Registration { get; }
    internal TextBox TitleInput { get; }=new(){MaxLength=300};
    internal TextBox StartInput { get; }=new();
    internal TextBox EndInput { get; }=new();
    private readonly Button save=new(){Content="확인하고 등록",Padding=new Thickness(12,6,12,6)};
    private readonly TextBlock notice=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,8)};
    public ScheduleReviewWindow(ScheduleRegistration registration)
    {
        Registration=registration; Title="일정 확인 · 모형"; Width=420; SizeToContent=SizeToContent.Height; ResizeMode=ResizeMode.NoResize;
        var panel=new StackPanel{Margin=new Thickness(20)}; Content=panel;
        panel.Children.Add(new TextBlock{Text="모형 후보 · 외부 전송 없음\n서울 시간 · 시작 10분 전 알림\n등록 버튼을 누르기 전에는 일정이 저장되지 않습니다.",TextWrapping=TextWrapping.Wrap});
        foreach(var pair in new[]{("제목",TitleInput),("시작 (yyyy-MM-dd HH:mm)",StartInput),("종료 (yyyy-MM-dd HH:mm)",EndInput)}) {
            panel.Children.Add(new TextBlock{Text=pair.Item1,Margin=new Thickness(0,10,0,4)}); panel.Children.Add(pair.Item2);
        }
        TitleInput.Text=registration.DisplayTitle; StartInput.Text=Format(registration.DisplayStart); EndInput.Text=Format(registration.DisplayEnd);
        panel.Children.Add(notice); var buttons=new StackPanel{Orientation=Orientation.Horizontal}; panel.Children.Add(buttons); buttons.Children.Add(save);
        var close=new Button{Content="닫기 / 취소",Margin=new Thickness(8,0,0,0),Padding=new Thickness(12,6,12,6)}; buttons.Children.Add(close);
        save.Click+=async(_,_)=>await SaveAsync(); close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{ if(registration.Busy) e.Cancel=true; else registration.Cancel(); }; Update();
    }
    private static string Format(DateTimeOffset? value) => value is null ? "" : TimeZoneInfo.ConvertTime(value.Value,TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul")).ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture);
    private void Update()
    {
        TitleInput.IsReadOnly=StartInput.IsReadOnly=EndInput.IsReadOnly=Registration.Frozen||Registration.Cancelled;
        save.IsEnabled=!Registration.Busy&&!Registration.Saved&&!Registration.Cancelled;
        save.Content=Registration.Frozen&&!Registration.Saved?"같은 내용으로 재시도":"확인하고 등록"; notice.Text=Registration.Notice;
    }
    internal async Task SaveAsync() { var pending=Registration.SaveAsync(TitleInput.Text,StartInput.Text,EndInput.Text); Update(); await pending; Update(); }
}
