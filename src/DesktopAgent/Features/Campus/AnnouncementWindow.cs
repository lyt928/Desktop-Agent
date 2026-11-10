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

    /// <summary>
    /// Opens review cards rebuilt from the dashboard's waiting list. The original text was never kept,
    /// so the notice box only names the source; saving still goes through the normal confirmation.
    /// </summary>
    internal static void OpenDrafts(IReadOnlyList<AnnouncementDraft> drafts, string sourceNote)
    {
        if (drafts.Count == 0) return;
        Open();
        if (current is null) return;
        current.notice.Text = sourceNote;
        current.analyzedText = sourceNote;
        current.editors.Clear(); current.cards.Children.Clear();
        foreach (var draft in drafts)
        {
            var editor = new DraftEditor(draft with { OriginalText = sourceNote });
            current.editors.Add(editor); current.cards.Children.Add(editor.Card);
        }
        current.status.Text = $"확인 대기에서 {drafts.Count}개 항목을 가져왔어요. 각 카드의 종류·날짜·내용을 확인해 주세요.";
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
            status.Text = drafts.Any(draft => draft.Kind != AnnouncementKind.Todo && draft.DueDate is null && draft.StartDate is null)
                ? $"{drafts.Length}개 항목을 찾았어요. 날짜가 비어 있는 카드는 원문을 확인해 주세요."
                : $"{drafts.Length}개 항목을 찾았어요. 각 카드의 종류·날짜·내용을 확인해 주세요.";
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
                if (string.IsNullOrWhiteSpace(draft.Title)) throw new ArgumentException("이름이 빈 카드가 있어요.");
                if (draft.Kind == AnnouncementKind.DeadlineTodo && draft.DueDate is null)
                    throw new ArgumentException($"'{draft.Title}'의 마감일을 확인해 주세요. 날짜가 없으면 종류를 '할 일'로 바꿔 주세요.");
                if (draft.Kind == AnnouncementKind.Event && draft.StartDate is null)
                    throw new ArgumentException($"'{draft.Title}'의 날짜를 선택해 주세요.");
                if (draft.Kind == AnnouncementKind.Todo && draft.DueDate is null && (draft.StartDate is not null || draft.DueTime is not null))
                    throw new ArgumentException($"'{draft.Title}'의 시작일이나 시각을 쓰려면 기한 날짜도 선택해 주세요.");
                if (draft.StartDate > draft.DueDate) throw new ArgumentException($"'{draft.Title}'의 시작일이 마감·종료일보다 늦어요.");
                if (draft.Kind == AnnouncementKind.Event && draft.StartTime is null && draft.DueTime is not null)
                    throw new ArgumentException($"'{draft.Title}'의 종료 시각을 쓰려면 시작 시각도 적어 주세요.");
                if (draft.StartDate?.Date == draft.DueDate?.Date && draft.StartTime is string start &&
                    draft.DueTime is string end && string.CompareOrdinal(start, end) > 0)
                    throw new ArgumentException($"'{draft.Title}'의 시작 시각이 마감 시각보다 늦어요.");
                if (draft.StartTime is not null && draft.StartDate is null)
                    throw new ArgumentException($"'{draft.Title}'의 시작 시각을 쓰려면 시작일을 선택해 주세요.");
                foreach (string? time in new[] { draft.StartTime, draft.DueTime })
                    if (time is not null && !System.Text.RegularExpressions.Regex.IsMatch(time, @"^(?:[01]\d|2[0-3]):[0-5]\d$"))
                        throw new ArgumentException($"'{draft.Title}'의 시각은 24시간제 HH:mm으로 적어 주세요.");
            }
            int todos = 0, events = 0;
            foreach (var editor in selected)
            {
                var draft = editor.ToDraft(notice.Text);
                await AnnouncementImport.SaveAnyAsync(provider, draft);
                if (draft.Kind == AnnouncementKind.Event) events++; else todos++;
                editors.Remove(editor); cards.Children.Remove(editor.Card);
            }
            status.Text = $"{todos + events}개 항목을 등록했어요. (Todo {todos}개 · 캘린더 일정 {events}개)";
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
        // Order matches AnnouncementKind.
        private readonly ComboBox kind = new() { Width = 190, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5),
            ItemsSource = new[] { "할 일 (날짜 없음)", "기한이 있는 할 일", "일정 (특정 시점)" } };
        private readonly TextBox subject = Entry(120);
        private readonly TextBox title = Entry();
        private readonly DatePicker startDate = new() { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox startTime = Entry(5);
        private readonly DatePicker dueDate = new() { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBox dueTime = Entry(5);
        private readonly TextBox location = Entry(200);
        private readonly TextBox format = Entry(120);
        private readonly TextBox requirements = TextArea(105);
        private readonly TextBlock titleLabel = Label(), startLabel = Label(), startTimeLabel = Label(),
            dueLabel = Label(), dueTimeLabel = Label(), locationLabel = Label("장소 (선택)");

        public AnnouncementKind Kind => (AnnouncementKind)Math.Max(0, kind.SelectedIndex);

        public DraftEditor(AnnouncementDraft draft)
        {
            var panel = new StackPanel { Margin = new Thickness(13) };
            Card = new Border { Child = panel, BorderBrush = DesktopAgent.Appearance.ThemeControls.Accent,
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 12) };
            Selected.Content = draft.Title;
            panel.Children.Add(Selected);
            Add(panel, Label("종류"), kind); kind.SelectedIndex = (int)draft.Kind;
            AddLabel(panel, "과목명", subject); subject.Text = draft.Subject;
            Add(panel, titleLabel, title); title.Text = draft.Title;
            var dates = new Grid(); dates.ColumnDefinitions.Add(new ColumnDefinition()); dates.ColumnDefinitions.Add(new ColumnDefinition());
            var start = new StackPanel(); Grid.SetColumn(start, 0); dates.Children.Add(start);
            var end = new StackPanel(); Grid.SetColumn(end, 1); dates.Children.Add(end);
            Add(start, startLabel, startDate); startDate.SelectedDate = draft.StartDate;
            Add(start, startTimeLabel, startTime); startTime.Text = draft.StartTime ?? "";
            Add(end, dueLabel, dueDate); dueDate.SelectedDate = draft.DueDate;
            Add(end, dueTimeLabel, dueTime); dueTime.Text = draft.DueTime ?? "";
            panel.Children.Add(dates);
            if (draft.DateInferred)
            {
                var hint = new TextBlock { Text = "연도·월·요일이 적혀 있지 않아 문맥으로 정한 날짜예요. 날짜를 확인해 주세요.",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
                panel.Children.Add(hint);
            }
            Add(panel, locationLabel, location); location.Text = draft.Location;
            AddLabel(panel, "제출 형식", format); format.Text = draft.Format;
            AddLabel(panel, "세부 내용", requirements); requirements.Text = draft.Requirements;
            kind.SelectionChanged += (_, _) => ApplyKind();
            ApplyKind();
        }

        private static TextBlock Label(string text = "") => new() { Text = text, Margin = new Thickness(0, 10, 0, 3) };
        private static void Add(Panel panel, TextBlock label, UIElement field) { panel.Children.Add(label); panel.Children.Add(field); }

        // Same fields, worded for the selected kind. An event's second date/time is its end.
        private void ApplyKind()
        {
            bool isEvent = Kind == AnnouncementKind.Event;
            titleLabel.Text = isEvent ? "일정 이름" : "할 일 이름";
            startLabel.Text = isEvent ? "날짜 (시작일)" : "시작일 (선택)";
            startTimeLabel.Text = isEvent ? "시작 시각 (비우면 종일, HH:mm)" : "시작 시각 (선택, HH:mm)";
            dueLabel.Text = isEvent ? "종료일 (선택)" : Kind == AnnouncementKind.Todo ? "기한 (선택)" : "마감일";
            dueTimeLabel.Text = isEvent ? "종료 시각 (선택, HH:mm)" : Kind == AnnouncementKind.Todo ? "기한 시각 (선택, HH:mm)" : "마감 시각 (선택, HH:mm)";
            locationLabel.Visibility = location.Visibility = isEvent ? Visibility.Visible : Visibility.Collapsed;
        }

        public AnnouncementDraft ToDraft(string originalText) => new(subject.Text, title.Text, dueDate.SelectedDate,
            string.IsNullOrWhiteSpace(dueTime.Text) ? null : dueTime.Text.Trim(), format.Text, requirements.Text, originalText)
        {
            StartDate = startDate.SelectedDate,
            StartTime = string.IsNullOrWhiteSpace(startTime.Text) ? null : startTime.Text.Trim(),
            Kind = Kind,
            Location = Kind == AnnouncementKind.Event ? location.Text.Trim() : ""
        };
    }
}
