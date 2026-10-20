using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Features.Todos;
using DesktopAgent.Features.Campus;

namespace DesktopAgent.Features;

// A compact checklist: editing, checking and deleting all happen in this window.
internal sealed class PersonalOrganizerWindow : DesktopAgent.Appearance.ProductWindow
{
    private static PersonalOrganizerWindow? current;
    internal static event Action? Saved;
    internal static Action<Window, string> ReportError = (owner, message) => DesktopAgent.Appearance.ProductDialog.Show(owner, message);
    internal static Func<TodoStore> CreateStore = () => new TodoStore(((App)Application.Current).WorkItems, LocalStore.LegacyTodoPath);
    internal static Func<Window, bool> ConfirmReload = owner => DesktopAgent.Appearance.ProductDialog.Show(owner,
        "저장하지 못한 편집을 버리고 최신 목록을 읽을까요? 필요한 내용을 먼저 복사해 두세요.", "새로 읽기", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    private readonly TodoStore store = CreateStore();
    private readonly List<TodoItem> tasks = new();
    private TodoSnapshot? baseline;
    private readonly SemaphoreSlim saveGate = new(1, 1);
    internal Task Ready { get; private set; } = Task.CompletedTask;
    private int editVersion;
    private bool allowClose;
    private bool closing;
    private bool reportingError;
    private readonly HashSet<TodoItem> scheduleDrafts = new();
    private string view = "목록";
    private readonly TextBlock saveStatus = new() { Text = "불러오는 중", FontSize = 12, Margin = new Thickness(12, 2, 4, 2) };
    private readonly StackPanel rows = new();
    private readonly TextBlock count = new();
    private readonly Button pin;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool rendering;
    private bool dirty;

    private PersonalOrganizerWindow()
    {
        Headerless = true;
        Title = "오리의 할 일";
        Width = 480;
        Height = 600;
        MinWidth = 340;
        MinHeight = 300;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink;

        var layout = new DockPanel { Margin = new Thickness(22,18,22,16) };
        Content = layout;
        var header = new DockPanel { Margin = new Thickness(0,0,0,22) };
        DockPanel.SetDock(header,Dock.Top); layout.Children.Add(header);
        var close = HeaderButton("×", "닫기", Close);
        DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);
        pin = HeaderButton("◇", "항상 위에 표시", TogglePin);
        DockPanel.SetDock(pin,Dock.Right);header.Children.Add(pin);
        var title = new TextBlock {Text="할 일",FontSize=21,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        title.MouseLeftButtonDown+=(_,_)=>DragMove();header.Children.Add(title);
        var tabs = new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,16)};
        DockPanel.SetDock(tabs,Dock.Top);layout.Children.Add(tabs);
        foreach (var name in new[] { "목록", "보관함", "휴지통" }) {
            var tab = new Button { Content = name, Padding = new Thickness(12,7,12,7), Margin = new Thickness(0,0,5,0) };
            tab.Click += (_, _) => { if (view == name || !ConfirmScheduleDiscard()) return; view = name; Render(); }; tabs.Children.Add(tab);
        }
        var reload = new Button { Content = "새로 읽기",Padding=new Thickness(8,7,8,7) };
        reload.Click += async (_, _) => { if ((!dirty && scheduleDrafts.Count == 0) || ConfirmReload(this)) await ReloadAsync(true); };
        tabs.Children.Add(reload);
        saveStatus.Margin=new Thickness(0,10,0,0);saveStatus.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(saveStatus,Dock.Bottom);layout.Children.Add(saveStatus);
        count.FontSize=12;count.Margin=new Thickness(0,0,0,12);
        DockPanel.SetDock(count,Dock.Top);layout.Children.Add(count);
        layout.Children.Add(new ScrollViewer { Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new Thickness(0,0,3,8) });

