using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Recording;

// Detail of 회의록 (7-3b): head information, 요약 | 전사 rows, empty states, and the transfer card.
public sealed partial class RecordingWindow
{
    private DateTimeOffset? resultExpiresAt;

    private void RenderResult()
    {
        if (summaryTab is null) return;
        results.Children.Clear(); resultScroll.ScrollToTop(); detailBody.Content = null;
        var info = (recordings.SelectedItem as Row)?.Info;
        switchingTabs = true; (showingSummary ? summaryTab : transcriptTab).IsChecked = true; switchingTabs = false;
        detailHead.Visibility = detailTabs.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        if (info is null)
        {
            Show(new EmptyState { Icon = "file-text", Title = "선택한 녹음 없음", Text = recordings.Items.Count == 0 ? null : "왼쪽 목록에서 녹음 선택" });
            UpdateWorkspaceState(); return;
        }
        detailTitle.Text = $"{info.Created.ToLocalTime():M월 d일} 회의";
        detailMeta.Text = $"{info.Created.ToLocalTime():HH:mm} 시작 · {Clock(info.DurationSeconds)}"
            + (info.DeletedAt is not null ? " · 휴지통 · 복원 가능"
                : persistedTranscript is not null && resultExpiresAt is DateTimeOffset until ? $" · 결과 보관 {until.ToLocalTime():MM.dd}까지"
                : transcript is not null ? " · 합성 시험 결과 · 화면에서만" : "")
            + (info.Synthetic ? " · 합성 시험 자료" : "");

        bool hasContent = showingSummary ? transcript?.Summary.Length is > 0 : transcript?.Segments.Length is > 0;
        if (approvedRecording is not null && approvedRecording.Id == info.Id) results.Children.Add(ConsentCard(approvedRecording));
        else if (aiCancellation is not null) results.Children.Add(Processing());
        else if (loadingResult) Show(new EmptyState { Icon = "file-text", Title = "결과 불러오는 중" });
        else if (hasContent && transcript is { } current)
        {
            if (showingSummary)
                for (int index = 0; index < current.Summary.Length; index++) results.Children.Add(SummaryRow(current, index));
            else
                foreach (var segment in current.Segments) results.Children.Add(TranscriptRow(current, segment));
        }
        else Show(EmptyResult(info));
        UpdateWorkspaceState();
    }

    private void Show(FrameworkElement element) => detailBody.Content = element;

    // 결과 없음: '요약 없음' + 요약 만들기 (only with a transcript), '전사 없음' + 전사 만들기; over 5 minutes a note instead.
    private FrameworkElement EmptyResult(RecordingInfo info)
    {
        if (info.DeletedAt is not null) return new EmptyState { Icon = "trash", Title = "휴지통의 녹음", Text = "⋯ › 복원 후 재생·전사" };
        var empty = new EmptyState { Icon = "file-text", Title = showingSummary ? "요약 없음" : "전사 없음" };
        if (processor is null) { empty.Text = "AI 연결 필요"; return empty; }
        if (info.DurationSeconds > RecordingAiPolicy.MaximumSeconds)
        {
            empty.Content = new StatusLine { Kind = StatusKind.Info, Text = "AI 처리는 5분 이내 녹음만", HorizontalAlignment = HorizontalAlignment.Center };
            return empty;
        }
        if (HasProcessingRequest())
        {
            empty.Text = "보낸 요청의 결과 확인 필요 · 같은 요청 다시 보내지 않음";
            empty.Content = GuardedButton("처리 상태 확인", "Ui.Button", "refresh-cw", ReopenAiAsync);
            return empty;
        }
        if (showingSummary && transcript is not { Segments.Length: > 0 }) { empty.Text = "전사를 만든 뒤 요약 가능"; return empty; }
        bool summary = showingSummary;
        empty.Content = GuardedButton(summary ? "요약 만들기" : "전사 만들기", "Ui.Button.Primary", summary ? "file-text" : "mic", () => PrepareAiAsync(summary));
        return empty;
    }

    // Transfer card: every value comes from the policy, the reservation for this request, and the usage ledger.
    private FrameworkElement ConsentCard(RecordingInfo info)
    {
        bool summary = approvedSummary;
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14, 16, 14),
            MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        card.SetResourceReference(Border.BorderBrushProperty, "Theme.edge");
        var panel = new StackPanel();
        card.Child = panel;
        AutomationProperties.SetName(card, "보낼 내용 확인");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var notYet = Muted(Mono("아직 보내지 않음"));
        DockPanel.SetDock(notYet, Dock.Right); header.Children.Add(notYet);
        header.Children.Add(new TextBlock { Text = (summary ? "요약 만들기" : "전사 만들기") + " · 보낼 내용 확인", FontSize = 13, FontWeight = FontWeights.Bold });
        panel.Children.Add(header);

