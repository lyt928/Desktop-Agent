using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Campus;

internal sealed class AnnouncementWindow : DesktopAgent.Appearance.ProductWindow
{
    private static AnnouncementWindow? current;
    private readonly LocalProvider provider;
    private readonly TextBox notice = TextArea(180);
    private readonly StackPanel cards = new();
    private readonly StackPanel history = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly List<DraftEditor> editors = new();
    private string analyzedText = "";
    private bool busy;

    private AnnouncementWindow()
    {
        provider = ((App)Application.Current).WorkItems;
        Title = "오리의 과제 공지 등록";
        Width = 670; Height = 780; MinWidth = 470; MinHeight = 510;
        ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        var stack = new StackPanel { Margin = new Thickness(22, 12, 22, 22) };
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        stack.Children.Add(new TextBlock { Text = "LMS 공지 문장을 복사해 붙여 넣어 주세요. 시험과 과제를 각각 찾아 보여드려요.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        AddLabel(stack, "공지 원문", notice);
        AddButton(stack, "클립보드 문장 붙여넣고 분석", PasteText);
        AddButton(stack, "입력한 문장 다시 분석", ParseText);
        stack.Children.Add(new TextBlock { Text = "찾은 항목", FontSize = 18, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 14, 0, 8) });
        stack.Children.Add(cards);
        AddButton(stack, "선택한 항목 Todo·캘린더에 등록", async () => await SaveAsync());
        stack.Children.Add(status);
        stack.Children.Add(new TextBlock { Text = "등록한 공지", FontSize = 18, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 8) });
        stack.Children.Add(history);
        Closed += (_, _) => { if (ReferenceEquals(current, this)) current = null; };
        Loaded += async (_, _) => await RefreshHistoryAsync();
    }

    public static void Open()
    {
        if (current is not null) { current.Activate(); return; }
        current = new AnnouncementWindow();
        current.Show();
    }

