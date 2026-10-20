using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Calendar;

internal sealed class CalendarEventEditorWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly WorkItem? existing;
    private readonly TextBox titleInput = new() { Name = "EventTitleInput", MaxLength = 240 };
    private readonly TextBox locationInput = new() { Name = "EventLocationInput", MaxLength = 500 };
    private readonly DatePicker startDateInput = new DesktopAgent.Appearance.ThemedDatePicker() { Name = "EventStartDateInput" };
    private readonly TextBox startTimeInput = new() { Name = "EventStartTimeInput", Text = "09:00", Width = 100 };
    private readonly DatePicker endDateInput = new DesktopAgent.Appearance.ThemedDatePicker() { Name = "EventEndDateInput" };
    private readonly TextBox endTimeInput = new() { Name = "EventEndTimeInput", Text = "10:00", Width = 100 };
    private readonly TextBlock endLabel = new() { Text = "종료" };
    private readonly CheckBox allDayInput = new() { Name = "EventAllDayInput", Content = "종일 일정" };
    private readonly CheckBox noEndInput = new() { Name = "EventNoEndInput", Content = "종료 시각 없음" };
    private readonly TextBlock validationText = new()
    {
        Name = "EventValidation",
        Foreground = DesktopAgent.Appearance.AppTheme.Brush("danger"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0)
    };

    public WorkItem? Result { get; private set; }

    public CalendarEventEditorWindow(WorkItem? item, DateOnly? initialDate = null)
    {
        LocalMotion=true;
        existing = item;
        NameScope.SetNameScope(this, new NameScope());
        Title = item is null ? "일정 추가" : "일정 편집";
        Width = 600;
        SizeToContent = SizeToContent.Height;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = DesktopAgent.Appearance.ThemeControls.Surface;
        Foreground = DesktopAgent.Appearance.ThemeControls.Foreground;
        FontFamily = DesktopAgent.Appearance.AppTheme.Font;

        var root = new DockPanel { Margin = new Thickness(22) };
        Content = root;
        var heading = new TextBlock
        {
            Text = item is null ? "새 일정" : "일정 편집",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 16)
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var saveButton = DesktopAgent.Appearance.ThemeControls.Button("저장", 120, 42, selected: true);
        saveButton.FontFamily = FontFamily;
        saveButton.Margin = new Thickness(0, 0, 8, 0);
        saveButton.Click += (_, _) => Save();
        actions.Children.Add(saveButton);
        var cancelButton = DesktopAgent.Appearance.ThemeControls.Button("취소", 100, 42);
        cancelButton.FontFamily = FontFamily;
        cancelButton.Click += (_, _) => Close();
        actions.Children.Add(cancelButton);

        var fields = new StackPanel();
        root.Children.Add(fields);
        AddRow(fields, "제목", titleInput);
        AddRow(fields, "장소", locationInput);
        AddRow(fields, "일정 종류", allDayInput);
        AddRow(fields, "시작", MakeDateTimePanel(startDateInput, startTimeInput));
        AddRow(fields, "종료", MakeDateTimePanel(endDateInput, endTimeInput), endLabel);
        AddRow(fields, "시간 옵션", noEndInput);
        fields.Children.Add(new TextBlock
        {
            Text = "시각은 현재 Windows 시간대로 저장됩니다. 시간은 24시간 형식으로 입력해 주세요 (예: 15:30).",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(124, 0, 0, 2)
        });
        fields.Children.Add(validationText);

        if (item is null)
        {
            var currentTime = DateTime.Now;
            var roundedTime = currentTime.AddMinutes(30 - currentTime.Minute % 30);
            DateTime start = initialDate?.ToDateTime(TimeOnly.FromDateTime(roundedTime)) ?? roundedTime;
            DateTime end = start.AddHours(1);
            startDateInput.SelectedDate = start.Date;
            startTimeInput.Text = start.ToString("HH:mm", CultureInfo.InvariantCulture);
            endDateInput.SelectedDate = end.Date;
            endTimeInput.Text = end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else
        {
            titleInput.Text = item.Title;
            locationInput.Text = item.Location ?? string.Empty;
            allDayInput.IsChecked = item.AllDay;
            noEndInput.IsChecked = !item.AllDay && item.EndAt is null;

            if (item.AllDay && item.StartDate is not null && item.EndDateExclusive is not null)
            {
                startDateInput.SelectedDate = item.StartDate.Value.ToDateTime(TimeOnly.MinValue);
                endDateInput.SelectedDate = item.EndDateExclusive.Value.AddDays(-1).ToDateTime(TimeOnly.MinValue);
            }
            else if (item.StartAt is not null)
            {
                DateTime localStart = TimeZoneInfo.ConvertTime(item.StartAt.Value, TimeZoneInfo.Local).DateTime;
                startDateInput.SelectedDate = localStart.Date;
                startTimeInput.Text = localStart.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (item.EndAt is not null)
                {
                    DateTime localEnd = TimeZoneInfo.ConvertTime(item.EndAt.Value, TimeZoneInfo.Local).DateTime;
                    endDateInput.SelectedDate = localEnd.Date;
                    endTimeInput.Text = localEnd.ToString("HH:mm", CultureInfo.InvariantCulture);
                }
            }
        }

        allDayInput.Checked += (_, _) => UpdateTimeControls();
        allDayInput.Unchecked += (_, _) => UpdateTimeControls();
        noEndInput.Checked += (_, _) => UpdateTimeControls();
        noEndInput.Unchecked += (_, _) => UpdateTimeControls();
        UpdateTimeControls();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Escape)
            {
                args.Handled = true;
                Close();
            }
        };
        Loaded += (_, _) => titleInput.Focus();
        RegisterName(titleInput.Name, titleInput);
        RegisterName(locationInput.Name, locationInput);
        RegisterName(startDateInput.Name, startDateInput);
        RegisterName(startTimeInput.Name, startTimeInput);
        RegisterName(endDateInput.Name, endDateInput);
        RegisterName(endTimeInput.Name, endTimeInput);
        RegisterName(allDayInput.Name, allDayInput);
        RegisterName(noEndInput.Name, noEndInput);
        RegisterName(validationText.Name, validationText);
    }

    private static FrameworkElement MakeDateTimePanel(DatePicker date, TextBox time)
    {
        date.Width = 190;
        date.Margin = new Thickness(0, 0, 8, 0);
        time.VerticalContentAlignment = VerticalAlignment.Center;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(date);
        panel.Children.Add(time);
        return panel;
    }

    private void AddRow(Panel panel, string label, FrameworkElement editor, TextBlock? labelBlock = null)
    {
        labelBlock ??= new TextBlock { Text = label };
        labelBlock.Width = 112;
        labelBlock.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(labelBlock, Dock.Left);
        row.Children.Add(labelBlock);
        row.Children.Add(editor);
        panel.Children.Add(row);

        if (editor is TextBox textBox)
        {
            textBox.Height = 34;
            textBox.Padding = new Thickness(8, 4, 8, 4);
            textBox.VerticalContentAlignment = VerticalAlignment.Center;
        }
    }

    private void UpdateTimeControls()
    {
        bool allDay = allDayInput.IsChecked == true;
        bool noEnd = noEndInput.IsChecked == true;
        startTimeInput.IsEnabled = !allDay;
        endTimeInput.IsEnabled = !allDay && !noEnd;
        endDateInput.IsEnabled = !noEnd || allDay;
        noEndInput.IsEnabled = !allDay;
        endLabel.Text = allDay ? "마지막 날" : "종료";
    }

    private void Save()
    {
        validationText.Text = string.Empty;
        string title = titleInput.Text.Trim();
        if (title.Length == 0)
        {
            validationText.Text = "일정 제목을 입력해 주세요.";
            titleInput.Focus();
            return;
        }

        if (startDateInput.SelectedDate is null)
        {
            validationText.Text = "시작 날짜를 선택해 주세요.";
            return;
        }

        bool allDay = allDayInput.IsChecked == true;
        DateOnly startDate = DateOnly.FromDateTime(startDateInput.SelectedDate.Value);
        DateTimeOffset? startAt = null;
        DateTimeOffset? endAt = null;
        DateOnly? storedStartDate = null;
        DateOnly? endDateExclusive = null;

        if (allDay)
        {
            if (endDateInput.SelectedDate is null)
            {
                validationText.Text = "마지막 날짜를 선택해 주세요.";
                return;
            }

            DateOnly lastDate = DateOnly.FromDateTime(endDateInput.SelectedDate.Value);
            if (lastDate < startDate || lastDate == DateOnly.MaxValue)
            {
                validationText.Text = "마지막 날짜는 시작 날짜와 같거나 그 이후여야 합니다.";
                return;
            }

            storedStartDate = startDate;
            endDateExclusive = lastDate.AddDays(1);
        }
        else
        {
            if (!TryGetLocalInstant(startDateInput.SelectedDate.Value, startTimeInput.Text, "시작", out startAt))
                return;

            if (noEndInput.IsChecked != true)
            {
                if (endDateInput.SelectedDate is null)
                {
                    validationText.Text = "종료 날짜를 선택하거나 ‘종료 시각 없음’을 선택해 주세요.";
                    return;
                }

                if (!TryGetLocalInstant(endDateInput.SelectedDate.Value, endTimeInput.Text, "종료", out endAt))
                    return;
                if (endAt <= startAt)
                {
                    validationText.Text = "종료 시각은 시작 시각보다 뒤여야 합니다.";
                    return;
                }
            }
        }

        WorkItem item = existing is null
            ? new WorkItem { Type = WorkItemType.Event, Title = title, Source = WorkItemSource.Manual,
                Status = WorkItemStatus.Confirmed }
            : existing with { Title = title };
        Result = item with
        {
            Title = title,
            Location = locationInput.Text,
            AllDay = allDay,
            StartDate = storedStartDate,
            EndDateExclusive = endDateExclusive,
            StartAt = startAt,
            EndAt = endAt,
            TimeZoneId = TimeZoneInfo.Local.Id,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        DialogResult = true;
    }

    private bool TryGetLocalInstant(DateTime selectedDate, string timeText, string fieldName,
        out DateTimeOffset? value)
    {
        value = null;
        if (!TimeOnly.TryParseExact(timeText.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out TimeOnly time))
        {
            validationText.Text = $"{fieldName} 시각을 24시간 형식으로 입력해 주세요 (예: 15:30).";
            return false;
        }

        DateTime localTime = DateTime.SpecifyKind(selectedDate.Date.Add(time.ToTimeSpan()), DateTimeKind.Unspecified);
        TimeZoneInfo zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(localTime))
        {
            validationText.Text = $"{fieldName} 시각이 시간대 변경으로 존재하지 않습니다. 다른 시각을 선택해 주세요.";
            return false;
        }

        if (zone.IsAmbiguousTime(localTime))
        {
            validationText.Text = $"{fieldName} 시각이 두 번 나타나는 시간대입니다. 다른 시각을 선택해 주세요.";
            return false;
        }

        value = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localTime, zone));
        return true;
    }
}