        saveTimer.Tick += async (_, _) => { saveTimer.Stop(); await PersistAsync(); };
        Closing += OnClosing;
        Closed += (_, _) => { saveTimer.Stop(); if (current == this) current = null; };
        Deactivated += async (_, _) => { if (dirty && !reportingError) { saveTimer.Stop(); await PersistAsync(); } };
        Activated += async (_, _) => { if (baseline is not null && !dirty) await ReloadAsync(); };
        Render();
        Ready = ReloadAsync();
    }

    public static void OpenTodos()
    {
        try
        {
            if (current is null) { current = new PersonalOrganizerWindow(); current.Show(); }
            else { if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal; current.Show(); current.Activate(); }
        }
        catch (Exception ex) { DesktopAgent.Appearance.ProductDialog.Show("할 일 목록을 열지 못했습니다: " + ex.Message); }
    }

    private void Render()
    {
        rendering = true;
        rows.Children.Clear();
        foreach (var item in tasks.Where(x => view == "휴지통" ? x.Deleted : view == "보관함" ? x.Archived && !x.Deleted : !x.Deleted && !x.Archived)) AddRow(item);
        if (view == "목록" && baseline is not null) AddRow(null);
        UpdateCount();
        rendering = false;
    }

    private void AddRow(TodoItem? existing)
    {
        var item = existing;
        var holder = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
        rows.Children.Add(holder);
        var line = new Grid { MinHeight = 42 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(51) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(29) });
        holder.Children.Add(line);
        var check = new Button { Width = 27, Height = 27, MinWidth=0, MinHeight=0, Padding=new Thickness(0), HorizontalContentAlignment=HorizontalAlignment.Center, BorderThickness = new Thickness(3), BorderBrush = Ink,
            Background = Appearance.AppTheme.Brush("field"), FontSize = 20, FontWeight = FontWeights.Bold,
            Foreground = Green, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        Grid.SetColumn(check, 0);
        line.Children.Add(check);
        var entry = new Grid { Margin = new Thickness(0, 2, 2, 2) };
        Grid.SetColumn(entry, 1);
        line.Children.Add(entry);
        var hint = new TextBlock { Text = "새 할 일 바로 입력...", Foreground = Muted,
            FontSize = 14, Margin = new Thickness(4, 5, 0, 0), IsHitTestVisible = false };
        entry.Children.Add(hint);
        var text = new TextBox { Text = item?.Title ?? "", MaxLength = 2000, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 32, MaxHeight = 110,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            FontFamily = DesktopAgent.Appearance.AppTheme.Font, FontSize = 15, Foreground = Ink,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(3, 2, 3, 2) };
        entry.Children.Add(text);
        var date = new Button { Width = 47, Height = 27, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Foreground = BlueDark, FontSize = 12,
            FontFamily = DesktopAgent.Appearance.AppTheme.Font, ToolTip = "기한 설정" };
        Grid.SetColumn(date, 2);
        line.Children.Add(date);
        var remove = new Button { Content = "×", Width = 25, Height = 27, FontSize = 19,
            Foreground = Ink, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = "할 일 삭제" };
        Grid.SetColumn(remove, 3);
        line.Children.Add(remove);
        var dateEditor = new StackPanel { Visibility = Visibility.Collapsed,
            Margin = new Thickness(35, 0, 0, 5) };
        holder.Children.Add(dateEditor);
        var zone = item is null ? TimeZoneInfo.Local : TodoSchedule.Zone(item);
        var localDue = item?.DueAt is DateTimeOffset instant ? TimeZoneInfo.ConvertTime(instant, zone).DateTime : item?.DueDate;
        var dateLine = new StackPanel { Orientation = Orientation.Horizontal };
        dateEditor.Children.Add(dateLine);
        var picker = new Appearance.ThemedDatePicker { Width = 135, SelectedDate = localDue?.Date };
        dateLine.Children.Add(picker);
        var clearDate = new Button { Content = "기한 지우기", Margin = new Thickness(5, 0, 0, 0) };
        dateLine.Children.Add(clearDate);
        var timed = new CheckBox { Content = "시간 지정", IsChecked = item?.DueAt is not null, Margin = new Thickness(0, 5, 0, 3) };
        dateEditor.Children.Add(timed);
        var time = new TextBox { Text = item?.DueAt is not null ? localDue!.Value.ToString("HH:mm") : "09:00", Width = 65, HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "24시간제 HH:mm", MaxLength = 5, IsEnabled = timed.IsChecked == true };
        dateEditor.Children.Add(time);
        var zoneLabel = new TextBlock { Text = zone.DisplayName, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
        dateEditor.Children.Add(zoneLabel);
        var remind = new CheckBox { Content = "알림 켜기 (오늘 안내에도 포함)", IsChecked = item?.ReminderEnabled == true, IsEnabled = timed.IsChecked == true };
        dateEditor.Children.Add(remind);
        var lead = new ComboBox { Width = 110, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4),
            ItemsSource = new[] { "10분 전", "기한 시각" }, SelectedIndex = item?.DueAt is not null && item.RemindAt == item.DueAt ? 1 : 0 };
        dateEditor.Children.Add(lead);
        var scheduleStatus = new TextBlock { Text = "시간·알림 변경 후 적용을 눌러주세요.", FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = "시간·알림 적용", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 3, 6, 3) };
        dateEditor.Children.Add(apply); dateEditor.Children.Add(scheduleStatus);
        void ToggleTime() {
            time.IsEnabled = timed.IsChecked == true; remind.IsEnabled = time.IsEnabled;
            if (!time.IsEnabled) remind.IsChecked = false;
        }
        void MarkSchedule() {
            if (item is null || rendering) return;
            scheduleDrafts.Add(item);
            scheduleStatus.Text = "적용 전 · 시간·알림 적용을 눌러주세요.";
        }
        timed.Checked += (_, _) => { ToggleTime(); MarkSchedule(); };
        timed.Unchecked += (_, _) => { ToggleTime(); MarkSchedule(); };
        time.TextChanged += (_, _) => MarkSchedule();
        remind.Checked += (_, _) => MarkSchedule(); remind.Unchecked += (_, _) => MarkSchedule();
        lead.SelectionChanged += (_, _) => MarkSchedule();
        var divider = new Border { Height = 2, Background = Rule, Margin = new Thickness(35, 4, 0, 0) };
        holder.Children.Add(divider);
        void AddActions() {
            if (item is null || holder.Children.Count > 3) return;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(35, 1, 0, 2) };
            var archive = new Button { Content = item.Deleted ? "목록으로 복원" : item.Archived ? "목록으로 이동" : "보관", Padding = new Thickness(6, 2, 6, 2) };
            archive.Click += (_, _) => {
                if (!ConfirmScheduleDiscard()) return;
                if (item.Deleted || item.Archived) { item.Deleted = false; item.Archived = false; }
                else item.Archived = true;
                ScheduleSave(); Render();
            };
            actions.Children.Add(archive); holder.Children.Add(actions);
            if (item.Body?.StartsWith("campus-announcement:v1\n", StringComparison.Ordinal) == true)
            {
                var source = new Button { Content = "원본 공지", Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(5, 0, 0, 0) };
                source.Click += async (_, _) => await AnnouncementWindow.OpenSourceForTodoAsync(item.Id);
                actions.Children.Add(source);
            }
        }

        void UpdateRow()
        {
            var complete = item?.Completed == true;
            var tick=Appearance.ProductWindow.DrawIcon("M 2,9 L 7,14 L 17,3");tick.Stroke=Appearance.AppTheme.Brush("accent-text");
            check.Content = complete ? tick : null;
            check.Background=Appearance.AppTheme.Brush(complete?"selected":"field");
            check.BorderBrush=Appearance.AppTheme.Brush(complete?"accent":"control-edge");
            System.Windows.Automation.AutomationProperties.SetName(check,(complete?"완료 해제: ":"완료로 표시: ")+(item?.Title??"새 할 일"));
            check.IsEnabled = item is not null;
            remove.Visibility = item is null || item.Deleted ? Visibility.Hidden : Visibility.Visible;
            remove.ToolTip = "휴지통으로 이동";
            AddActions();
            date.Visibility = item is null ? Visibility.Hidden : Visibility.Visible;
            date.Content = item?.DueAt is DateTimeOffset at ? TimeZoneInfo.ConvertTime(at, zone).ToString("MM/dd\nHH:mm") : item?.DueDate is DateTime due ? due.ToString("MM/dd") : "기한";
            date.Height = item?.DueAt is null ? 27 : 36;
            date.ToolTip = item?.DueAt is null ? "기한 설정" : $"{zone.DisplayName}\n알림 {(item.ReminderEnabled ? "켜짐" : "꺼짐")}";
            text.TextDecorations = complete ? TextDecorations.Strikethrough : null;
            text.Foreground = complete ? Muted : Ink;
            hint.Visibility = item is null && text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateRow();
        text.TextChanged += (_, _) =>
        {
            if (rendering) return;
            if (item is null)
            {
                if (string.IsNullOrWhiteSpace(text.Text)) return;
                item = new TodoItem { Title = text.Text };
                TodoTitleSchedule.ApplyIfUnchanged(item, string.Empty);
                tasks.Add(item);
                UpdateRow();
                AddRow(null);
            }
            else
            {
                string previousTitle = item.Title;
                item.Title = text.Text;
                TodoTitleSchedule.ApplyIfUnchanged(item, previousTitle);
                UpdateRow();
            }
            UpdateCount();
            ScheduleSave();
        };
        check.Click += (_, _) => { if (item is null) return; item.Completed = !item.Completed;
            UpdateRow(); UpdateCount(); ScheduleSave(); };
        remove.Click += (_, _) => { if (item is null || !ConfirmScheduleDiscard()) return; item.Deleted = true;
            ScheduleSave(); Render(); };
        date.Click += (_, _) => { if (item is not null) dateEditor.Visibility = dateEditor.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible; };
        apply.Click += (_, _) => {
            if (item is null) return;
            try {
                TodoSchedule.Apply(item, picker.SelectedDate, timed.IsChecked == true ? time.Text : null,
                    remind.IsChecked == true, lead.SelectedIndex == 1 ? 0 : 10, zone);
                scheduleDrafts.Remove(item);
                scheduleStatus.Text = "적용됨 · 아래 저장 상태를 확인하세요.";
                UpdateRow(); ScheduleSave();
            } catch (ArgumentException ex) { scheduleStatus.Text = ex.Message; }
        };
        picker.SelectedDateChanged += (_, _) => { if (item is null || rendering) return;
            if (timed.IsChecked == true || item.DueAt is not null) { MarkSchedule(); return; }
            item.DueDate = picker.SelectedDate; UpdateRow(); ScheduleSave(); };
        clearDate.Click += (_, _) => {
            if (item is null) return;
            TodoSchedule.Apply(item, null, null, false, 10, zone);
            timed.IsChecked = false; remind.IsChecked = false; picker.SelectedDate = null;
            scheduleDrafts.Remove(item);
            scheduleStatus.Text = "기한·알림 해제됨"; UpdateRow(); ScheduleSave();
        };
    }

    private void UpdateCount()
    {
        var left = tasks.Count(x => !x.Deleted && !x.Archived && !x.Completed && !string.IsNullOrWhiteSpace(x.Title));
        count.Text = $"남은 할 일  {left}개   ·   {view}";
    }

    private void ScheduleSave()
    {
        editVersion++;
        dirty = true;
        saveStatus.Text = "저장 대기 중";
        saveTimer.Stop();
        saveTimer.Start();
    }

    internal async Task<bool> PersistAsync()
    {
        await saveGate.WaitAsync();
        try {
            if (!dirty) return true;
            if (baseline is null) return false;
            var version = editVersion;
            var copy = JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(tasks))!;
            saveStatus.Text = "저장 중";
            baseline = await store.SaveAsync(baseline, copy);
            Saved?.Invoke();
            dirty = editVersion != version;
            saveStatus.Text = dirty ? "저장 대기 중" : "저장됨";
            return true;
        }
        catch (Exception ex) { saveStatus.Text = "저장 실패 · 편집 유지"; ShowError("할 일을 저장하지 못했습니다. 편집 내용은 창에 남아 있습니다.\n" + ex.Message); return false; }
        finally { saveGate.Release(); }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!allowClose && !ConfirmScheduleDiscard()) { e.Cancel = true; return; }
        if (allowClose || (!dirty && saveGate.CurrentCount > 0)) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        saveTimer.Stop();
        rows.IsEnabled = false;
        if (await PersistAsync() && !dirty) { allowClose = true; Close(); }
        else { closing = false; rows.IsEnabled = true; }
    }

    internal async Task ReloadAsync(bool discard = false)
    {
        await saveGate.WaitAsync();
        if ((dirty || scheduleDrafts.Count > 0) && !discard) { saveGate.Release(); return; }
        var version = editVersion;
        try
        {
            var loaded = await store.LoadAsync();
            if (editVersion != version) return;
            if (!discard && scheduleDrafts.Count > 0) return;
            scheduleDrafts.Clear();
            baseline = loaded;
            tasks.Clear();
            tasks.AddRange(JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(loaded.Items))!);
            dirty = false;
            saveStatus.Text = "저장됨";
            Render();
        }
        catch (Exception ex) { saveStatus.Text = "불러오기 실패 · 새로 읽기로 재시도"; ShowError("할 일 목록을 다시 읽지 못했습니다.\n" + ex.Message); }
        finally { saveGate.Release(); }
    }

    private static readonly HashSet<Task<bool>> pendingTransfers = new();
    internal static Func<Window, bool> ConfirmUnappliedSchedule = owner => DesktopAgent.Appearance.ProductDialog.Show(owner,
        "아직 적용하지 않은 시간·알림 변경이 있습니다. 이 변경을 버리고 계속할까요?", "적용 전 변경", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
    private bool ConfirmScheduleDiscard()
    {
        if (scheduleDrafts.Count == 0) return true;
        if (!ConfirmUnappliedSchedule(this)) return false;
        scheduleDrafts.Clear();
        Render(); // A cancelled exit or failed save must not leave discarded draft values on screen.
        return true;
    }
    private void ShowError(string message)
    {
        reportingError = true;
        try { ReportError(this, message); }
        finally { reportingError = false; }
    }
    internal static Task<bool> AppendNoteAsync(string content, Guid id)
    {
        var transfer = AppendNoteCoreAsync(content, id);
        pendingTransfers.Add(transfer);
        return FinishTransferAsync(transfer);
    }
    internal static async Task SaveChatTodoAsync(DesktopAgent.Common.Events.LocalProvider provider, DesktopAgent.Common.Events.WorkItem item)
    {
        if (item.Type != DesktopAgent.Common.Events.WorkItemType.Todo) throw new ArgumentException("할 일만 저장할 수 있어요.");
        var window = current;
        if (window is not null)
        {
            if (window.scheduleDrafts.Count > 0) throw new System.IO.IOException("할 일 창의 적용 전 기한/알림 변경을 먼저 적용하거나 취소해 주세요.");
            window.saveTimer.Stop();
            if (window.dirty && !await window.PersistAsync()) throw new System.IO.IOException("열린 할 일 창의 편집을 저장하지 못했어요.");
        }
        bool enabled = window?.IsEnabled ?? true;
        if (window is not null) window.IsEnabled = false;
        try
        {
            await provider.CreateAsync(item);
            if (window is not null) await window.ReloadAsync();
            Saved?.Invoke();
        }
        finally { if (window is not null) window.IsEnabled = enabled; }
    }

    // Calendar changes use the same flush/reload boundary as imported Todos.
    internal static async Task<bool> ApplyCalendarChangeAsync(Func<Task<bool>> change)
    {
        var window = current;
        if (window is not null)
        {
            if (window.scheduleDrafts.Count > 0)
                throw new System.IO.IOException("할 일 창의 적용 전 기한/알림 변경을 먼저 적용하거나 취소해 주세요.");
            window.saveTimer.Stop();
            if (!await window.PersistAsync())
                throw new System.IO.IOException("열린 할 일 창의 편집을 저장하지 못했어요.");
        }
        bool enabled = window?.IsEnabled ?? true;
        if (window is not null) window.IsEnabled = false;
        try
        {
            bool changed = await change();
            if (changed)
            {
                if (window is not null) await window.ReloadAsync();
                Saved?.Invoke();
            }
            return changed;
        }
        finally { if (window is not null) window.IsEnabled = enabled; }
    }

    internal static Task<bool> MoveToTrashFromCalendarAsync(Guid id) => MoveToTrashCoreAsync(id);

    private static async Task<bool> MoveToTrashCoreAsync(Guid id)
    {
        var store = CreateStore();
        var snapshot = await store.LoadAsync();
        var edited = JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(snapshot.Items))!;
        var item = edited.SingleOrDefault(value => value.Id == id);
        if (item is null || item.Deleted) return false;
        item.Deleted = true;
        await store.SaveAsync(snapshot, edited);
        return true;
    }
    private static async Task<bool> FinishTransferAsync(Task<bool> transfer)
    {
        try { return await transfer; }
        finally { pendingTransfers.Remove(transfer); }
    }
    private static async Task<bool> AppendNoteCoreAsync(string content, Guid id)
    {
        // Flush the open editor before appending so delayed edits cannot overwrite the note.
        if (current is not null && current.dirty)
        {
            current.saveTimer.Stop();
            if (!await current.PersistAsync()) return false;
        }
        var store = CreateStore();
        var snapshot = await store.LoadAsync();
        var todos = JsonSerializer.Deserialize<List<TodoItem>>(JsonSerializer.Serialize(snapshot.Items))!;
        var existing = todos.SingleOrDefault(x => x.Id == id);
        if (existing is not null && existing.Title != content)
            throw new System.IO.IOException("이미 옮긴 메모와 내용이 다릅니다. 할 일 목록을 확인하세요.");
        if (existing is null) {
            todos.Add(new TodoItem { Id = id, Title = content });
            await store.SaveAsync(snapshot, todos);
        }
        if (current is not null) await current.ReloadAsync();
        return true;
    }

    internal static async Task<bool> FlushForShutdownAsync()
    {
        try { foreach (var transfer in pendingTransfers.ToArray()) if (!await transfer) return false; }
        catch { return false; } // The originating memo displays the error and remains open.
        var window = current;
        if (window is null) return true;
        if (!window.ConfirmScheduleDiscard()) return false;
        window.saveTimer.Stop();
        var wasEnabled = window.IsEnabled;
        window.IsEnabled = false;
        var saved = await window.PersistAsync();
        window.IsEnabled = wasEnabled;
        return saved && !window.dirty;
    }

    private void TogglePin()
    {
        Topmost = !Topmost;
        pin.Content = Topmost ? "◆" : "◇";
        pin.ToolTip = Topmost ? "항상 위 해제" : "항상 위에 표시";
    }

    private static bool IsInButton(DependencyObject? source, DependencyObject stop)
    {
        for (var node = source; node is not null && node != stop;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ButtonBase) return true;
        return false;
    }

    private static Button HeaderButton(string label, string tip, Action action)
    {
        var button = new Button { Content = label, Width = 31, Height = 29, FontSize = 20,
            FontFamily = DesktopAgent.Appearance.AppTheme.Font, FontWeight = FontWeights.Bold,
            Foreground = Ink, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = tip };
        button.Click += (_, _) => action();
        return button;
    }

    private static readonly Brush Ink = Appearance.AppTheme.Brush("ink");
    private static readonly Brush Blue = Appearance.AppTheme.Brush("hover");
    private static readonly Brush BlueDark = Appearance.AppTheme.Brush("accent-text");
    private static readonly Brush Paper = Appearance.AppTheme.Brush("field");
    private static readonly Brush ClipGray = Appearance.AppTheme.Brush("muted");
    private static readonly Brush Green = Appearance.AppTheme.Brush("accent");
    private static readonly Brush Muted = Appearance.AppTheme.Brush("muted");
    private static readonly Brush Rule = Appearance.AppTheme.Brush("rule");
}
