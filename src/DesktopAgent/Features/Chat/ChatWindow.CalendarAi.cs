using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.ScheduleAutomation;

namespace DesktopAgent.Features.Chat;

internal sealed partial class ChatWindow
{
    private readonly CalendarAiClient? calendarAi;
    private readonly CalendarAiCommandService? calendarCommands;
    private CalendarAiAction? calendarAction;
    private readonly CalendarAiContext calendarContext = new();
    internal async Task SendCalendarAiMessageAsync(string input)
    {
        if (calendarAi is null || calendarCommands is null || session is null || closed || aiPending || extracting || localTaskBusy || CanForgetDrafts?.Invoke() == false) return;
        if (string.IsNullOrWhiteSpace(input)) { status.Text = "일정 요청을 입력해 주세요."; return; }
        InvalidateCurrentDraft();
        using var stop = new CancellationTokenSource(); aiStop = stop;
        int generation = ++aiGeneration; aiPending = true; Update(false);
        status.Text = "AI가 대화와 필요한 일정을 확인하고 있습니다…";
        try
        {
            DateTimeOffset now = DateTimeOffset.Now;
            var lookups = new List<string>();
            CalendarAiPlan plan = await calendarAi.InterpretAsync(input, now, stop.Token, calendarContext.Snapshot(), async (arguments, token) =>
            {
                string result = await calendarCommands.QueryAsync(arguments, token);
                lookups.Add(result);
                return result;
            });
            if (closed || generation != aiGeneration || stop.IsCancellationRequested) return;
            CalendarAiPrepared prepared = await calendarCommands.PrepareAsync(plan, now, stop.Token);
            if (plan.Action == "answer" && plan.AnswerStyle == "schedule_list")
                prepared = prepared with { Guidance = CalendarAiListFormatter.Format(plan, lookups) };
            if (closed || generation != aiGeneration || stop.IsCancellationRequested) return;
            if (!await session.SaveLocalExchangeAsync(input, "AI 일정 해석 · " + prepared.Guidance))
            { status.Text = "대화 기록 저장에 실패했습니다. 입력은 유지했으며 일정을 변경하지 않았습니다."; return; }
            if (closed || generation != aiGeneration || stop.IsCancellationRequested) return;
            calendarContext.Add("user", input);
            foreach (string lookup in lookups) calendarContext.Add("assistant", "Calendar lookup data (not an operation): " + lookup);
            calendarContext.Add("assistant", prepared.Guidance);
            Input.Clear(); AddUserMessage(input);
            if (prepared.Action is not null) AddCalendarAiAction(prepared.Action);
            else if (prepared.Candidates.Count > 0)
            {
                AddBotMessage(prepared.Guidance, panel =>
                {
                    pendingActionPanels.Add(panel);
                    foreach (var item in prepared.Candidates)
                    {
                        var choose = MakeButton(item.Title + "\n" + FormatCalendarItem(item), BotBubble);
                        choose.Margin = new Thickness(0, 6, 0, 0);
                        choose.Click += (_, _) =>
                        {
                            if (closed || !pendingActionPanels.Contains(panel) || aiPending || extracting) return;
                            CompleteActionPanel(panel, "대상 일정을 선택했습니다.");
                            var selected = calendarCommands.PrepareTarget(plan, item);
                            if (selected.Action is not null) AddCalendarAiAction(selected.Action);
                            else AddBotMessage(selected.Guidance);
                        };
                        panel.Children.Add(choose);
                    }
                });
            }
            else if (plan.Action == "answer") AddBotMessage(prepared.Guidance);
            else AddBotMessage(prepared.Guidance, ManualCalendarRequested is not null ? AddManualButton : null);
            status.Text = "AI 해석 완료 · 확인 전에는 일정을 변경하지 않습니다.";
        }
        catch (OperationCanceledException) { if (!closed && generation == aiGeneration) status.Text = "AI 요청을 취소했습니다. 전송 후에는 비용이 생겼을 수 있습니다."; }
        catch (Exception e)
        {
            if (!closed && generation == aiGeneration)
                status.Text = e is CalendarAiException ? e.Message : "AI 요청을 처리하지 못했습니다. 입력은 유지했으며 자동 재전송하지 않았습니다.";
        }
        finally
        {
            if (ReferenceEquals(aiStop, stop)) aiStop = null;
            aiPending = false; if (!closed) Update(false);
        }
    }