        int segments = transcript?.Segments.Length ?? 0;
        panel.Children.Add(CardRow("보내는 것", Plain(summary
            ? $"이 녹음의 전사 문장 {segments}개 · 원본 음성·다른 녹음 제외"
            : $"이 녹음 원본 1개 ({Clock(info.DurationSeconds)}) · 다른 녹음·파일 제외")));
        panel.Children.Add(CardRow("받는 곳", Plain("OpenAI "), Mono(summary ? RecordingAiPolicy.SummaryModel : RecordingAiPolicy.AudioModel)));
        panel.Children.Add(CardRow("최대 예약", Mono(Dollars(approvedReserve, "0.000")), Plain(" · 실제 사용량으로 정산")));
        string until = $" · {RecordingAiPolicy.LastDay:M월 d일}까지";
        panel.Children.Add(usage is { } u
            ? CardRow("남은 허가", Mono($"{Math.Max(0, RecordingAiPolicy.RequestLimit - u.Requests)}회 · {Dollars(Math.Max(0, RecordingAiPolicy.TotalMicroUsd - u.MicroUsd))}"), Plain(until))
            : CardRow("남은 허가", Plain("확인 불가"), Plain(until)));
        panel.Children.Add(CardRow("결과 보관", Plain($"{RecordingStore.ResultRetentionDays}일 · 원본은 이 컴퓨터에만")));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var send = StyledButton("보내기", "Ui.Button.Primary", "check");
        send.IsEnabled = DateTimeOffset.UtcNow < RecordingAiPolicy.ExpiresAt;
        send.Click += async (_, _) =>
        {
            if (busy || aiCancellation is not null) return;
            try { await ConfirmAiAsync(); }
            catch (InvalidOperationException e) { SetStatus(StatusKind.Error, e.Message); approvedRecording = null; RenderResult(); }
        };
        var back = StyledButton("돌아가기", "Ui.Button.Quiet");
        back.Margin = new Thickness(6, 0, 0, 0);
        back.Click += (_, _) => { approvedRecording = null; SetStatus(StatusKind.Info, "보내지 않음"); RenderResult(); };
        foreach (var button in new[] { send, back }) { button.Height = 28; buttons.Children.Add(button); }
        panel.Children.Add(buttons);
        return card;

        static TextBlock Plain(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    }