    internal static void OpenText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000)
            throw new ArgumentException("공지 문장은 8,000자 이내로 놓아 주세요.");
        Open();
        if (current is null) return;
        current.notice.Text = text;
        current.ParseText();
        current.Activate();
    }

    public static async Task OpenSourceForTodoAsync(Guid id)
    {
        Open();
        if (current is null) return;
        try
        {
            var item = await current.provider.GetAsync(id);
            var source = item is null ? null : AnnouncementImport.ReadSource(item);
            if (item is null || source is null) throw new InvalidOperationException("이 할 일의 원본 공지를 찾지 못했어요.");
            current.ShowSource(item.Title, source);
        }
        catch (Exception ex) { current.status.Text = "원본 공지를 열지 못했어요: " + ex.Message; }
    }

    private static TextBox Entry(int max = 200) => new() { MaxLength = max, Margin = new Thickness(0, 0, 0, 5) };
    private static TextBox TextArea(int height) => new() { Height = height, TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 8000,
        Margin = new Thickness(0, 0, 0, 5) };
    private static void AddLabel(Panel panel, string label, UIElement field)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 10, 0, 3) });
        panel.Children.Add(field);
    }
    private static void AddButton(Panel panel, string label, Action action) => AddButton(panel, label, () => { action(); return Task.CompletedTask; });
    private static void AddButton(Panel panel, string label, Func<Task> action)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 7, 5),
            HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => await action();
        panel.Children.Add(button);
    }

    private void PasteText()
    {
        try
        {
            if (!Clipboard.ContainsText()) throw new InvalidOperationException("클립보드에 문장이 없어요.");
            string text = Clipboard.GetText();
            if (text.Length > 8000) throw new ArgumentException("공지 문장은 8,000자 이내로 붙여 넣어 주세요.");
            notice.Text = text;
            ParseText();
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void ParseText()
    {
        try
        {
            AnnouncementDraft[] drafts = AnnouncementParser.ParseAll(notice.Text).ToArray();
            analyzedText = notice.Text;
            editors.Clear(); cards.Children.Clear();
            foreach (var draft in drafts)
            {
                var editor = new DraftEditor(draft);
                editors.Add(editor); cards.Children.Add(editor.Card);
            }
            status.Text = drafts.Any(draft => draft.DueDate is null)
                ? $"{drafts.Length}개 항목을 찾았어요. 날짜가 비어 있는 카드는 원문을 확인해 주세요."
                : $"{drafts.Length}개 항목을 찾았어요. 각 카드의 날짜와 내용을 확인해 주세요.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private async Task SaveAsync()
    {
        if (busy) return;
        busy = true;
        try
        {
            var selected = editors.Where(editor => editor.Selected.IsChecked == true).ToArray();
            if (selected.Length == 0) throw new ArgumentException("등록할 항목을 선택해 주세요.");
            if (notice.Text != analyzedText) throw new ArgumentException("공지 원문이 바뀌었어요. '입력한 문장 다시 분석'을 눌러 주세요.");
            var drafts = selected.Select(editor => editor.ToDraft(notice.Text)).ToArray();
            foreach (var draft in drafts)
            {
                if (draft.DueDate is null || string.IsNullOrWhiteSpace(draft.Title))
                    throw new ArgumentException($"'{draft.Title}'의 이름과 마감일을 확인해 주세요.");
                if (draft.StartDate > draft.DueDate) throw new ArgumentException($"'{draft.Title}'의 시작일이 마감일보다 늦어요.");
                if (draft.StartDate?.Date == draft.DueDate?.Date && draft.StartTime is string start &&
                    draft.DueTime is string end && string.CompareOrdinal(start, end) > 0)
                    throw new ArgumentException($"'{draft.Title}'의 시작 시각이 마감 시각보다 늦어요.");
                if (draft.StartTime is not null && draft.StartDate is null)
                    throw new ArgumentException($"'{draft.Title}'의 시작 시각을 쓰려면 시작일을 선택해 주세요.");
                foreach (string? time in new[] { draft.StartTime, draft.DueTime })
                    if (time is not null && !System.Text.RegularExpressions.Regex.IsMatch(time, @"^(?:[01]\d|2[0-3]):[0-5]\d$"))
                        throw new ArgumentException($"'{draft.Title}'의 시각은 24시간제 HH:mm으로 적어 주세요.");
            }
            int saved = 0;
            foreach (var editor in selected)
            {
                await AnnouncementImport.SaveAsync(provider, editor.ToDraft(notice.Text));
                editors.Remove(editor); cards.Children.Remove(editor.Card); saved++;
            }
            status.Text = $"{saved}개 항목을 Todo·캘린더에 등록했어요.";
            await RefreshHistoryAsync();
        }
        catch (Exception ex) { status.Text = "남은 항목을 등록하지 못했어요: " + ex.Message; }
        finally { busy = false; }
    }

    private async Task RefreshHistoryAsync()
    {
        try
        {
            var items = await provider.ListAsync(new WorkItemQuery { Type = WorkItemType.Todo, IncludeUnscheduled = true });
            history.Children.Clear();
            foreach (var item in items.Reverse())
            {
                var source = AnnouncementImport.ReadSource(item);
                if (source is null) continue;
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                string end = item.DueDate?.ToString("yyyy-MM-dd") ?? item.DueAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "날짜 없음";
                string period = source.StartDate is DateOnly start ? $"{start:yyyy-MM-dd} ~ {end}" : end;
                row.Children.Add(new TextBlock { Text = $"{item.Title} · {period}", TextWrapping = TextWrapping.Wrap });
                AddButton(row, "원본 공지 보기", () => ShowSource(item.Title, source));
                history.Children.Add(row);
            }
            if (history.Children.Count == 0) history.Children.Add(new TextBlock { Text = "아직 등록한 공지가 없어요." });
        }
        catch (Exception ex) { status.Text = "등록 목록을 읽지 못했어요: " + ex.Message; }
    }

    private void ShowSource(string itemTitle, AnnouncementSource source)
    {
        var view = new DesktopAgent.Appearance.ProductWindow { Title = itemTitle + " · 원본 공지",
            Width = 560, Height = 620, MinWidth = 360, MinHeight = 330, Owner = this, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "제출 형식: " + (source.Format.Length == 0 ? "미기재" : source.Format), Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBlock { Text = "확인한 요구사항", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = source.Requirements, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        panel.Children.Add(new TextBlock { Text = "붙여넣은 원문", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = source.OriginalText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        view.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        view.Show();
    }

    private sealed class DraftEditor
    {
        public readonly Border Card;
        public readonly CheckBox Selected = new() { IsChecked = true, FontSize = 16, FontWeight = FontWeights.SemiBold };
        private readonly TextBox subject = Entry(120);
        private readonly TextBox title = Entry();
        private readonly DatePicker startDate = new() { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox startTime = Entry(5);
        private readonly DatePicker dueDate = new() { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox dueTime = Entry(5);
        private readonly TextBox format = Entry(120);
        private readonly TextBox requirements = TextArea(105);

        public DraftEditor(AnnouncementDraft draft)
        {
            var panel = new StackPanel { Margin = new Thickness(13) };
            Card = new Border { Child = panel, BorderBrush = DesktopAgent.Appearance.ThemeControls.Accent,
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 12) };
            Selected.Content = draft.Title;
            panel.Children.Add(Selected);
            AddLabel(panel, "과목명", subject); subject.Text = draft.Subject;
            AddLabel(panel, "할 일 이름", title); title.Text = draft.Title;
            var dates = new Grid(); dates.ColumnDefinitions.Add(new ColumnDefinition()); dates.ColumnDefinitions.Add(new ColumnDefinition());
            var start = new StackPanel(); Grid.SetColumn(start, 0); dates.Children.Add(start);
            var end = new StackPanel(); Grid.SetColumn(end, 1); dates.Children.Add(end);
            AddLabel(start, "시작일 (선택)", startDate); startDate.SelectedDate = draft.StartDate;
            AddLabel(start, "시작 시각 (선택, HH:mm)", startTime); startTime.Text = draft.StartTime ?? "";
            AddLabel(end, "마감일", dueDate); dueDate.SelectedDate = draft.DueDate;
            AddLabel(end, "마감 시각 (선택, HH:mm)", dueTime); dueTime.Text = draft.DueTime ?? "";
            panel.Children.Add(dates);
            AddLabel(panel, "제출 형식", format); format.Text = draft.Format;
            AddLabel(panel, "세부 내용", requirements); requirements.Text = draft.Requirements;
        }

        public AnnouncementDraft ToDraft(string originalText) => new(subject.Text, title.Text, dueDate.SelectedDate,
            string.IsNullOrWhiteSpace(dueTime.Text) ? null : dueTime.Text.Trim(), format.Text, requirements.Text, originalText)
        {
            StartDate = startDate.SelectedDate,
            StartTime = string.IsNullOrWhiteSpace(startTime.Text) ? null : startTime.Text.Trim()
        };
    }
}