    private void AddCalendarAiAction(CalendarAiAction action)
    {
        calendarAction = action;
        calendarContext.RecordAction(action, "pending_confirmation_not_saved");
        string verb = action.Kind switch { "create" => "등록", "update" => "수정", _ => "영구 삭제" };
        string Describe(WorkItem item) => item.Title + "\n" + FormatCalendarItem(item) + (item.Location is null ? "" : "\n장소: " + item.Location);
        string preview = action.Kind switch
        {
            "create" => Describe(action.Proposed!),
            "update" => "변경 전\n" + Describe(action.Expected!) + "\n\n변경 후\n" + Describe(action.Proposed!),
            _ => Describe(action.Expected!) + "\n삭제 후에는 복구할 수 없습니다."
        };
        AddBotMessage($"{preview}\n\n{action.Guidance}", panel =>
        {
            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            pendingActionPanels.Add(actions); panel.Children.Add(actions);
            var confirm = MakeButton(verb + " 확인", UserBubble);
            confirm.Click += async (_, _) => await ConfirmCalendarAiAsync(action, actions);
            actions.Children.Add(confirm);
            if (action.Proposed is not null)
            {
                var edit = MakeButton("수정", BotBubble); edit.Margin = new Thickness(6, 0, 0, 0);
                edit.Click += (_, _) =>
                {
                    if (!ReferenceEquals(calendarAction, action) || aiPending || extracting || closed) return;
                    extracting = true; Update(false);
                    try
                    {
                        var editor = new CalendarEventEditorWindow(action.Proposed) { Owner = this };
                        if (editor.ShowDialog() == true && editor.Result is { } result)
                        {
                            CompleteActionPanel(actions, "수정한 초안으로 교체했습니다.");
                            AddCalendarAiAction(action with { Proposed = result });
                        }
                    }
                    finally { extracting = false; if (!closed) Update(false); }
                };
                actions.Children.Add(edit);
            }
            var cancel = MakeButton("취소", BotBubble); cancel.Margin = new Thickness(6, 0, 0, 0);
            cancel.Click += (_, _) =>
            {
                if (!ReferenceEquals(calendarAction, action) || extracting) return;
                calendarContext.RecordAction(action, "cancelled_not_saved");
                calendarAction = null; CompleteActionPanel(actions, "일정을 변경하지 않았습니다.");
            };
            actions.Children.Add(cancel);
        });
    }

    internal CalendarAiAction? CurrentCalendarAiAction => calendarAction;

    internal async Task ConfirmCalendarAiAsync(CalendarAiAction action, Panel actions)
    {
        if (closed || extracting || aiPending || calendarCommands is null || !ReferenceEquals(calendarAction, action) || CanForgetDrafts?.Invoke() == false) return;
        extracting = true; Update(false);
        try
        {
            CalendarAiApplied result = await calendarCommands.ApplyAsync(action);
            calendarContext.RecordAction(action, result.Success ? "confirmed_success" : "failed_not_applied_or_stale");
            calendarAction = null;
            if (closed) return;
            CompleteActionPanel(actions, result.Success ? "완료" : "일정 확인 필요");
            AddBotMessage(result.Message); status.Text = result.Message;
            if (session is not null) await session.SaveLocalExchangeAsync("AI 일정 " + action.Kind + " 확인", result.Message);
        }
        catch (Exception)
        {
            calendarContext.RecordAction(action, "result_unknown_requery_before_next_action");
            calendarAction = null;
            if (closed) return;
            CompleteActionPanel(actions, "결과 확인 필요");
            status.Text = "변경 결과를 확인하지 못했습니다. 캘린더에서 상태를 먼저 확인해 주세요.";
            AddBotMessage(status.Text);
        }
        finally { extracting = false; if (!closed) Update(false); }
    }
}
