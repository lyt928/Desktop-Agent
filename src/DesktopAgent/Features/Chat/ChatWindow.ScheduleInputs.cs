using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.ScheduleAutomation;

namespace DesktopAgent.Features.Chat;

internal sealed partial class ChatWindow
{
    private CancellationTokenSource? importStop;
    internal Func<string?> ReadClipboardText { get; set; } = () => Clipboard.ContainsText() ? Clipboard.GetText() : null;

    private UIElement BuildPasteButton()
    {
        var button = MakeButton("붙여넣어 일정 만들기", BotBubble);
        button.Margin = new Thickness(14, 2, 14, 6);
        AutomationProperties.SetName(button, "직접 붙여넣은 한 문장으로 로컬 일정 초안 만들기");
        button.Click += (_, _) => PreviewClipboard();
        return button;
    }

    internal void PreviewClipboard()
    {
        if (closed || session is null || extracting || aiPending || CanForgetDrafts?.Invoke() == false) return;
        string? text;
        try { text = ReadClipboardText(); }
        catch { status.Text = "붙여넣을 텍스트를 읽지 못했습니다. 직접 입력하거나 다시 시도하세요."; return; }
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000)
        { status.Text = "복사한 텍스트가 없거나 너무 깁니다. 필요한 문장만 복사해 주세요. 최대 8,000자입니다."; return; }
        InvalidateCurrentDraft();
        var referenceTime = DateTimeOffset.UtcNow; string sourceRef = Guid.NewGuid().ToString("N");
        AddBotMessage("직접 붙여넣기 · 로컬 처리\n일정으로 만들 한 문장만 남기거나 드래그해 선택하세요. 가져온 원문은 대화 기록과 일정 본문에 저장하지 않습니다.", body =>
        {
            var panel = new StackPanel(); body.Children.Add(panel); pendingActionPanels.Add(panel);
            var input = Field(panel, "일정으로 만들 문장", text, multiline: true);
            var make = MakeButton("이 문장으로 일정 초안", UserBubble);
            var cancel = MakeButton("가져오기 취소", BotBubble);
            make.Click += async (_, _) =>
            {
                string chosen = string.IsNullOrWhiteSpace(input.SelectedText) ? input.Text.Trim() : input.SelectedText.Trim();
                var request = new ScheduleInput(chosen, WorkItemSource.Clipboard, sourceRef, referenceTime);
                try {
                    request.Validate(); input.Clear();
                    CompleteActionPanel(panel, "선택한 문장으로 초안을 요청했습니다. 가져온 원문은 보관하지 않습니다.");
                    await ImportScheduleAsync(request);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { status.Text = ex.Message; }
            };
            cancel.Click += (_, _) => { input.Clear(); CompleteActionPanel(panel, "가져온 내용을 버렸습니다. 저장하지 않았습니다."); };
            panel.Children.Add(make); panel.Children.Add(cancel);
        });
        status.Text = "버튼을 눌러 읽은 텍스트입니다. 아직 추출하거나 저장하지 않았습니다.";
    }

    internal async Task ImportScheduleAsync(ScheduleInput input)
    {
        await Ready;
        if (closed || session is null || session.Busy || extracting || aiPending || CanForgetDrafts?.Invoke() == false)
            throw new InvalidOperationException("진행 중인 확인/저장을 마친 뒤 다시 가져와 주세요.");
        input.Validate(); InvalidateCurrentDraft();
        using var stop = new CancellationTokenSource(); importStop = stop;
        extracting = true; Update(false);
        status.Text = "선택한 한 문장을 로컬 일정 초안으로 만들고 있어요. 외부 전송은 없습니다.";
        try
        {
            var result = await ScheduleInputFlow.ExtractAsync(input, eventExtractor, stop.Token);
            if (closed || stop.IsCancellationRequested) return;
            extraction = result;
            if (result.Draft is not null) AddScheduleCard(result);
            else AddBotMessage(result.Guidance, ManualCalendarRequested is not null ? AddManualButton : null);
            status.Text = result.Draft is null ? "일정을 찾지 못했습니다. 한 문장을 다시 선택하거나 캘린더에서 직접 입력하세요." : "가져온 문장의 초안입니다. 수정·확인 전에는 저장하지 않습니다.";
        }
        catch (OperationCanceledException) { if (!closed) status.Text = "가져오기를 취소했습니다. 저장하지 않았습니다."; }
        catch (Exception)
        {
            if (closed) return;
            status.Text = "선택한 자료를 확인하지 못했습니다. 원본·근거·현재 선택을 확인한 뒤 다시 가져와 주세요.";
            throw new InvalidOperationException(status.Text);
        }
        finally { if (ReferenceEquals(importStop, stop)) importStop = null; extracting = false; if (!closed) Update(false); }
    }
}
