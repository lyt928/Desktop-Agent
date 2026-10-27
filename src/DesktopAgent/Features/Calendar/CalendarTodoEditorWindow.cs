using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Features.Calendar;

internal sealed class CalendarTodoEditorWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly WorkItem existing;
    private readonly TextBox title = new() { MaxLength = 240 };
    private readonly TextBox location = new() { MaxLength = 500 };
    private readonly DatePicker startDate = new DesktopAgent.Appearance.ThemedDatePicker();
    private readonly TextBox startTime = new() { MaxLength = 5, Width = 82 };
    private readonly DatePicker dueDate = new DesktopAgent.Appearance.ThemedDatePicker();
    private readonly TextBox dueTime = new() { MaxLength = 5, Width = 82 };
    private readonly TextBox notes = new() { MaxLength = 8000, Height = 96, AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap,
        Foreground = DesktopAgent.Appearance.AppTheme.Brush("danger") };

    internal WorkItem? Result { get; private set; }

    internal CalendarTodoEditorWindow(WorkItem item)
    {
        if (item.Type != WorkItemType.Todo) throw new ArgumentException("할 일만 편집할 수 있어요.");
        existing = item;
        Title = "할 일 편집";
        Width = 590;
        MinWidth = 450;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        var root = new StackPanel { Margin = new Thickness(22) };
        Content = root;
        root.Children.Add(new TextBlock { Text = "할 일 편집", FontSize = 20,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        AddField(root, "제목", title);
        AddField(root, "장소 · 선택", location);
        AddField(root, "시작일 · 선택", DateTimeRow(startDate, startTime));
        AddField(root, "마감일", DateTimeRow(dueDate, dueTime));
        root.Children.Add(new TextBlock { Text = "시각은 선택 사항입니다. 24시간제로 입력해 주세요 (예: 17:00).",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        AddField(root, "내용", notes);
        if (Features.Campus.AnnouncementImport.ReadSource(item) is not null)
            root.Children.Add(new TextBlock { Text = "붙여넣은 공지 원문은 그대로 보존됩니다.", Margin = new Thickness(0, 2, 0, 8) });
        root.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        root.Children.Add(actions);
        var save = DesktopAgent.Appearance.ThemeControls.Button("저장", 100, 38, selected: true);
        save.Click += (_, _) => Save();
        actions.Children.Add(save);
        var cancel = DesktopAgent.Appearance.ThemeControls.Button("취소", 100, 38);
        cancel.Margin = new Thickness(8, 0, 0, 0);
        cancel.Click += (_, _) => Close();
        actions.Children.Add(cancel);

        title.Text = item.Title;
        location.Text = item.Location ?? "";
        notes.Text = CalendarTodoBridge.Notes(item) ?? "";
        if (CalendarTodoBridge.StartDate(item) is DateOnly first)
            startDate.SelectedDate = first.ToDateTime(TimeOnly.MinValue);
        startTime.Text = CalendarTodoBridge.StartTime(item) ?? "";
        var due = item.DueAt is DateTimeOffset at ? TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local) : (DateTimeOffset?)null;
        dueDate.SelectedDate = item.DueDate?.ToDateTime(TimeOnly.MinValue) ?? due?.Date;
        dueTime.Text = due?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        Loaded += (_, _) => title.Focus();
    }

    private static StackPanel DateTimeRow(DatePicker date, TextBox time)
    {
        date.Width = 185;
        date.Margin = new Thickness(0, 0, 8, 0);
        time.VerticalContentAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(date);
        row.Children.Add(time);
        return row;
    }

    private static void AddField(Panel panel, string caption, UIElement input)
    {
        panel.Children.Add(new TextBlock { Text = caption, Margin = new Thickness(0, 8, 0, 4) });
        panel.Children.Add(input);
    }

    private void Save()
    {
        error.Text = "";
        if (string.IsNullOrWhiteSpace(title.Text)) { error.Text = "제목을 입력해 주세요."; return; }
        if (dueDate.SelectedDate is not DateTime dueDay) { error.Text = "마감일을 선택해 주세요."; return; }
        if (startDate.SelectedDate is null && !string.IsNullOrWhiteSpace(startTime.Text))
        { error.Text = "시작 시각을 쓰려면 시작일도 선택해 주세요."; return; }
        DateOnly due = DateOnly.FromDateTime(dueDay);
        DateOnly? start = startDate.SelectedDate is DateTime startDay ? DateOnly.FromDateTime(startDay) : null;
        if (!string.IsNullOrWhiteSpace(existing.RecurrenceRule) && start is null)
        { error.Text = "반복 항목의 시작일을 선택해 주세요."; return; }
        if (start > due) { error.Text = "시작일은 마감일보다 늦을 수 없어요."; return; }
        if (!TryClock(startTime.Text, "시작", out var firstClock) || !TryClock(dueTime.Text, "마감", out var dueClock)) return;
        if (start == due && firstClock is not null && dueClock is not null && firstClock > dueClock)
        { error.Text = "시작 시각은 마감 시각보다 늦을 수 없어요."; return; }
        DateTimeOffset? dueAt = dueClock is TimeOnly clock ? ToInstant(due, clock, "마감") : null;
        if (dueClock is not null && dueAt is null) return;
        DateTimeOffset? recurrenceStart = existing.StartAt;
        if (!string.IsNullOrWhiteSpace(existing.RecurrenceRule) && start is DateOnly recurrenceDay)
        {
            recurrenceStart = ToInstant(recurrenceDay, firstClock ?? TimeOnly.MinValue, "시작");
            if (recurrenceStart is null) return;
        }
        TimeSpan? lead = existing.DueAt is DateTimeOffset oldDue && existing.RemindAt is DateTimeOffset oldReminder
            ? oldDue - oldReminder : null;
        Result = existing with
        {
            Title = title.Text.Trim(),
            Location = location.Text.Trim(),
            Body = CalendarTodoBridge.UpdateNotesAndStart(existing, start,
                firstClock?.ToString("HH:mm", CultureInfo.InvariantCulture), notes.Text.Trim()),
            DueDate = dueAt is null ? due : null,
            DueAt = dueAt,
            StartAt = recurrenceStart,
            RemindAt = dueAt is not null && lead is not null ? dueAt.Value - lead.Value : null,
            TimeZoneId = dueAt is null ? null : TimeZoneInfo.Local.Id,
            Status = existing.Status == WorkItemStatus.Confirmed && dueAt is null ? WorkItemStatus.Pending : existing.Status,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        DialogResult = true;
    }

    private bool TryClock(string text, string field, out TimeOnly? clock)
    {
        clock = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!TimeOnly.TryParseExact(text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed))
        { error.Text = $"{field} 시각을 24시간제로 입력해 주세요 (예: 17:00)."; return false; }
        clock = parsed;
        return true;
    }

    private DateTimeOffset? ToInstant(DateOnly date, TimeOnly time, string field)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
        { error.Text = $"{field} 시각이 시간대 변경으로 모호하거나 존재하지 않아요. 다른 시각을 선택해 주세요."; return null; }
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }
}
