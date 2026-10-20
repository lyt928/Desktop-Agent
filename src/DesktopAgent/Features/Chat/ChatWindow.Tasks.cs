using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DesktopAgent.Features.FileOrganization;

namespace DesktopAgent.Features.Chat;

internal sealed partial class ChatWindow
{
    private readonly LocalTaskService? taskTools;
    private LocalTaskDraft? localDraft;
    private bool localTaskBusy;
    internal LocalTaskDraft? CurrentLocalDraft => localDraft;

    private UIElement BuildSavedTaskButton()
    {
        var button = MakeButton("저장한 규칙·타이머", BotBubble); button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(14, 2, 14, 6);
        AutomationProperties.SetName(button, "저장한 파일 분류 규칙과 타이머 설정 보기");
        button.Click += async (_, _) => await ShowSavedTasksAsync();
        return button;
    }

    internal async Task ShowSavedTasksAsync()
    {
        if (taskTools is null || extracting || aiPending || session is null || closed || CanForgetDrafts?.Invoke() == false) return;
        InvalidateCurrentDraft();
        await RunLocalActionAsync(async () =>
        {
            var items = await taskTools.SavedAsync();
            if (items.Count == 0) { AddBotMessage("저장한 규칙·타이머 설정이 없어요. 채팅에서 초안을 만들고 확인해 주세요."); return; }
            foreach (var item in items)
                AddBotMessage(item.Title + (item.Kind == LocalTaskKind.Timer ? $" · {item.Seconds}초 · 아직 시작하지 않음" : $" · {item.Extension} · 분류: {taskTools.Storage.Categories.SingleOrDefault(c => c.Id == item.CategoryId)?.Name ?? "삭제된 분류"}"),
                    panel => AddSavedActions(panel, item));
        });
    }

