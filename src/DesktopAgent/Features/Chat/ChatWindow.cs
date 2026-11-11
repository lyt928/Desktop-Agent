using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DesktopAgent.Character;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.ScheduleAutomation;

namespace DesktopAgent.Features.Chat;

internal sealed partial class ChatWindow : DesktopAgent.Appearance.ProductWindow
{
    private static readonly Brush ChatBackground = Appearance.AppTheme.Brush("hover");
    private static readonly Brush UserBubble = Appearance.AppTheme.Brush("selected");
    private static readonly Brush BotBubble = Appearance.AppTheme.Brush("hover");

    private ChatSession? session;
    private readonly IEventExtractor eventExtractor;
    private readonly LocalEventDeletionService? deletionService;
    private readonly ChatWorkState work = new();
    private bool closed => work.IsClosed;
    private bool extracting => work.IsProcessing;
    private EventExtractionResult? extraction;
    private ImageSource? avatar;
    private readonly List<Panel> pendingActionPanels = new();

    internal readonly TextBox Input = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 42,
        MaxHeight = 96,
        MaxLength = 8000,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(10, 8, 10, 8),
        BorderThickness = new Thickness(0),
        Background = Appearance.AppTheme.Brush("hover")
    };

    private readonly Button send = new() { Content = "전송", MinWidth = 64, MinHeight = 42 };
    private readonly Button clear = new() { Content = "대화 지우기", Padding = new Thickness(10, 5, 10, 5) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted") };
    private readonly StackPanel messages = new();
    private readonly ScrollViewer conversation = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Background = ChatBackground,
        Padding = new Thickness(12, 10, 12, 10)
    };

    public Action<EventExtractionResult>? ReviewRequested { get; set; }
    public Func<EventExtractionResult, Task<(bool Success, string Message)>>? RegisterRequested { get; set; }
    public Action? ManualCalendarRequested { get; set; }
    public Action? ForgetDrafts { get; set; }
    public Func<bool>? CanForgetDrafts { get; set; }
    internal Task Ready { get; }
    internal async Task ShutdownAsync()
    {
        IsEnabled = false;
        work.Stop(); session?.Cancel();
        await Ready;
        await work.Completion;
        if (session is not null) await session.DrainHistoryAsync();
        Close();
    }
    internal CalendarEventDraft? CurrentDraft => extraction?.Draft;
    internal EventExtractionResult? CurrentExtraction => extraction;

    public ChatWindow(Func<Task<ChatSession>> create, IEventExtractor? extractor = null, IWorkItemProvider? workItems = null, LocalTaskService? taskTools = null, CalendarAiClient? calendarAi = null)
    {
        this.taskTools = taskTools;
        this.calendarAi = calendarAi;
        if (workItems is not null) calendarCommands = new CalendarAiCommandService(workItems);
        eventExtractor = extractor ?? new LocalRuleExtractor();
        if (workItems is not null) deletionService = new LocalEventDeletionService(workItems, eventExtractor);
        Title = "작업 도우미";
        Width = 560;
        Height = 700;
        MinWidth = 420;
        MinHeight = 500;
        Background = Appearance.AppTheme.Brush("hover");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        conversation.Content = messages;
        System.Windows.Automation.AutomationProperties.SetName(Input, "메시지 입력");
        System.Windows.Automation.AutomationProperties.SetHelpText(Input, "Enter로 전송하고 Shift+Enter로 줄바꿈합니다.");
        conversation.SizeChanged += (_, _) =>
        {
            foreach (var bubble in messages.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Border>()))
                if (bubble.Tag is bool isUser) bubble.MaxWidth = BubbleMaxWidth(isUser);
        };
        var layout = new DockPanel();
        Content = layout;

        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var composer = BuildComposer();
        DockPanel.SetDock(composer, Dock.Bottom);
        layout.Children.Add(composer);
        layout.Children.Add(conversation);

        AddWelcomeMessage();
        send.Click += async (_, _) => await SendMessageAsync();
        clear.Click += async (_, _) => await ClearAsync();
        Input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                await SendMessageAsync();
            }
        };

        Closed += (_, _) => { work.Close(); session?.Dispose(); calendarAi?.Dispose(); ForgetDrafts?.Invoke(); };
        Closing += (_, e) => { if (localTaskBusy || CanForgetDrafts?.Invoke() == false) e.Cancel = true; };
        Update();
        Ready = InitializeAsync(create);
    }

    private UIElement BuildHeader()
    {
        var bar = new Grid { Background = Appearance.AppTheme.Brush("hover"), Margin = new Thickness(0), Height = 62 };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        title.Children.Add(new TextBlock { Text = "작업 도우미", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Appearance.AppTheme.Brush("ink") });
        title.Children.Add(new TextBlock { Text = "기본 로컬 · AI는 전송 전 별도 확인", FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted"), Margin = new Thickness(0, 2, 0, 0) });
        bar.Children.Add(title);
        Grid.SetColumn(clear, 1);
        clear.Margin = new Thickness(0, 0, 16, 0);
        clear.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(clear);
        return new Border { BorderBrush = Appearance.AppTheme.Brush("rule"), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
    }

    private UIElement BuildComposer()
    {
        var panel = new StackPanel { Background = Appearance.AppTheme.Brush("hover") };

        var row = new Grid { Margin = new Thickness(12, 10, 12, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var inputFrame = new Border
        {
            Background = Appearance.AppTheme.Brush("hover"),
            BorderBrush = Appearance.AppTheme.Brush("control-edge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = Input,
            Margin = new Thickness(0, 0, 8, 0)
        };
        row.Children.Add(inputFrame);
        Grid.SetColumn(send, 1);
        send.Background = UserBubble;
        send.Foreground = Appearance.AppTheme.Brush("ink");
        send.BorderThickness = new Thickness(0);
        send.FontWeight = FontWeights.SemiBold;
        send.Padding = new Thickness(12, 6, 12, 6);
        row.Children.Add(send);
        panel.Children.Add(row);
        var localActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 0) };
        if (taskTools is not null) localActions.Children.Add(BuildSavedTaskButton());
        localActions.Children.Add(BuildPasteButton()); panel.Children.Add(localActions);
        panel.Children.Add(BuildAiActions());

        var hint = new TextBlock
        {
            Text = "예: 내일 오후 3시 팀 회의 · Enter 전송, Shift+Enter 줄바꿈",
            FontSize = 12,
            Foreground = Appearance.AppTheme.Brush("muted"),
            Margin = new Thickness(14, 0, 14, 4)
        };
        panel.Children.Add(hint);
        status.Margin = new Thickness(14, 3, 14, 8);
        panel.Children.Add(status);
        return panel;
    }

    private async Task InitializeAsync(Func<Task<ChatSession>> create)
    {
        try
        {
            if (taskTools is not null) await taskTools.Storage.LoadAsync();
            var sessionTask = create();
            var avatarTask = CharacterAssets.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
            session = await sessionTask;
            try { avatar = (await avatarTask).Idle; }
            catch (Exception) { avatar = null; }
            if (closed) { session.Dispose(); return; }
            await session.PruneAsync();
            await RefreshAsync();
            if (!closed && status.Text == "대화 기록을 불러오는 중이에요.") status.Text = "기본 전송은 로컬 처리입니다. AI 사용은 별도로 확인합니다.";
        }
        catch (Exception)
        {
            status.Text = "대화 기록을 열지 못했습니다. 일정 입력은 계속 사용할 수 있어요.";
        }
        Update();
    }

    private void Update(bool notice = true)
    {
        bool canWork = CanStartWork;
        aiButton.IsEnabled = canWork && AiSend is not null;
        aiCancel.Visibility = aiPending ? Visibility.Visible : Visibility.Collapsed;
        Input.IsEnabled = send.IsEnabled = canWork;
        clear.IsEnabled = CanClearWork;
        if (notice && extraction is null && session is null && status.Text.Length == 0)
            status.Text = "대화 기록을 불러오는 중이에요.";
        conversation.ScrollToEnd();
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(session))]
    private bool CanStartWork => work.CanStart && session is not null && !session.Busy && CanForgetDrafts?.Invoke() != false;
    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(session))]
    private bool CanClearWork => work.CanClear && session is not null && CanForgetDrafts?.Invoke() != false;

    // Retained for the existing mock-chat callers; the visible chat composer uses local extraction below.
    internal async Task SendAsync(string operation)
    {
        if (!CanStartWork) return;
        using var request = work.Begin(ChatWorkKind.Mock);
        try
        {
            var input = Input.Text;
            var pending = session.SendAsync(input, operation);
            Update();
            var result = await pending;
            if (closed) return;
            if (result?.Status is AiStatus.Answer or AiStatus.Draft or AiStatus.NeedsInput)
                Input.Clear();
            await RefreshAsync();
        }
        finally { request.Dispose(); if (!closed) Update(); }
    }

    internal async Task SendMessageAsync()
    {
        if (!CanStartWork) return;
        string input = Input.Text.Trim();
        if (string.IsNullOrWhiteSpace(input)) return;
        if (input.Length > 8000) { status.Text = "요청은 8,000자 이내로 입력하세요. 내용을 유지했습니다."; return; }

        if (calendarAi is not null && !LocalTaskExtractor.Parse(input, taskTools?.Storage.Categories ?? Array.Empty<DesktopAgent.Features.FileOrganization.StorageCategory>()).Handled)
        { await SendCalendarAiMessageAsync(input); return; }

        InvalidateCurrentDraft();
        Input.Clear();
        AddUserMessage(input);
        using var operation = work.Begin(ChatWorkKind.Processing);
        status.Text = "요청을 로컬에서 살펴보고 있어요.";
        Update(false);
        try
        {
            var local = LocalTaskExtractor.Parse(input, taskTools?.Storage.Categories ?? Array.Empty<DesktopAgent.Features.FileOrganization.StorageCategory>());
            if (local.Handled)
            {
                if (!await session.SaveLocalExchangeAsync(input, local.Guidance))
                {
                    Input.Text = input; status.Text = "대화 기록을 저장하지 못했어요. 입력을 유지했습니다. 다시 시도해 주세요.";
                    return;
                }
                if (closed) return;
                if (local.Draft is not null && taskTools is not null) AddLocalTaskCard(local.Draft, local.Guidance);
                else AddBotMessage(local.Draft is null ? local.Guidance : "이 창에는 해당 도구가 연결되지 않았어요.");
                status.Text = "로컬 추출 · 아직 저장/실행하지 않았습니다.";
                return;
            }
            if (deletionService is not null && LocalEventDeletionService.IsDeleteCommand(input))
            {
                var deletion = await deletionService.FindCandidatesAsync(input, DateTimeOffset.Now, "Asia/Seoul");
                if (closed) return;
                if (deletion.Status == EventDeletionSearchStatus.CandidatesFound)
                {
                    if (deletion.Candidates.Count == 1)
                        AddDeleteConfirmationCard(deletion.Candidates[0]);
                    else
                        AddDeleteChoiceCard(deletion.Candidates);
                }
                else
                    AddBotMessage(deletion.Guidance, ManualCalendarRequested is not null ? AddManualButton : null);

                if (!await session.SaveLocalExchangeAsync(input, deletion.Guidance))
                    status.Text = "대화 기록 저장에 실패했어요. 삭제 요청 결과는 화면에서 확인할 수 있습니다.";
                else
                    status.Text = "로컬 일정만 검색했습니다. 삭제는 확인을 눌러야 진행됩니다.";
                return;
            }

            var result = await ExtractTextAsync(input);
            if (closed) return;
            extraction = result;
            string reply;
            if (result.Draft is { } draft)
            {
                reply = $"이 일정으로 등록할까요?\n{FormatDraft(draft)}";
                AddScheduleCard(result);
            }
            else
            {
                reply = result.Guidance;
                AddBotMessage(result.Guidance, ManualCalendarRequested is not null ? AddManualButton : null);
            }

            if (!await session.SaveLocalExchangeAsync(input, reply))
            { Input.Text = input; status.Text = "대화 기록 저장에 실패했어요. 입력과 화면의 초안을 유지했습니다."; }
            else
                status.Text = "로컬 규칙으로 처리 · 외부 전송 없음";
        }
        catch (Exception)
        {
            if (closed) return;
            const string reply = "일정 문장을 처리하지 못했어요. 예시를 확인하거나 캘린더에서 직접 입력해 주세요.";
            extraction = new EventExtractionResult(EventExtractionStatus.NotFound, null,
                Array.Empty<EventDraftField>(), reply);
            AddBotMessage(reply, ManualCalendarRequested is not null ? AddManualButton : null);
            status.Text = "일정 문장을 처리하지 못했어요.";
        }
        finally
        {
            operation.Dispose();
            if (!closed) Update(false);
        }
    }

    internal async Task ExtractScheduleAsync()
    {
        if (!CanStartWork) return;
        InvalidateCurrentDraft();
        if (string.IsNullOrWhiteSpace(Input.Text))
        {
            extraction = new EventExtractionResult(EventExtractionStatus.NotFound, null,
                Array.Empty<EventDraftField>(), $"날짜나 시간을 찾지 못했어요. 예: ‘{LocalRuleExtractor.ExampleText}’처럼 입력해 주세요.");
            status.Text = extraction.Guidance;
            Update(false);
            return;
        }

        using var operation = work.Begin(ChatWorkKind.Processing);
        Update();
        try
        {
            extraction = await ExtractTextAsync(Input.Text);
            if (closed) return;
            status.Text = extraction.Guidance;
        }
        catch (Exception)
        {
            extraction = new EventExtractionResult(EventExtractionStatus.NotFound, null,
                Array.Empty<EventDraftField>(), "일정 문장을 처리하지 못했어요. 예시를 확인하거나 캘린더에서 직접 입력해 주세요.");
            status.Text = extraction.Guidance;
        }
        finally
        {
            operation.Dispose();
            if (!closed) Update(false);
        }
    }

    private Task<EventExtractionResult> ExtractTextAsync(string input) => eventExtractor.ExtractAsync(
        new EventExtractionRequest(input, DateTimeOffset.Now, "Asia/Seoul", Guid.NewGuid().ToString("N")));

    private void InvalidateCurrentDraft()
    {
        calendarAction = null;
        localDraft = null;
        foreach (Panel panel in pendingActionPanels)
        {
            panel.Children.Clear();
            panel.Children.Add(new TextBlock { Text = "새 입력으로 확인을 취소했습니다.", FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted") });
        }
        pendingActionPanels.Clear();
        extraction = null;
        ForgetDrafts?.Invoke();
    }

    private void AddWelcomeMessage()
    {
        messages.Children.Clear();
        AddBotMessage(calendarAi is not null
            ? "일정을 편하게 말씀해 주세요.\n• 이번 주 일정 정리해줘\n• 내일 오후 3시 팀 회의 잡아줘\n• 그 회의 월요일로 옮겨줘\n\n일정은 내용을 확인받은 뒤에 변경해요."
            : "요청을 초안으로 만든 뒤 확인받고 저장해요.\n일정: 내일 오후 3시 팀 회의\n다른 작업: 할 일: 보고서 제출 / 메모: 준비물 확인 / 타이머: 25분 집중 / 파일 규칙: PDF를 보고서 분류에 넣기");
    }

    private void AddUserMessage(string text) => AddBubble(
        new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Appearance.AppTheme.Brush("ink") }, isUser: true);

    private Border AddBotMessage(string text, Action<Panel>? addAction = null)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = "작업 도우미",
            FontSize = 10,
            Foreground = Appearance.AppTheme.Brush("muted"),
            Margin = new Thickness(0, 0, 0, 4)
        });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Appearance.AppTheme.Brush("ink") });
        addAction?.Invoke(body);
        return AddBubble(body, isUser: false);
    }

    private void AddManualButton(Panel panel)
    {
        var button = MakeButton("캘린더에서 직접 입력", UserBubble);
        button.Margin = new Thickness(0, 10, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) =>
        {
            ManualCalendarRequested?.Invoke();
            status.Text = "캘린더를 열었습니다. ‘+ 일정 추가’를 눌러 직접 입력하세요.";
        };
        panel.Children.Add(button);
    }

    private void AddScheduleCard(EventExtractionResult result)
    {
        if (result.Draft is not { } draft) return;
        var card = new StackPanel();
        card.Children.Add(new TextBlock
        {
            Text = "일정 초안",
            FontSize = 10,
            Foreground = Appearance.AppTheme.Brush("muted"),
            Margin = new Thickness(0, 0, 0, 5)
        });
        card.Children.Add(new TextBlock
        {
            Text = draft.Summary,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Appearance.AppTheme.Brush("ink")
        });
        card.Children.Add(new TextBlock
        {
            Text = FormatDraft(draft),
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = Appearance.AppTheme.Brush("ink")
        });
        card.Children.Add(new TextBlock
        {
            Text = ScheduleInput.SourceLabel(result.Source) + (result.Method == EventExtractionMethod.Ai ? " · AI" : " · 로컬") +
                (result.ReferenceTime is { } reference ? "\n해석 기준: " + reference.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (서울)" : ""),
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Appearance.AppTheme.Brush("muted")
        });
        if (!string.IsNullOrWhiteSpace(result.Guidance))
            card.Children.Add(new TextBlock { Text = result.Guidance, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted"), Margin = new Thickness(0, 6, 0, 0) });
        if (result.UncertainFields.Count > 0)
            card.Children.Add(new TextBlock { Text = "한 번 더 확인해 주세요: " + string.Join(" · ", result.UncertainFields.Select(FormatField)), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Appearance.AppTheme.Brush("danger"), Margin = new Thickness(0, 5, 0, 0) });

        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var register = MakeButton("등록하기", UserBubble);
        var edit = MakeButton("수정", Appearance.AppTheme.Brush("hover"));
        var cancel = MakeButton("취소", Appearance.AppTheme.Brush("hover"));
        register.Margin = edit.Margin = cancel.Margin = new Thickness(0, 0, 6, 0);
        register.Click += async (_, _) => await RegisterDraftAsync(result, actions);
        edit.Click += (_, _) =>
        {
            ReviewRequested?.Invoke(result);
            status.Text = "초안 확인 창에서 수정하거나 등록할 수 있어요.";
        };
        cancel.Click += (_, _) =>
        {
            extraction = null;
            ForgetDrafts?.Invoke();
            actions.Children.Clear();
            actions.Children.Add(new TextBlock { Text = "저장하지 않았어요.", FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted") });
            pendingActionPanels.Remove(actions);
            status.Text = "일정 초안을 취소했습니다.";
        };
        register.IsEnabled = RegisterRequested is not null;
        edit.IsEnabled = ReviewRequested is not null;
        actions.Children.Add(register);
        actions.Children.Add(edit);
        actions.Children.Add(cancel);
        card.Children.Add(actions);

        AddBubble(card, isUser: false);
        pendingActionPanels.Add(actions);
    }

    private void AddDeleteChoiceCard(IReadOnlyList<WorkItem> candidates)
    {
        var actions = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        int visibleCount = Math.Min(candidates.Count, 8);
        for (int i = 0; i < visibleCount; i++)
        {
            WorkItem item = candidates[i];
            var choose = MakeButton(FormatCalendarItem(item), Appearance.AppTheme.Brush("hover"));
            choose.HorizontalContentAlignment = HorizontalAlignment.Left;
            choose.HorizontalAlignment = HorizontalAlignment.Stretch;
            choose.Margin = new Thickness(0, 0, 0, 5);
            choose.Click += (_, _) =>
            {
                CompleteActionPanel(actions, "삭제할 일정을 선택했습니다.");
                AddDeleteConfirmationCard(item);
            };
            actions.Children.Add(choose);
        }
        if (candidates.Count > visibleCount)
            actions.Children.Add(new TextBlock
            {
                Text = $"일정이 {candidates.Count}개라 처음 {visibleCount}개만 표시했어요. 날짜나 제목을 더 구체적으로 말해 주세요.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Appearance.AppTheme.Brush("muted"),
                Margin = new Thickness(0, 3, 0, 0)
            });
        AddBotMessage("일정이 여러 개 찾아졌어요. 삭제할 일정을 선택해 주세요.", panel => panel.Children.Add(actions));
        pendingActionPanels.Add(actions);
    }

    private void AddDeleteConfirmationCard(WorkItem item)
    {
        var actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        var delete = MakeButton("영구 삭제", Appearance.AppTheme.Brush("hover"));
        delete.Foreground=Appearance.AppTheme.Brush("danger");
        var keep = MakeButton("유지", Appearance.AppTheme.Brush("hover"));
        delete.Margin = keep.Margin = new Thickness(0, 0, 6, 0);
        delete.Click += async (_, _) => await DeleteEventAsync(item, actions);
        keep.Click += async (_, _) =>
        {
            CompleteActionPanel(actions, "일정을 유지합니다.");
            const string reply = "알겠어요. 일정은 삭제하지 않았습니다.";
            AddBotMessage(reply);
            if (session is not null) await session.SaveLocalExchangeAsync("일정 삭제 취소", reply);
        };
        actions.Children.Add(delete);
        actions.Children.Add(keep);
        string prompt = $"‘{item.Title}’ 일정을 완전히 삭제할까요?\n{FormatCalendarItem(item)}\n삭제 후에는 복구할 수 없습니다.";
        AddBotMessage(prompt, panel => panel.Children.Add(actions));
        pendingActionPanels.Add(actions);
    }

    private async Task DeleteEventAsync(WorkItem item, Panel actions)
    {
        if (deletionService is null || !CanStartWork) return;
        using var operation = work.Begin(ChatWorkKind.Processing);
        Update(false);
        try
        {
            EventDeletionStatus result = await deletionService.DeleteConfirmedAsync(item);
            if (closed) return;
            string reply = result switch
            {
                EventDeletionStatus.Deleted => $"‘{item.Title}’ 일정을 삭제했습니다.",
                EventDeletionStatus.Changed => "확인하는 동안 일정 내용이 바뀌어 삭제하지 않았어요. 다시 검색해 주세요.",
                _ => "일정을 찾을 수 없어 삭제하지 않았어요. 캘린더를 새로 확인해 주세요."
            };
            CompleteActionPanel(actions, result == EventDeletionStatus.Deleted ? "삭제 완료" : "삭제되지 않았습니다.");
            AddBotMessage(reply);
            if (session is not null) await session.SaveLocalExchangeAsync("일정 삭제 확인", reply);
            status.Text = result == EventDeletionStatus.Deleted ? "일정을 삭제했습니다." : reply;
        }
        catch (Exception)
        {
            if (closed) return;
            const string reply = "삭제 결과를 확인하지 못했어요. 중복 동작을 막기 위해 캘린더에서 상태를 확인해 주세요.";
            CompleteActionPanel(actions, "결과 확인 필요");
            AddBotMessage(reply);
            status.Text = reply;
        }
        finally
        {
            operation.Dispose();
            if (!closed) Update(false);
        }
    }

    private void CompleteActionPanel(Panel actions, string result)
    {
        actions.Children.Clear();
        actions.Children.Add(new TextBlock { Text = result, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Appearance.AppTheme.Brush("muted") });
        pendingActionPanels.Remove(actions);
    }

    private async Task RegisterDraftAsync(EventExtractionResult result, Panel actions)
    {
        if (RegisterRequested is null || !CanStartWork || !ReferenceEquals(extraction, result)) return;
        using var operation = work.Begin(ChatWorkKind.Processing);
        Update(false);
        try
        {
            var outcome = await RegisterRequested(result);
            if (closed) return;
            if (outcome.Success)
            {
                actions.Children.Clear();
                actions.Children.Add(new TextBlock { Text = "등록 완료", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Appearance.AppTheme.Brush("accent-text") });
                pendingActionPanels.Remove(actions);
                extraction = null;
            }
            AddBotMessage(outcome.Message);
            status.Text = outcome.Success ? "등록을 완료했습니다." : "저장하지 못했습니다. 같은 초안에서 재시도하거나 수정할 수 있어요.";
        }
        catch (Exception)
        {
            if (closed) return;
            AddBotMessage("저장 결과를 확인하지 못했어요. 중복 등록을 막기 위해 캘린더에서 먼저 확인해 주세요.");
            status.Text = "등록 결과를 확인할 수 없습니다.";
        }
        finally
        {
            operation.Dispose();
            if (!closed) Update(false);
        }
    }

    private Border AddBubble(object content, bool isUser)
    {
        var bubble = new Border
        {
            Background = isUser ? UserBubble : BotBubble,
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 9, 12, 9),
            MaxWidth = BubbleMaxWidth(isUser),
            Tag = isUser,
            Child = content as UIElement,
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = isUser ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = isUser ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        if (isUser)
        {
            Grid.SetColumn(bubble, 1);
            row.Children.Add(bubble);
        }
        else
        {
            var avatarView = CreateAvatarView();
            Grid.SetColumn(avatarView, 0);
            row.Children.Add(avatarView);
            Grid.SetColumn(bubble, 1);
            bubble.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(bubble);
        }

        messages.Children.Add(row);
        conversation.ScrollToEnd();
        return bubble;
    }

    private double BubbleMaxWidth(bool isUser) => Math.Clamp(
        (conversation.ActualWidth > 0 ? conversation.ActualWidth : Width - 12) -
        conversation.Padding.Left - conversation.Padding.Right - 24 - (isUser ? 0 : 46), 190, 410);

    private UIElement CreateAvatarView()
    {
        UIElement face;
        if (avatar is not null)
        {
            face = new Image { Source = avatar, Width = 34, Height = 34, Stretch = Stretch.Uniform };
        }
        else
        {
            face = new TextBlock { Text = "🦆", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        return new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = Appearance.AppTheme.Brush("hover"),
            Child = face,
            VerticalAlignment = VerticalAlignment.Top
        };
    }

    private static Button MakeButton(string text, Brush background) => new()
    {
        Content = text,
        Background = background,
        Foreground = Appearance.AppTheme.Brush("ink"),
        BorderBrush = Appearance.AppTheme.Brush("control-edge"),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(10, 6, 10, 6),
        Cursor = Cursors.Hand
    };

    private static string FormatDraft(CalendarEventDraft draft)
    {
        string weekday = draft.Date.DayOfWeek switch
        {
            DayOfWeek.Monday => "월",
            DayOfWeek.Tuesday => "화",
            DayOfWeek.Wednesday => "수",
            DayOfWeek.Thursday => "목",
            DayOfWeek.Friday => "금",
            DayOfWeek.Saturday => "토",
            _ => "일"
        };
        var date = $"{draft.Date.Year}년 {draft.Date.Month}월 {draft.Date.Day}일 ({weekday})";
        if (draft.AllDay) return date + " · 종일";
        var time = draft.StartTime!.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (draft.EndTime is { } end) time += "–" + end.ToString("HH:mm", CultureInfo.InvariantCulture);
        return date + " · " + time;
    }

    private static string FormatCalendarItem(WorkItem item)
    {
        if (item.AllDay && item.StartDate is { } allDayStart)
        {
            string range = $"{allDayStart.Year}년 {allDayStart.Month}월 {allDayStart.Day}일 · 종일";
            if (item.EndDateExclusive is { } allDayEnd && allDayEnd > allDayStart.AddDays(1))
            {
                DateOnly inclusiveEnd = allDayEnd.AddDays(-1);
                range = $"{allDayStart.Month}월 {allDayStart.Day}일–{inclusiveEnd.Month}월 {inclusiveEnd.Day}일 · 종일";
            }
            return range;
        }
        if (item.StartAt is not { } start) return "날짜·시간 정보 없음";
        DateTimeOffset localStart = TimeZoneInfo.ConvertTime(start, TimeZoneInfo.Local);
        string result = localStart.ToString("yyyy년 M월 d일 HH:mm", CultureInfo.GetCultureInfo("ko-KR"));
        if (item.EndAt is { } end)
        {
            DateTimeOffset localEnd = TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local);
            result += localEnd.Date == localStart.Date
                ? "–" + localEnd.ToString("HH:mm", CultureInfo.InvariantCulture)
                : "–" + localEnd.ToString("M월 d일 HH:mm", CultureInfo.GetCultureInfo("ko-KR"));
        }
        return result;
    }

    private static string FormatField(EventDraftField field) => field switch
    {
        EventDraftField.Title => "제목",
        EventDraftField.Date => "날짜",
        EventDraftField.Time => "시각",
        EventDraftField.Meridiem => "오전/오후",
        EventDraftField.EndTime => "종료 시각",
        EventDraftField.Recurrence => "반복 여부",
        _ => field.ToString()
    };

    internal async Task ClearAsync()
    {
        if (!CanClearWork) return;
        using var operation = work.Begin(ChatWorkKind.Clear);
        calendarConversationRevision++;
        Update(false);
        CancelAi();
        calendarAction = null;
        ForgetDrafts?.Invoke();
        localDraft = null;
        extraction = null;
        pendingActionPanels.Clear();
        try
        {
            await session.ClearAsync();
            calendarContext.Clear();
            calendarCommands?.ResetContext();
            Input.Clear();
            AddWelcomeMessage();
            status.Text = "대화를 지웠어요. 확정한 항목과 저장한 규칙·설정은 그대로 유지됩니다.";
        }
        catch (Exception)
        {
            status.Text = "대화 삭제에 실패했습니다. 다시 시도하세요.";
            return;
        }
        finally { operation.Dispose(); if (!closed) Update(false); }
    }

    private async Task RefreshAsync()
    {
        if (session is null) return;
        try
        {
            var rows = await session.ReadAsync();
            if (closed) return;
            messages.Children.Clear();
            if (rows.Count == 0)
            {
                AddWelcomeMessage();
                return;
            }
            foreach (var row in rows)
            {
                AddUserMessage(row.Input);
                string answer = row.Result.Answer ?? (row.Result.Status == AiStatus.NeedsInput
                    ? "날짜와 시간을 구체적으로 말해 주세요. 아직 등록하지 않았습니다."
                    : "일정 후보를 만들었습니다. 등록 여부는 대화에서 확인할 수 있어요.");
                AddBotMessage(answer);
            }
        }
        catch (Exception)
        {
            status.Text = "대화 기록을 읽지 못했습니다.";
            if (messages.Children.Count == 0) AddWelcomeMessage();
        }
        conversation.ScrollToEnd();
    }

    private static Brush BrushFromHex(string value)
    {
        var color = (Color)ColorConverter.ConvertFromString(value);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
