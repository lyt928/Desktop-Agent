using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Chat;

internal sealed class ChatSession : IDisposable
{
    private readonly MockAiService service;
    private readonly MockUsageLedger ledger;
    private readonly ChatHistory history;
    private readonly SemaphoreSlim historyGate = new(1,1);
    private CancellationTokenSource? pending;
    private int generation;
    public bool Busy { get; private set; }
    public ScheduleDraft? Draft { get; private set; }
    public string Notice { get; private set; } = "모형 · 외부 전송/실제 비용 없음";
    public ChatSession(MockAiService service, MockUsageLedger ledger, ChatHistory history) { this.service=service; this.ledger=ledger; this.history=history; }
    public static Task<ChatSession> CreateAsync(string root) => Task.Run(() => {
        var ledger = new MockUsageLedger(Path.Combine(root,"mock-usage.db"));
        return new ChatSession(new MockAiService(ledger,new FixedMockAiProvider()),ledger,new ChatHistory(Path.Combine(root,"chat-history.db")));
    });
    public async Task<IReadOnlyList<ChatExchange>> ReadAsync()
    {
        await historyGate.WaitAsync();
        try { return await Task.Run(()=>history.Read(DateTimeOffset.UtcNow)); }
        finally { historyGate.Release(); }
    }
    public async Task<bool> SaveLocalExchangeAsync(string input, string answer)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 8000 || string.IsNullOrWhiteSpace(answer)) return false;
        var now=DateTimeOffset.UtcNow;
        var result=new AiResult(AiRequestIds.Create(now),AiStatus.Answer,answer);
        await historyGate.WaitAsync();
        try {
            await Task.Run(()=>history.Save(new ChatExchange(input,result),DateTimeOffset.UtcNow));
            Notice="로컬 대화를 저장했습니다.";
            return true;
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ArgumentException) {
            Notice="로컬 대화 저장에 실패했습니다.";
            return false;
        } finally { historyGate.Release(); }
    }
    public async Task<AiResult?> SendAsync(string input, string operation)
    {
        if(Busy) return null;
        Busy=true; Draft=null;
        var revision=generation; var stop=new CancellationTokenSource(); pending=stop;
        try {
            if(string.IsNullOrWhiteSpace(input)) { Notice="내용을 입력하세요."; return null; }
            var now=DateTimeOffset.UtcNow;
            var request=new AiRequest(AiRequestIds.Create(now),operation,1,input,now,"Asia/Seoul",now.AddSeconds(30));
            var result=await service.SendAsync(new MockAccess("local-chat-mock"),request,stop.Token);
            if(revision!=generation || stop.IsCancellationRequested) return null;
            if(result.Status is AiStatus.Answer or AiStatus.Draft or AiStatus.NeedsInput) {
                await historyGate.WaitAsync();
                try {
                    if(revision!=generation || stop.IsCancellationRequested) return null;
                    await Task.Run(()=>history.Save(new ChatExchange(input,result),DateTimeOffset.UtcNow));
                } finally { historyGate.Release(); }
                if(revision!=generation || stop.IsCancellationRequested) return null;
                Draft=result.Draft;
                Notice=result.Draft is null ? "모형 답변 · 작업을 실행하지 않았습니다." : "모형 초안 · 아직 등록하지 않았습니다.";
            } else Notice = result.Status switch {
                AiStatus.Cancelled => "요청을 취소했습니다.",
                AiStatus.PendingSettlement => "결과를 확인할 수 없습니다. 자동 재요청하지 않습니다.",
                _ => result.ErrorCode=="budget_exceeded" ? "모형 사용량 한도에 도달했습니다. 실제 과금은 없습니다." : "요청을 처리하지 못했습니다. 입력 길이·허용 작업·저장 상태를 확인하세요."
            };
            return result;
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) {
            Notice="로컬 대화 저장에 실패했습니다. 입력을 보존했습니다."; return null;
        } finally { Busy=false; if(ReferenceEquals(pending,stop)) pending=null; stop.Dispose(); }
    }
    public void Cancel() { generation++; pending?.Cancel(); Draft=null; Notice="취소했습니다. 늦게 도착한 결과는 표시하지 않습니다."; }
    public async Task ClearAsync()
    {
        Cancel(); await historyGate.WaitAsync();
        try { await Task.Run(history.Clear); Notice="대화를 지웠습니다. 확정 일정과 본문 없는 사용량 기록은 유지됩니다."; }
        finally { historyGate.Release(); }
    }
    public async Task PruneAsync()
    {
        await historyGate.WaitAsync();
        try { await Task.Run(()=> { history.Prune(DateTimeOffset.UtcNow); ledger.Read(new MockPolicy(),DateTimeOffset.UtcNow); }); }
        finally { historyGate.Release(); }
    }
    public void Dispose() => Cancel();
    internal async Task DrainHistoryAsync()
    {
        await historyGate.WaitAsync();
        historyGate.Release();
    }
}
