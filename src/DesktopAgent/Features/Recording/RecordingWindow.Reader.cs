using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopAgent.Features.Recording;

public sealed partial class RecordingWindow
{
    private DateTimeOffset? resultExpiresAt;

    private void RenderResult()
    {
        if (summaryTab is null) return;
        results.Children.Clear(); resultScroll.ScrollToTop();
        var info = (recordings.SelectedItem as Row)?.Info;
        detailTitle.Text = info is null ? "회의 기록" : $"{info.Created.ToLocalTime():M월 d일} 회의";
        detailMeta.Text = info is null ? "" : $"{info.Created.ToLocalTime():HH:mm} 시작 · {Clock(info.DurationSeconds)}" + (info.Synthetic ? " · 합성 시험 자료" : "");
        detailMeta.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (button, selected) in new[] { (summaryTab, showingSummary), (transcriptTab, !showingSummary) })
        {
            button.SetResourceReference(Control.BackgroundProperty, selected ? "Theme.selected" : "Theme.hover");
            button.SetResourceReference(Control.BorderBrushProperty, selected ? "Theme.accent" : "Theme.edge");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        bool hasContent = showingSummary ? transcript?.Summary.Length is > 0 : transcript?.Segments.Length is > 0;
        emptyContent.Visibility = hasContent ? Visibility.Collapsed : Visibility.Visible;
        resultScroll.Visibility = hasContent ? Visibility.Visible : Visibility.Collapsed;
        emptyTitle.Text = info is null ? "선택한 녹음 없음" : info.DeletedAt is not null ? "휴지통" : showingSummary ? "요약 없음" : "전사 없음";
        emptyHint.Text = info is { DeletedAt: null, DurationSeconds: > 300 } ? "AI 처리: 5분 이내 녹음" : "";
        if (processor is null && info is { DeletedAt: null }) emptyHint.Text = "AI 연결 필요";
        emptyHint.Visibility = emptyHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        retention.Text = info?.DeletedAt is not null ? "원본 보존 · 자동 비움 없음"
            : persistedTranscript is not null && resultExpiresAt is DateTimeOffset until ? $"결과 보관 {until.ToLocalTime():yyyy.MM.dd}까지"
            : transcript is not null ? "합성 시험 결과 · 현재 화면에서만 사용"
            : "";
        retention.Visibility = retention.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (transcript is not null && hasContent)
        {
            var current = transcript;
            if (showingSummary)
            {
                for (int index = 0; index < current.Summary.Length; index++)
                {
                    var item = current.Summary[index]; int selectedIndex = index;
                    var paragraph = Paragraph(); results.Children.Add(paragraph);
                    paragraph.Children.Add(Body(item.Text, current, null, selectedIndex));
                    var evidence = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                    var times = new WrapPanel(); evidence.Children.Add(times);
                    foreach (string id in item.SegmentIds)
                    {
                        var segment = current.Segments.Single(s => s.Id == id);
                        Evidence(times, current, segment, "근거 " + Clock(segment.StartSeconds));
                    }
                    AddScheduleAction(evidence, current, null, selectedIndex, "이 요약으로 일정 초안");
                    paragraph.Children.Add(new Expander { Header = $"근거 {item.SegmentIds.Length}개 · 문장 작업", Content = evidence, Margin = new Thickness(0, 6, 0, 0), FontSize = 12, Style = (Style)FindResource("RecordingDisclosure") });
                }
            }
            else
            {
                foreach (var segment in current.Segments)
                {
                    var paragraph = Paragraph(); results.Children.Add(paragraph);
                    var time = new StackPanel { Orientation = Orientation.Horizontal };
                    Evidence(time, current, segment, Clock(segment.StartSeconds)); paragraph.Children.Add(time);
                    paragraph.Children.Add(Body(segment.Text, current, segment.Id, null));
                }
                results.Children.Add(Text("문장을 오른쪽 클릭하면 복사하거나 일정 초안으로 보낼 수 있습니다.", 12, "muted"));
            }
        }
        UpdateWorkspaceState();
    }
    private static StackPanel Paragraph() => new() { Margin = new Thickness(0, 0, 0, 22) };
    private TextBox Body(string content, RecordingResult result, string? segment, int? summary)
    {
        var text = new TextBox { Text = content, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0, 4, 0, 4), FontSize = 15,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        TextBlock.SetLineHeight(text, 25); Label(text, segment is null ? "회의 요약 문장" : "회의 전사 문장");
        text.ContextMenu = new ContextMenu();
        var copyText = new MenuItem { Header = "문장 복사" }; copyText.Click += (_, _) => { try { Clipboard.SetText(string.IsNullOrEmpty(text.SelectedText) ? text.Text : text.SelectedText); } catch { status.Text = "복사하지 못했습니다. 잠시 후 다시 시도해 주세요."; } }; text.ContextMenu.Items.Add(copyText);
        if (ScheduleRequested is not null)
            MenuAction(text.ContextMenu, segment is null ? "이 요약으로 일정 초안" : "이 전사 문장으로 일정 초안", () => SendScheduleAsync(result, segment, summary));
        return text;
    }
    private void Evidence(Panel target, RecordingResult current, TranscriptSegment segment, string label)
    {
        var button = Add(target, label, async () => { double time = await Task.Run(() => store.EvidenceTime(current, segment.Id)); await PlayAsync(current.RecordingId, time); });
        button.Margin = new Thickness(0, 0, 8, 4); button.FontSize = 12; button.MinWidth = 58;
        button.ToolTip = $"{Clock(segment.StartSeconds)}부터 원본 재생"; Label(button, $"{Clock(segment.StartSeconds)}부터 원본 재생");
    }
    private void CopyCurrent()
    {
        if (transcript is null) return;
        string content = showingSummary ? string.Join("\n\n", transcript.Summary.Select(s => s.Text))
            : string.Join("\n\n", transcript.Segments.Select(s => $"[{Clock(s.StartSeconds)}] {s.Text}"));
        if (!string.IsNullOrEmpty(content)) Clipboard.SetText(content);
    }
}
