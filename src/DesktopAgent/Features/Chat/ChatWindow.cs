using System;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Chat;

internal sealed class ChatWindow : Window
{
    private ChatSession? session;
    private bool closed;
    internal readonly TextBox Input = new() { AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=80,MaxLength=8000,Margin=new Thickness(0,8,0,8) };
    private readonly TextBox transcript = new() { IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly TextBlock status = new() { TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5) };
    private readonly Button answer = new() { Content="모형 답변" };
    private readonly Button draft = new() { Content="일정 초안 만들기" };
    private readonly Button review = new() { Content="초안 확인" };
    public Action<ScheduleDraft>? ReviewRequested { get; set; }
    public Action? ForgetDrafts { get; set; }
    public Func<bool>? CanForgetDrafts { get; set; }
    internal Task Ready { get; }
    internal ScheduleDraft? CurrentDraft => session?.Draft;
    public ChatWindow(Func<Task<ChatSession>> create)
    {
        Title="채팅 · 로컬 모형"; Width=480; Height=620; MinWidth=400; MinHeight=450;
        var layout=new DockPanel { Margin=new Thickness(16) }; Content=layout;
        var header=new TextBlock { Text="모형 · 외부 전송/실제 비용 없음\n서울 시간 기준 · 입력마다 독립 처리 · 예제 외 문장은 정보 확인 필요\n대화는 로컬에 최대 30일 보관합니다.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8) };
        DockPanel.SetDock(header,Dock.Top); layout.Children.Add(header);
        var footer=new StackPanel(); DockPanel.SetDock(footer,Dock.Bottom); layout.Children.Add(footer);
        footer.Children.Add(Input);
        var buttons=new WrapPanel(); footer.Children.Add(buttons);
        var example=new Button { Content="예제 넣기" }; example.Click+=(_,_)=>Input.Text=FixedMockAiProvider.ExactSchedule;
        var cancel=new Button { Content="요청 취소" }; cancel.Click+=(_,_)=> { if(CanForgetDrafts?.Invoke()==false) return; session?.Cancel(); ForgetDrafts?.Invoke(); Update(); };
        var clear=new Button { Content="대화 지우기" }; clear.Click+=async(_,_)=>await ClearAsync();
        foreach(var button in new[]{example,answer,draft,review,cancel,clear}) { button.Margin=new Thickness(2); button.Padding=new Thickness(7,5,7,5); buttons.Children.Add(button); }
        answer.Click+=async(_,_)=>await SendAsync("chat.answer"); draft.Click+=async(_,_)=>await SendAsync("schedule.draft");
        review.Click+=(_,_)=> { if(session?.Draft is ScheduleDraft candidate) ReviewRequested?.Invoke(candidate); };
        footer.Children.Add(status); layout.Children.Add(transcript);
        Closed+=(_,_)=> { closed=true; session?.Dispose(); ForgetDrafts?.Invoke(); };
        Closing+=(_,e)=> { if(CanForgetDrafts?.Invoke()==false) e.Cancel=true; };
        Update(); Ready=InitializeAsync(create);
    }
    private async Task InitializeAsync(Func<Task<ChatSession>> create)
    {
        try { session=await create(); if(closed) { session.Dispose(); return; } await session.PruneAsync(); await RefreshAsync(); }
        catch(Exception) { status.Text="모형 저장소를 열지 못했습니다. 창을 닫고 다시 시도하세요."; }
        Update(false);
    }
    private void Update(bool notice=true)
    {
        answer.IsEnabled=draft.IsEnabled=Input.IsEnabled=session is not null&&!session.Busy;
        review.IsEnabled=session?.Draft is not null && ReviewRequested is not null;
        if(notice) status.Text=session?.Notice??"불러오는 중";
    }
    internal async Task SendAsync(string operation)
    {
        if(session is null||session.Busy||CanForgetDrafts?.Invoke()==false) return;
        ForgetDrafts?.Invoke();
        var pending=session.SendAsync(Input.Text,operation); Update();
        var result=await pending;
        if(closed) return;
        if(result?.Status is AiStatus.Answer or AiStatus.Draft or AiStatus.NeedsInput) Input.Clear();
        Update(); await RefreshAsync();
    }
    internal async Task ClearAsync()
    {
        if(session is null||CanForgetDrafts?.Invoke()==false) return;
        ForgetDrafts?.Invoke();
        try { await session.ClearAsync(); Input.Clear(); transcript.Clear(); }
        catch(Exception) { status.Text="대화 삭제에 실패했습니다. 다시 시도하세요."; return; }
        Update();
    }
    private async Task RefreshAsync()
    {
        if(session is null) return;
        try {
            var rows=await session.ReadAsync(); if(closed) return;
            var text=new StringBuilder();
            foreach(var row in rows) {
                text.AppendLine("나: "+row.Input);
                text.AppendLine("모형: "+(row.Result.Answer??(row.Result.Status==AiStatus.NeedsInput ? "날짜·시작·종료를 확인해야 합니다. 아직 등록하지 않았습니다." : "일정 후보를 만들었습니다. 등록 여부는 캘린더에서 확인하세요.")));
                text.AppendLine();
            }
            transcript.Text=text.ToString(); transcript.ScrollToEnd();
        } catch(Exception) { status.Text="대화 기록을 읽지 못했습니다."; }
    }
}
