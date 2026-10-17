using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed class ScheduleRegistration
{
    private readonly IWorkItemProvider provider;
    private WorkItem? attempt;
    public ScheduleDraft Draft { get; }
    public Guid Id { get; }
    public bool Busy { get; private set; }
    public bool Saved { get; private set; }
    public bool Cancelled { get; private set; }
    public bool Frozen => attempt is not null;
    public string DisplayTitle => attempt?.Title??Draft.Title;
    public DateTimeOffset? DisplayStart => attempt?.StartAt??Draft.Start;
    public DateTimeOffset? DisplayEnd => attempt?.EndAt??Draft.End;
    public string Notice { get; private set; }="모형 후보 · 등록 전입니다. 제목과 날짜·시간을 확인하세요.";
    public ScheduleRegistration(ScheduleDraft draft,IWorkItemProvider provider)
    {
        Draft=draft; this.provider=provider;
        Id=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("chat-schedule:"+draft.SourceRef)).AsSpan(0,16));
    }
    public void Cancel() { if(Busy||Saved) return; Cancelled=true; Notice=Frozen ? "확인 창을 닫았습니다. 저장 결과가 불확실하면 캘린더에서 확인하세요." : "등록하지 않고 취소했습니다."; }
    public async Task<bool> SaveAsync(string title,string start,string end)
    {
        if(Busy||Cancelled) return false;
        if(Saved) return true;
        if(attempt is null) {
            if(Draft.TimeZone!="Asia/Seoul" || !AiRequestIds.TryGetIssuedAt(Draft.SourceRef,out _) || string.IsNullOrWhiteSpace(title)||title.Trim().Length>300 || !Parse(start,out var from)||!Parse(end,out var to)||to<=from) {
                Notice="제목과 서울 날짜·시각(yyyy-MM-dd HH:mm)을 입력하세요. 종료는 시작보다 뒤여야 합니다."; return false;
            }
            attempt=new WorkItem { Id=Id,Type=WorkItemType.Event,Title=title.Trim(),StartAt=from,EndAt=to,TimeZoneId="Asia/Seoul",Source=WorkItemSource.Chat,Status=WorkItemStatus.Confirmed,RemindAt=from.AddMinutes(-10) };
        }
        Busy=true; Notice="로컬에 저장 중입니다.";
        try {
            await provider.InitializeAsync();
            var stored=await provider.GetAsync(Id);
            if(stored is null) { await provider.CreateAsync(attempt); stored=await provider.GetAsync(Id); }
            if(stored is null||!Matches(stored,attempt)) { Notice="같은 번호의 다른 기록을 발견했습니다. 덮어쓰지 않았습니다."; return false; }
            Saved=true; Notice="로컬 캘린더에 등록했습니다. 시작 10분 전 알림이 적용됩니다."; return true;
        } catch(Exception) {
            Notice="저장 결과를 확인하지 못했습니다. 입력을 유지합니다. 재시도하면 같은 번호로 확인하며 중복 등록하지 않습니다."; return false;
        } finally { Busy=false; }
    }
    private static bool Parse(string text,out DateTimeOffset instant)
    {
        instant=default;
        if(!DateTime.TryParseExact(text,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)) return false;
        var zone=TimeZoneInfo.FindSystemTimeZoneById("Asia/Seoul");
        local=DateTime.SpecifyKind(local,DateTimeKind.Unspecified);
        if(zone.IsInvalidTime(local)||zone.IsAmbiguousTime(local)) return false;
        try { instant=new DateTimeOffset(local,zone.GetUtcOffset(local)); return instant> DateTimeOffset.MinValue.AddDays(1); }
        catch(ArgumentException) { return false; }
    }
    private static bool Matches(WorkItem a,WorkItem b) => a.Id==b.Id&&a.Title==b.Title&&a.StartAt==b.StartAt&&a.EndAt==b.EndAt&&a.RemindAt==b.RemindAt&&a.TimeZoneId==b.TimeZoneId&&a.Source==b.Source&&a.Type==b.Type&&a.Status==b.Status&&!a.AllDay&&a.Body is null&&a.Location is null&&a.RecurrenceRule is null;
}