    private static FrameworkElement CardRow(string label, params TextBlock[] values)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var name = Muted(new TextBlock { Text = label, FontSize = 12, Width = 72, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) });
        DockPanel.SetDock(name, Dock.Left); row.Children.Add(name);
        var value = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        foreach (var part in values)
            value.Inlines.Add(new System.Windows.Documents.Run(part.Text) { FontFamily = part.FontFamily, FontSize = part.FontSize });
        row.Children.Add(value);
        return row;
    }

    private static TextBlock Mono(string text) => new() { Text = text, FontSize = 12, FontFamily = AppTheme.PixelMonoFont, Tag = "ThemeTitle", VerticalAlignment = VerticalAlignment.Center };

    private FrameworkElement Processing()
    {
        var line = new StatusLine { Kind = StatusKind.Info, Text = "처리 중 · 중단해도 원본 보존", ActionText = "처리 중단", HorizontalAlignment = HorizontalAlignment.Left };
        line.ActionClick += (_, e) => { e.Handled = true; aiCancellation?.Cancel(); };
        return line;
    }

    // ---- Rows ----------------------------------------------------------------------------------------------

    private FrameworkElement SummaryRow(RecordingResult result, int index)
    {
        var item = result.Summary[index];
        var dot = new Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 8, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        dot.SetResourceReference(Shape.FillProperty, "Theme.accent");
        var lead = new Border { Width = 4, Child = dot, VerticalAlignment = VerticalAlignment.Top };
        var evidence = item.SegmentIds.Select(id => result.Segments.Single(s => s.Id == id)).ToArray();
        return SentenceRow(item.Text, lead, $"근거 {evidence.Length}", "회의 요약 문장", result, null, index, evidence, 10, new Thickness(8, 6, 8, 6), 32);
    }

    private FrameworkElement TranscriptRow(RecordingResult result, TranscriptSegment segment)
    {
        var time = Muted(Mono(Clock(segment.StartSeconds)));
        time.Width = 40; time.VerticalAlignment = VerticalAlignment.Top; time.Margin = new Thickness(0, 2, 0, 0);
        return SentenceRow(segment.Text, time, null, "회의 전사 문장", result, segment.Id, null, [segment], 12, new Thickness(8, 5, 8, 5), 30);
    }

    // A sentence row: click copies it, '일정으로' replaces the right label on hover, and the context menu keeps
    // 문장 복사 · 일정으로 · 근거 시각부터 재생.
    private FrameworkElement SentenceRow(string text, FrameworkElement lead, string? label, string name, RecordingResult result,
        string? segmentId, int? summaryIndex, TranscriptSegment[] evidence, double gap, Thickness padding, double minHeight)
    {
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new DockPanel { Margin = padding };
        lead.Margin = new Thickness(lead.Margin.Left, lead.Margin.Top, gap, 0);
        DockPanel.SetDock(lead, Dock.Left); content.Children.Add(lead);

        var right = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 1, 0, 0) };
        TextBlock? caption = null;
        if (label is not null) { caption = Muted(Mono(label)); caption.HorizontalAlignment = HorizontalAlignment.Right; right.Children.Add(caption); }
        Button? schedule = null;
        if (ScheduleRequested is not null)
        {
            schedule = new Button { Content = "일정으로", FontSize = 12, FontWeight = FontWeights.Medium, Visibility = Visibility.Hidden,
                Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "공지에서 찾기로 보내기 · 확인 후 등록" };
            schedule.SetResourceReference(StyleProperty, "Ui.Button.Action");
            schedule.SetResourceReference(ForegroundProperty, "Theme.accent-text");
            AutomationProperties.SetName(schedule, "이 문장 일정으로");
            schedule.Click += async (_, e) => { e.Handled = true; await RunAsync(() => SendScheduleAsync(result, segmentId, summaryIndex)); };
            right.Children.Add(schedule);
        }
        DockPanel.SetDock(right, Dock.Right); content.Children.Add(right);
        content.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20 });

        var row = new Border { MinHeight = minHeight, Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent, Focusable = true,
            Cursor = Cursors.Hand, Child = new Grid { Children = { hover, content } } };
        AutomationProperties.SetName(row, name + ": " + text);
        AutomationProperties.SetHelpText(row, "누르면 복사");
        row.FocusVisualStyle = null;

        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
            if (schedule is not null)
            {
                schedule.Visibility = on ? Visibility.Visible : Visibility.Hidden;
                if (caption is not null) caption.Visibility = on ? Visibility.Hidden : Visibility.Visible;
            }
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(row.IsKeyboardFocusWithin);
        row.GotKeyboardFocus += (_, _) => Hover(true);
        row.LostKeyboardFocus += (_, _) => Hover(row.IsMouseOver || row.IsKeyboardFocusWithin);
        row.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not DependencyObject source || !IsIn(source, schedule)) { e.Handled = true; Copy(text); } };
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space && e.OriginalSource == row) { e.Handled = true; Copy(text); } };

        var menu = new ContextMenu();
        AddMenu(menu, "문장 복사", () => { Copy(text); return Task.CompletedTask; });
        if (ScheduleRequested is not null) AddMenu(menu, "일정으로", () => SendScheduleAsync(result, segmentId, summaryIndex));
        foreach (var segment in evidence)
            AddMenu(menu, evidence.Length == 1 ? "근거 시각부터 재생" : $"{Clock(segment.StartSeconds)}부터 재생", async () =>
            {
                double time = await Task.Run(() => store.EvidenceTime(result, segment.Id));
                await PlayAsync(result.RecordingId, time);
            });
        row.ContextMenu = menu;
        return row;
    }

    private static bool IsIn(DependencyObject source, DependencyObject? target)
    {
        for (var node = source; node is not null && target is not null; node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == target) return true;
        return false;
    }

    private void AddMenu(ContextMenu menu, string title, Func<Task> action)
    {
        var item = new MenuItem { Header = title };
        item.Click += async (_, _) => await RunAsync(action);
        menu.Items.Add(item);
    }

    private void Copy(string text)
    {
        try { Clipboard.SetText(text); SetStatus(StatusKind.Success, "복사됨"); }
        catch { SetStatus(StatusKind.Error, "복사 실패 · 잠시 후 다시"); }
    }

    private void CopyCurrent()
    {
        if (transcript is null) throw new InvalidOperationException("복사할 결과 없음");
        string content = showingSummary ? string.Join("\n\n", transcript.Summary.Select(s => s.Text))
            : string.Join("\n\n", transcript.Segments.Select(s => $"[{Clock(s.StartSeconds)}] {s.Text}"));
        if (string.IsNullOrEmpty(content)) throw new InvalidOperationException("복사할 결과 없음");
        Clipboard.SetText(content);
    }

    private static string Dollars(long micro, string format) => "$" + (micro / 1_000_000m).ToString(format, CultureInfo.InvariantCulture);
}