    private TextBox Field(Panel panel, string label, string value, bool multiline = false)
    {
        panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 8, 0, 3), Foreground = Appearance.AppTheme.Brush("muted") });
        var input = new TextBox { Text = value, TextWrapping = TextWrapping.Wrap, AcceptsReturn = multiline,
            MaxLength = multiline ? 8000 : 500, MinWidth = 190, MaxHeight = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(7, 5, 7, 5) };
        AutomationProperties.SetName(input, label); panel.Children.Add(input); return input;
    }

    private void AddLocalTaskCard(LocalTaskDraft draft, string guidance)
    {
        localDraft = draft;
        AddBotMessage(guidance, body =>
        {
            var panel = new StackPanel(); body.Children.Add(panel); pendingActionPanels.Add(panel);
            var title = Field(panel, draft.Kind == LocalTaskKind.Memo ? "임시 메모 내용" : "제목", draft.Title, draft.Kind == LocalTaskKind.Memo);
            TextBox? date = null, time = null, zone = null, seconds = null, extension = null;
            CheckBox? remind = null; ComboBox? category = null;
            if (draft.Kind == LocalTaskKind.Todo)
            {
                date = Field(panel, "기한 날짜 · 선택 · yyyy-MM-dd", draft.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
                time = Field(panel, "기한 시각 · 선택 · HH:mm", draft.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "");
                zone = Field(panel, "시간대", draft.TimeZoneId);
                remind = new CheckBox { Content = "기한 10분 전 알림", IsChecked = draft.Reminder, Margin = new Thickness(0, 8, 0, 4) };
                AutomationProperties.SetName(remind, "할 일 기한 10분 전 알림"); panel.Children.Add(remind);
            }
            if (draft.Kind == LocalTaskKind.Timer) seconds = Field(panel, "타이머 시간 · 초 · 저장해도 시작하지 않음", draft.Seconds.ToString(CultureInfo.InvariantCulture));
            if (draft.Kind == LocalTaskKind.FileRule)
            {
                extension = Field(panel, "확장자 · 예: .pdf", draft.Extension ?? "");
                panel.Children.Add(new TextBlock { Text = "기존 창고 분류", Margin = new Thickness(0, 8, 0, 3) });
                var categories = taskTools!.Storage.Categories.Select(c => new ComboBoxItem { Content = c.Name, Tag = c.Id }).ToArray();
                category = new ComboBox { ItemsSource = categories, SelectedItem = categories.SingleOrDefault(c => Equals(c.Tag, draft.CategoryId)), MinWidth = 160 };
                AutomationProperties.SetName(category, "파일 규칙의 기존 창고 분류"); panel.Children.Add(category);
                panel.Children.Add(new TextBlock { Text = "등록된 자료만 대상 · 원본 파일은 변경하지 않음", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 5, 0, 0) });
            }
            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) }; panel.Children.Add(actions);
            var confirm = MakeButton(draft.Kind == LocalTaskKind.Memo ? "확인하고 임시 메모 열기" : "확인하고 저장", UserBubble);
            AutomationProperties.SetName(confirm, draft.Kind + " 초안 확인");
            var cancel = MakeButton("초안 취소", BotBubble); cancel.Margin = new Thickness(6, 0, 0, 0);
            actions.Children.Add(confirm); actions.Children.Add(cancel);
            cancel.Click += (_, _) => { if (localTaskBusy) return; localDraft = null; panel.IsEnabled = false; pendingActionPanels.Remove(panel); status.Text = "초안을 취소했습니다. 저장/실행하지 않았어요."; };
            confirm.Click += async (_, _) =>
            {
                if (localDraft?.Id != draft.Id || extracting || taskTools is null) return;
                await RunLocalActionAsync(async () =>
                {
                    DateOnly? day = null; TimeOnly? clock = null;
                    if (!string.IsNullOrWhiteSpace(date?.Text)) day = DateOnly.ParseExact(date.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(time?.Text)) clock = TimeOnly.ParseExact(time.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture);
                    var edited = (draft with { Title = title.Text, Date = day, Time = clock, Reminder = remind?.IsChecked == true,
                        TimeZoneId = zone?.Text.Trim() ?? draft.TimeZoneId,
                        Seconds = seconds is null ? draft.Seconds : int.Parse(seconds.Text.Trim(), CultureInfo.InvariantCulture),
                        Extension = extension?.Text.Trim() ?? draft.Extension, CategoryId = category is null ? draft.CategoryId : (category.SelectedItem as ComboBoxItem)?.Tag as string }).Validate();
                    string result = await taskTools.ConfirmAsync(edited);
                    localDraft = null; panel.IsEnabled = false; pendingActionPanels.Remove(panel);
                    AddBotMessage(result, edited.Kind is LocalTaskKind.FileRule or LocalTaskKind.Timer ? body => AddSavedActions(body, edited) : null);
                    if (session is not null) await session.SaveLocalExchangeAsync("초안 확인", result);
                }, panel);
            };
        });
    }

    private void AddSavedActions(Panel body, LocalTaskDraft item)
    {
        var actions = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; body.Children.Add(actions); pendingActionPanels.Add(actions);
        var open = MakeButton(item.Kind == LocalTaskKind.FileRule ? "적용 대상 미리보기" : "타이머에서 열기 · 시작하지 않음", UserBubble);
        open.HorizontalAlignment = HorizontalAlignment.Left; actions.Children.Add(open);
        open.Click += async (_, _) => await RunLocalActionAsync(async () =>
        {
            if (item.Kind == LocalTaskKind.Timer) { await taskTools!.OpenTimerAsync(item); AddBotMessage("타이머에 설정을 열었습니다. 시작은 타이머 창에서 눌러 주세요."); return; }
            var preview = await taskTools!.PreviewAsync(item);
            AddRulePreview(item, preview);
        }, actions);
        var remove = MakeButton("이 저장 설정 삭제", BotBubble); remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.Tag = item.Id;
        remove.Margin = new Thickness(0, 6, 0, 0); remove.ToolTip = "이 규칙/타이머 설정만 삭제합니다. 이미 분류한 자료와 실행 중인 타이머는 유지합니다.";
        actions.Children.Add(remove);
        remove.Click += async (_, _) => await RunLocalActionAsync(async () =>
        {
            await taskTools!.DeleteSavedAsync(item); pendingActionPanels.Remove(actions); actions.IsEnabled = false;
            AddBotMessage("저장 설정만 삭제했습니다. 기존 창고 분류와 실행 중인 타이머는 유지됩니다.");
        }, actions);
    }

    private void AddRulePreview(LocalTaskDraft rule, ClassificationPreview preview)
    {
        AddBotMessage($"분류 적용 미리보기 · {preview.Extension} → {preview.Category.Name}\n새 적용 {preview.Targets.Count}건 · 이미 분류됨 {preview.AlreadyAssigned}건 · 제외 {preview.Excluded.Count}건\n원본 위치·이름·내용은 바꾸지 않습니다.", body =>
        {
            var panel = new StackPanel(); body.Children.Add(panel); pendingActionPanels.Add(panel);
            var list = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                Text = string.Join(Environment.NewLine, preview.Targets.Select(x => "적용: " + x.Path).Concat(preview.Excluded.Select(x => "제외: " + x.Path + " · " + x.Reason))) };
            panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var apply = MakeButton("확인한 대상에 분류 적용", UserBubble); apply.IsEnabled = preview.Targets.Count > 0; panel.Children.Add(apply);
            var cancel = MakeButton("적용 취소", BotBubble); cancel.Margin = new Thickness(0, 5, 0, 0); panel.Children.Add(cancel);
            cancel.Click += (_, _) => { if (!localTaskBusy) { panel.IsEnabled = false; pendingActionPanels.Remove(panel); status.Text = "이번 적용을 취소했습니다. 규칙은 저장되어 있어요."; } };
            apply.Click += async (_, _) => await RunLocalActionAsync(async () =>
            {
                await taskTools!.ApplyAsync(rule, preview);
                panel.IsEnabled = false; pendingActionPanels.Remove(panel);
                AddBotMessage($"창고 분류 정보를 {preview.Targets.Count}건 저장했습니다. 원본 파일은 그대로입니다.");
            }, panel);
        });
    }

    private async Task RunLocalActionAsync(Func<Task> action, Panel? controls = null)
    {
        if (extracting || closed || CanForgetDrafts?.Invoke() == false) return;
        localTaskBusy = extracting = true; if (controls is not null) controls.IsEnabled = false; Update(false);
        try { await action(); status.Text = "로컬 도구의 실제 결과를 확인했습니다."; }
        catch (Exception ex)
        {
            string detail = ex is ArgumentException or System.IO.IOException or FormatException or TimeZoneNotFoundException ? ex.Message : "저장 상태를 확인하고 다시 시도해 주세요.";
            AddBotMessage("처리하지 못했어요. " + detail); status.Text = "입력/초안을 유지했습니다. 오류를 확인한 뒤 다시 시도하세요.";
        }
        finally
        {
            if (controls is not null && pendingActionPanels.Contains(controls)) controls.IsEnabled = true;
            localTaskBusy = extracting = false; if (!closed) Update(false);
        }
    }
}
