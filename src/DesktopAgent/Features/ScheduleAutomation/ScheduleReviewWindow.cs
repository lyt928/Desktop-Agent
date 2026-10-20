using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DesktopAgent.Features.ScheduleAutomation;

internal sealed class ScheduleReviewWindow : DesktopAgent.Appearance.ProductWindow
{
    internal ScheduleRegistration Registration { get; }
    internal TextBox TitleInput { get; } = new() { MaxLength = 300 };
    internal TextBox DateInput { get; } = new() { MaxLength = 10 };
    internal TextBox StartInput { get; } = new() { MaxLength = 5, Width = 100 };
    internal TextBox EndInput { get; } = new() { MaxLength = 5, Width = 100 };
    internal CheckBox AllDayInput { get; } = new() { Content = "종일 일정" };
    private readonly Button save = new() { Content = "확인하고 등록", Padding = new Thickness(12, 6, 12, 6) };
    private readonly TextBlock uncertain = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4), Foreground = DesktopAgent.Appearance.AppTheme.Brush("danger") };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };

    public ScheduleReviewWindow(ScheduleRegistration registration)
    {
        Registration = registration;
        Title = "일정 초안 확인";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = panel;
        panel.Children.Add(new TextBlock
        {
            Text = (registration.Extraction.Method == EventExtractionMethod.Ai ? "AI 일정 초안" : "로컬 규칙 추출 초안") +
                " · " + ScheduleInput.SourceLabel(registration.Extraction.Source) + "\n확인·등록 전에는 일정이 저장되지 않습니다.",
            TextWrapping = TextWrapping.Wrap
        });

        var fields = registration.Extraction.UncertainFields;
        uncertain.Text = fields.Count == 0 ? string.Empty :
            "다시 확인해 주세요: " + string.Join(" · ", fields.Distinct().Select(FormatField));
        uncertain.Visibility = fields.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (fields.Count > 0) panel.Children.Add(uncertain);
        panel.Children.Add(new TextBlock
        {
            Text = registration.Extraction.Guidance,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });

        AddRow(panel, "제목", TitleInput);
        AddRow(panel, "날짜 (yyyy-MM-dd)", DateInput);
        AddRow(panel, "시간 옵션", AllDayInput);
        AddRow(panel, "시작 (HH:mm)", StartInput);
        AddRow(panel, "종료 (HH:mm, 선택)", EndInput);
        panel.Children.Add(new TextBlock
        {
            Text = "서울 시간 · 시각이 없는 일정은 종일로 저장됩니다. 종료 시각은 비워 둘 수 있습니다.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0)
        });

        TitleInput.Text = registration.DisplayTitle;
        DateInput.Text = registration.DisplayDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        StartInput.Text = FormatTime(registration.DisplayStartTime);
        EndInput.Text = FormatTime(registration.DisplayEndTime);
        AllDayInput.IsChecked = registration.DisplayAllDay;
        HighlightUncertainInputs(fields);

        panel.Children.Add(notice);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(buttons);
        buttons.Children.Add(save);
        var close = new Button { Content = "닫기 / 취소", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
        buttons.Children.Add(close);
        save.Click += async (_, _) => await SaveAsync();
        close.Click += (_, _) => Close();
        AllDayInput.Checked += (_, _) => UpdateTimeControls();
        AllDayInput.Unchecked += (_, _) => UpdateTimeControls();
        Closing += (_, e) => { if (registration.Busy) e.Cancel = true; else registration.Cancel(); };
        UpdateTimeControls();
        Update();
    }

    private static void AddRow(Panel panel, string label, UIElement field)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 10, 0, 4) });
        panel.Children.Add(field);
    }

    private static string FormatTime(TimeOnly? value) =>
        value?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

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

    private void HighlightUncertainInputs(System.Collections.Generic.IReadOnlyList<EventDraftField> fields)
    {
        var highlight = new Thickness(2);
        if (fields.Contains(EventDraftField.Title)) TitleInput.BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("danger");
        if (fields.Contains(EventDraftField.Date)) DateInput.BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("danger");
        if (fields.Contains(EventDraftField.Time) || fields.Contains(EventDraftField.Meridiem))
        {
            StartInput.BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("danger");
            AllDayInput.Foreground = DesktopAgent.Appearance.AppTheme.Brush("danger");
            AllDayInput.FontWeight = FontWeights.Bold;
        }
        if (fields.Contains(EventDraftField.EndTime) || fields.Contains(EventDraftField.Meridiem))
            EndInput.BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("danger");
        if (fields.Contains(EventDraftField.Title)) TitleInput.BorderThickness = highlight;
        if (fields.Contains(EventDraftField.Date)) DateInput.BorderThickness = highlight;
        if (fields.Contains(EventDraftField.Time) || fields.Contains(EventDraftField.Meridiem)) StartInput.BorderThickness = highlight;
        if (fields.Contains(EventDraftField.EndTime) || fields.Contains(EventDraftField.Meridiem))
            EndInput.BorderThickness = highlight;
    }

    private void UpdateTimeControls()
    {
        bool allDay = AllDayInput.IsChecked == true;
        StartInput.IsEnabled = EndInput.IsEnabled = !allDay && !Registration.Frozen && !Registration.Cancelled;
        if (allDay) StartInput.Text = EndInput.Text = string.Empty;
        else if (!Registration.Frozen && string.IsNullOrWhiteSpace(StartInput.Text))
            StartInput.Text = "09:00";
    }

    private void Update()
    {
        TitleInput.IsReadOnly = DateInput.IsReadOnly = StartInput.IsReadOnly = EndInput.IsReadOnly =
            Registration.Frozen || Registration.Cancelled;
        AllDayInput.IsEnabled = !Registration.Frozen && !Registration.Cancelled;
        save.IsEnabled = !Registration.Busy && !Registration.Saved && !Registration.Cancelled;
        save.Content = Registration.Frozen && !Registration.Saved ? "같은 내용으로 재시도" : "확인하고 등록";
        notice.Text = Registration.Notice;
        UpdateTimeControls();
    }

    internal async Task SaveAsync()
    {
        var pending = Registration.SaveAsync(TitleInput.Text, DateInput.Text,
            StartInput.Text, EndInput.Text, AllDayInput.IsChecked == true);
        Update();
        await pending;
        Update();
    }
}
