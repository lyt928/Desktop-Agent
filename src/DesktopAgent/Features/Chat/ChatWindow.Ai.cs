using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.ScheduleAutomation;

namespace DesktopAgent.Features.Chat;

internal sealed partial class ChatWindow
{
    public Func<AiRequest, CancellationToken, Task<AiResult>>? AiSend { get; set; }
    private CancellationTokenSource? aiStop;
    private bool aiPending;
    private int aiGeneration;
    private readonly Button aiButton = new() { Content = "AI로 초안 만들기", Margin = new Thickness(14, 0, 6, 5), Padding = new Thickness(8, 4, 8, 4) };
    private readonly Button aiCancel = new() { Content = "AI 요청 취소", Visibility = Visibility.Collapsed, Padding = new Thickness(8, 4, 8, 4) };

    private UIElement BuildAiActions()
    {
        var row = new WrapPanel(); row.Children.Add(aiButton); row.Children.Add(aiCancel);
        AutomationProperties.SetName(aiButton, "현재 문장만 AI로 보내 초안 만들기");
        aiButton.Click += (_, _) => PreviewAi();
        aiCancel.Click += (_, _) => { CancelAi(); status.Text = "요청을 취소했습니다. 전송 후 취소는 비용이 생길 수 있으며 늦은 결과는 버립니다. 자동 재전송하지 않습니다."; Update(false); };
        return row;
    }

