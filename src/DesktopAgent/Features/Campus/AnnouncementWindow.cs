using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Campus;

internal sealed class AnnouncementWindow : DesktopAgent.Appearance.ProductWindow
{
    private static AnnouncementWindow? current;
    private readonly LocalProvider provider;
    private readonly TextBox recognized = TextArea(130);
    private readonly ComboBox candidates = new() { Margin = new Thickness(0, 0, 0, 5) };
    private readonly TextBox subject = Entry();
    private readonly TextBox title = Entry();
    private readonly System.Windows.Controls.DatePicker dueDate = new() { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox dueTime = Entry();
    private readonly TextBox format = Entry();
    private readonly TextBox requirements = TextArea(110);
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly Image preview = new() { MaxHeight = 180, Stretch = System.Windows.Media.Stretch.Uniform,
        Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel history = new();
    private byte[]? capturedPng;
    private string originalText = "";
    private bool busy;
    private readonly List<AnnouncementDraft> drafts = new();
    private int activeIndex = -1;

    private AnnouncementWindow()
    {
        provider = ((App)Application.Current).WorkItems;
        Title = "오리의 과제 공지 등록";
        Width = 600; Height = 750; MinWidth = 440; MinHeight = 500;
        ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        var stack = new StackPanel { Margin = new Thickness(22, 12, 22, 22) };
        Content = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        stack.Children.Add(new TextBlock { Text = "공지 화면을 캡처하거나 공지 문장을 붙여 넣어 주세요. 등록 전에 모두 수정할 수 있어요.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var inputs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        stack.Children.Add(inputs);
        AddButton(inputs, "캡처 붙여넣기", async () => await ReadClipboardImageAsync());
        AddButton(inputs, "이미지 파일 열기", async () => await OpenImageAsync());
        AddButton(inputs, "문장 붙여넣기", PasteText);
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length == 1)
                await LoadImageFileAsync(files[0]);
        };
        stack.Children.Add(preview);
        AddLabel(stack, "인식한 문장 · 필요하면 고친 뒤 다시 분석", recognized);
        AddButton(stack, "문장에서 정보 찾기", ParseText);
        AddLabel(stack, "찾은 시험·과제 (선택해서 각각 확인)", candidates);
        candidates.SelectionChanged += (_, _) => SelectDraft(candidates.SelectedIndex);
        AddLabel(stack, "과목명 (선택)", subject);
        AddLabel(stack, "할 일 이름", title);
        stack.Children.Add(new TextBlock { Text = "마감일", Margin = new Thickness(0, 10, 0, 3) });
        stack.Children.Add(dueDate);
        AddLabel(stack, "마감 시각 (없으면 비워두기, 예: 18:00)", dueTime);
        AddLabel(stack, "제출 형식 (예: PDF)", format);
        AddLabel(stack, "세부 요구사항 · 확인한 원문을 참고해 수정", requirements);
        AddButton(stack, "찾은 항목 모두 Todo·캘린더에 등록", async () => await SaveAsync());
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

    public static async System.Threading.Tasks.Task OpenSourceForTodoAsync(Guid id)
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

    private static TextBox Entry() => new() { MaxLength = 200, Margin = new Thickness(0, 0, 0, 5) };
    private static TextBox TextArea(int height) => new() { Height = height, TextWrapping = TextWrapping.Wrap,
        AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 8000,
        Margin = new Thickness(0, 0, 0, 5) };
    private static void AddLabel(Panel panel, string label, UIElement field)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 10, 0, 3) });
        panel.Children.Add(field);
    }
    private static void AddButton(Panel panel, string label, Action action) => AddButton(panel, label, () => { action(); return System.Threading.Tasks.Task.CompletedTask; });
    private static void AddButton(Panel panel, string label, Func<System.Threading.Tasks.Task> action)
    {
        var button = new Button { Content = label, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 7, 5),
            HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += async (_, _) => await action();
        panel.Children.Add(button);
    }

    private async System.Threading.Tasks.Task ReadClipboardImageAsync()
    {
        try
        {
            if (!Clipboard.ContainsImage()) throw new InvalidOperationException("클립보드에 이미지가 없어요. Win+Shift+S로 공지를 캡처한 뒤 다시 눌러 주세요.");
            BitmapSource image = Clipboard.GetImage() ?? throw new InvalidOperationException("클립보드 이미지를 읽지 못했어요.");
            await LoadBitmapAsync(image);
        }
        catch (Exception ex) { status.Text = "캡처를 읽지 못했어요: " + ex.Message; }
    }

    private async System.Threading.Tasks.Task OpenImageAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "이미지|*.png;*.jpg;*.jpeg;*.bmp", Multiselect = false };
        if (dialog.ShowDialog(this) == true) await LoadImageFileAsync(dialog.FileName);
    }

    private async System.Threading.Tasks.Task LoadImageFileAsync(string path)
    {
        try
        {
            if (!new[] { ".png", ".jpg", ".jpeg", ".bmp" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
                throw new ArgumentException("PNG·JPG·BMP 이미지만 열 수 있어요.");
            var file = new FileInfo(path);
            if (file.Length > 10_000_000) throw new ArgumentException("이미지는 10MB 이하여야 해요.");
            byte[] bytes = await File.ReadAllBytesAsync(path);
            using var stream = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            await LoadBitmapAsync(decoder.Frames[0]);
        }
        catch (Exception ex) { status.Text = "이미지를 읽지 못했어요: " + ex.Message; }
    }

    private async System.Threading.Tasks.Task LoadBitmapAsync(BitmapSource image)
    {
        if (busy) return;
        if ((long)image.PixelWidth * image.PixelHeight > 12_000_000) throw new ArgumentException("이미지가 너무 커요. 공지 부분만 캡처해 주세요.");
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream(); encoder.Save(stream);
        byte[] png = stream.ToArray();
        capturedPng = png; originalText = ""; recognized.Text = "";
        preview.Source = image; preview.Visibility = Visibility.Visible;
        busy = true; status.Text = "캡처의 글자를 읽는 중...";
        try
        {
            string text = await AnnouncementImport.RecognizeAsync(png);
            originalText = text; recognized.Text = text;
            ParseText();
            status.Text = "글자를 읽었어요. 마감일·시각·제출 형식을 원본과 비교해 주세요.";
        }
        catch (Exception ex) { status.Text = "글자 인식 실패: " + ex.Message + " 문장을 직접 붙여 넣을 수도 있어요."; }
        finally { busy = false; }
    }

    private void PasteText()
    {
        try
        {
            if (!Clipboard.ContainsText()) throw new InvalidOperationException("클립보드에 문장이 없어요.");
            string text = Clipboard.GetText();
            if (text.Length > 8000) throw new ArgumentException("공지 문장은 8,000자 이내로 붙여 넣어 주세요.");
            capturedPng = null; preview.Source = null; preview.Visibility = Visibility.Collapsed;
            originalText = text; recognized.Text = text; ParseText();
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void ParseText()
    {
        try
        {
            drafts.Clear(); drafts.AddRange(AnnouncementParser.ParseAll(recognized.Text));
            activeIndex = -1; candidates.Items.Clear();
            foreach (var draft in drafts) candidates.Items.Add(draft.Title);
            candidates.SelectedIndex = 0;
            status.Text = drafts.Any(draft => draft.DueDate is null)
                ? "일부 날짜를 확정하지 못했어요. 항목별로 원본을 확인해 주세요."
                : $"{drafts.Count}개 항목을 찾았어요. 각각 확인한 뒤 한 번에 등록할 수 있어요.";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void SelectDraft(int index)
    {
        if (activeIndex >= 0 && activeIndex < drafts.Count) drafts[activeIndex] = CurrentDraft(drafts[activeIndex]);
        activeIndex = index;
        if (index < 0 || index >= drafts.Count) return;
        var draft = drafts[index];
        subject.Text = draft.Subject; title.Text = draft.Title; dueDate.SelectedDate = draft.DueDate;
        dueTime.Text = draft.DueTime ?? ""; format.Text = draft.Format; requirements.Text = draft.Requirements;
    }

    private AnnouncementDraft CurrentDraft(AnnouncementDraft previous) => new(subject.Text, title.Text,
        dueDate.SelectedDate, string.IsNullOrWhiteSpace(dueTime.Text) ? null : dueTime.Text.Trim(),
        format.Text, requirements.Text, previous.OriginalText);

    private async System.Threading.Tasks.Task SaveAsync()
    {
        if (busy) return;
        busy = true;
        try
        {
            if (drafts.Count == 0) throw new ArgumentException("먼저 공지 문장에서 정보를 찾아 주세요.");
            if (activeIndex >= 0) drafts[activeIndex] = CurrentDraft(drafts[activeIndex]);
            foreach (var draft in drafts)
            {
                if (draft.DueDate is null || string.IsNullOrWhiteSpace(draft.Title))
                    throw new ArgumentException($"'{draft.Title}'의 이름과 날짜를 확인해 주세요.");
                if (draft.DueTime is not null && !System.Text.RegularExpressions.Regex.IsMatch(draft.DueTime, @"^(?:[01]\d|2[0-3]):[0-5]\d$"))
                    throw new ArgumentException($"'{draft.Title}'의 시각은 24시간제 HH:mm으로 적어 주세요.");
            }
            int saved = 0;
            activeIndex = -1; candidates.Items.Clear();
            while (drafts.Count > 0)
            {
                await AnnouncementImport.SaveAsync(provider, drafts[0], capturedPng);
                drafts.RemoveAt(0); saved++;
            }
            status.Text = $"{saved}개 항목을 Todo·캘린더에 등록했어요. 아래에서 원본 공지를 다시 볼 수 있어요.";
            await RefreshHistoryAsync();
        }
        catch (Exception ex)
        {
            if (candidates.Items.Count == 0 && drafts.Count > 0)
            {
                foreach (var draft in drafts) candidates.Items.Add(draft.Title);
                candidates.SelectedIndex = 0;
            }
            status.Text = "남은 항목을 등록하지 못했어요: " + ex.Message;
        }
        finally { busy = false; }
    }

    private async System.Threading.Tasks.Task RefreshHistoryAsync()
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
                string date = item.DueDate?.ToString("yyyy-MM-dd") ?? item.DueAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "날짜 없음";
                row.Children.Add(new TextBlock { Text = $"{item.Title} · {date}", TextWrapping = TextWrapping.Wrap });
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
        panel.Children.Add(new TextBlock { Text = "인식한 원문", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = source.OriginalText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        string? imagePath = AnnouncementImport.ImagePath(source);
        if (imagePath is not null) AddButton(panel, "원본 캡처 열기", () => Process.Start(new ProcessStartInfo(imagePath) { UseShellExecute = true }));
        view.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        view.Show();
    }
}