    internal void PreviewAi()
    {
        if (AiSend is null || session is null || aiPending || extracting || CanForgetDrafts?.Invoke() == false) return;
        string text = Input.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) { status.Text = "AI로 보낼 문장을 먼저 입력하세요."; return; }
        if (DateTimeOffset.UtcNow >= TaskAiContract.ExpiresAt) { status.Text = "승인된 AI 시험 기간이 끝났습니다. 새 예산과 기간을 확인해야 합니다."; return; }
        InvalidateCurrentDraft();
        AddBotMessage("보낼 현재 문장:\n" + text + "\n\nOpenAI · gpt-4.1-mini · 기본 공급자 보관\n대화 기록·파일 목록/본문·음성은 전송하지 않습니다.\n기존 시험 총 10건/$0.10 공유 · 요청 최대 예약 $0.0048\n2026-10-26 00:00(한국) 만료. 응답은 초안이며 저장/실행하지 않습니다.", panel =>
        {
            pendingActionPanels.Add(panel);
            var confirm = MakeButton("이 문장 전송", UserBubble);
            var cancel = MakeButton("전송 안 함", BotBubble);
            confirm.Click += async (_, _) =>
            {
                if (text != Input.Text.Trim()) { status.Text = "입력이 바뀌었습니다. AI로 초안 만들기를 다시 눌러 전송 문장을 확인하세요."; return; }
                await SendAiAsync(text);
            };
            cancel.Click += (_, _) => CompleteActionPanel(panel, "전송하지 않았습니다.");
            panel.Children.Add(confirm); panel.Children.Add(cancel);
        });
        status.Text = "전송할 문장과 공유 시험 한도를 확인하세요. 아직 외부로 보내지 않았습니다.";
    }

    private void CancelAi() { aiGeneration++; aiStop?.Cancel(); }

    internal async Task SendAiAsync(string text)
    {
        if (AiSend is null || session is null || aiPending || extracting || closed || CanForgetDrafts?.Invoke() == false) return;
        if (text != Input.Text.Trim() || string.IsNullOrWhiteSpace(text)) return;
        InvalidateCurrentDraft();
        using var stop = new CancellationTokenSource(); aiStop = stop;
        int version = ++aiGeneration; aiPending = true; Update(false);
        var now = DateTimeOffset.UtcNow;
        var request = new AiRequest(AiRequestIds.Create(now), "task.draft", 1, text, now, "Asia/Seoul",
            now.AddSeconds(100), TaskAiContract.Scope, Mode: "live");
        status.Text = "현재 문장만 AI로 전송 중입니다. 저장/실행하지 않으며 자동 재요청하지 않습니다.";
        try
        {
            var result = await AiSend(request, stop.Token);
            if (closed || version != aiGeneration || stop.IsCancellationRequested) return;
            if (result.RequestId != request.RequestId || result.Status != AiStatus.Draft || result.TaskDraft is not { } draft || !draft.Valid() || result.Draft is not null || result.Answer is not null)
            {
                status.Text = result.ErrorCode == "budget_exceeded" ? "공유 시험 예산/횟수 한도에 도달했습니다. 입력은 유지했습니다."
                    : "AI 결과를 확인하지 못했거나 허용 형식이 아닙니다. 입력을 유지했습니다. 전송된 요청은 비용이 생길 수 있으니 자동 재전송하지 않습니다.";
                return;
            }
            string notice = "AI 초안 · 아직 저장/실행하지 않았습니다.";
            if (!await session.SaveLocalExchangeAsync(text, notice + "\n" + draft.Title + "\n" + draft.Guidance)) { status.Text = "AI 응답을 받았지만 기록 저장에 실패했습니다. 입력을 유지했으며 작업을 저장하지 않았습니다. 재전송은 추가 비용이 생길 수 있습니다."; return; }
            if (closed || version != aiGeneration || stop.IsCancellationRequested) return;
            Input.Clear(); AddUserMessage(text);
            ShowAiDraft(draft, request.RequestId);
            string cost = result.SettledMicroUsd is long settled ? $" · 추정 비용 ${settled / 1_000_000m:0.000000}" : " · 비용 미정산";
            status.Text = notice + cost + " (계정 청구 확인과 별개)";
        }
        catch (OperationCanceledException) { if (!closed && version == aiGeneration) status.Text = "취소했습니다. 자동 재전송하지 않습니다."; }
        catch (Exception) { if (!closed && version == aiGeneration) status.Text = "AI 연결에 실패했습니다. 키 설정·중계 실행 파일·시험 기간을 확인하세요. 입력은 유지하며 자동 재전송하지 않습니다."; }
        finally
        {
            if (ReferenceEquals(aiStop, stop)) aiStop = null;
            aiPending = false; if (!closed) Update(false);
        }
    }

    private void ShowAiDraft(AiTaskDraft draft, string requestId)
    {
        if (draft.Kind is "answer" or "needs_input")
        { AddBotMessage("AI 참고 답변 · 작업을 실행하지 않았습니다.\n" + draft.Title + "\n" + draft.Guidance); return; }
        DateOnly? date = draft.Date is null ? null : DateOnly.ParseExact(draft.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        TimeOnly? time = draft.Time is null ? null : TimeOnly.ParseExact(draft.Time, "HH:mm", CultureInfo.InvariantCulture);
        if (draft.Kind == "schedule")
        {
            if (!CalendarEventDraft.TryCreate(draft.Title, date!.Value, time,
                TimeOnly.ParseExact(draft.EndTime!, "HH:mm", CultureInfo.InvariantCulture), "Asia/Seoul", requestId, out var calendar, out _))
            { AddBotMessage("일정 필드를 확인하지 못했어요. 캘린더에서 직접 입력해 주세요.", ManualCalendarRequested is not null ? AddManualButton : null); return; }
            extraction = new(EventExtractionStatus.DraftReady, calendar, Array.Empty<EventDraftField>(), "AI 일정 초안 · 확인 후 등록하세요.")
                { Method = EventExtractionMethod.Ai, ReferenceTime = DateTimeOffset.UtcNow };
            AddScheduleCard(extraction); return;
        }
        if (taskTools is null) { AddBotMessage("해당 도구가 연결되지 않았습니다. 작업을 실행하지 않았습니다."); return; }
        var kind = draft.Kind switch { "todo" => LocalTaskKind.Todo, "memo" => LocalTaskKind.Memo, "timer" => LocalTaskKind.Timer, _ => LocalTaskKind.FileRule };
        string? category = taskTools.Storage.Categories.SingleOrDefault(c => c.Name.Equals(draft.Category, StringComparison.OrdinalIgnoreCase))?.Id;
        AddLocalTaskCard(new LocalTaskDraft(Guid.ParseExact(requestId.Split(':')[1], "N"), kind, draft.Title,
            date, time, Seconds: draft.Seconds ?? 0, Extension: draft.Extension, CategoryId: category),
            "AI 초안 · 내용과 종류를 확인하세요. " + draft.Guidance);
    }
}
