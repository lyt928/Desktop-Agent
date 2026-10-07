using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features;

// A compact checklist: editing, checking and deleting all happen in this window.
internal sealed class PersonalOrganizerWindow : Window
{
    private static PersonalOrganizerWindow? current;
    internal static Action<Window, string> ReportError = (owner, message) => MessageBox.Show(owner, message);
    private readonly List<TodoItem> tasks = LocalStore.Load<TodoItem>("todos");
    private readonly StackPanel rows = new();
    private readonly TextBlock count = new();
    private readonly Button pin;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool rendering;
    private bool dirty;

    private PersonalOrganizerWindow()
    {
        Title = "오리의 할 일";
        Width = 420;
        Height = 520;
        MinWidth = 340;
        MinHeight = 300;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink;

        var frame = new Border { BorderThickness = new Thickness(4), BorderBrush = Ink, Background = Blue };
        Content = frame;
        var layout = new Grid();
        frame.Child = layout;
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });

        var clip = new Border { Width = 112, Height = 18, Background = Ink,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        clip.Child = new Border { Width = 92, Height = 10, Background = ClipGray,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetRow(clip, 0);
        layout.Children.Add(clip);

        var header = new DockPanel { Margin = new Thickness(9, 2, 8, 2), LastChildFill = true };
        Grid.SetRow(header, 1);
        layout.Children.Add(header);
        header.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) DragMove(); };
        var close = HeaderButton("×", "닫기", Close);
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        pin = HeaderButton("◇", "항상 위에 표시", TogglePin);
        DockPanel.SetDock(pin, Dock.Right);
        header.Children.Add(pin);
        var duck = DuckMark();
        DockPanel.SetDock(duck, Dock.Left);
        header.Children.Add(duck);
        header.Children.Add(new TextBlock { Text = "오리의 할 일", FontFamily = new FontFamily("Consolas"),
            FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center });

        var paper = new Border { Margin = new Thickness(9, 0, 9, 0), BorderThickness = new Thickness(3),
            BorderBrush = Ink, Background = Paper };
        Grid.SetRow(paper, 2);
        layout.Children.Add(paper);
        paper.Child = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(10, 12, 7, 10) };

        count.FontFamily = new FontFamily("Consolas");
        count.FontSize = 12;
        count.FontWeight = FontWeights.Bold;
        count.Foreground = Ink;
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(13, 0, 0, 0);
        Grid.SetRow(count, 3);
        layout.Children.Add(count);

        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Persist(); };
        Closing += OnClosing;
        Closed += (_, _) => { saveTimer.Stop(); if (current == this) current = null; };
        Deactivated += (_, _) => { if (dirty) { saveTimer.Stop(); Persist(); } };
        Activated += (_, _) => ReloadIfChanged();
        Render();
    }

    public static void OpenTodos()
    {
        try
        {
            if (current is null) { current = new PersonalOrganizerWindow(); current.Show(); }
            else { if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal; current.Show(); current.Activate(); }
        }
        catch (Exception ex) { MessageBox.Show("할 일 목록을 열지 못했습니다: " + ex.Message); }
    }

    private void Render()
    {
        rendering = true;
        rows.Children.Clear();
        foreach (var item in tasks.Where(x => !x.Deleted && !x.Archived)) AddRow(item);
        AddRow(null);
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
        var check = new Button { Width = 27, Height = 27, BorderThickness = new Thickness(3), BorderBrush = Ink,
            Background = Brushes.White, FontSize = 20, FontWeight = FontWeights.Bold,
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
            FontFamily = new FontFamily("Malgun Gothic"), FontSize = 15, Foreground = Ink,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(3, 2, 3, 2) };
        entry.Children.Add(text);
        var date = new Button { Width = 47, Height = 27, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Foreground = BlueDark, FontSize = 11,
            FontFamily = new FontFamily("Consolas"), ToolTip = "기한 설정" };
        Grid.SetColumn(date, 2);
        line.Children.Add(date);
        var remove = new Button { Content = "×", Width = 25, Height = 27, FontSize = 19,
            Foreground = Ink, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = "할 일 삭제" };
        Grid.SetColumn(remove, 3);
        line.Children.Add(remove);
        var dateEditor = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed,
            Margin = new Thickness(35, 0, 0, 5) };
        holder.Children.Add(dateEditor);
        var picker = new DatePicker { Width = 135, SelectedDate = item?.DueDate };
        dateEditor.Children.Add(picker);
        var clearDate = new Button { Content = "기한 지우기", Margin = new Thickness(5, 0, 0, 0) };
        dateEditor.Children.Add(clearDate);
        var divider = new Border { Height = 2, Background = Rule, Margin = new Thickness(35, 4, 0, 0) };
        holder.Children.Add(divider);

        void UpdateRow()
        {
            var complete = item?.Completed == true;
            check.Content = complete ? "✓" : "";
            check.IsEnabled = item is not null;
            remove.Visibility = item is null ? Visibility.Hidden : Visibility.Visible;
            date.Visibility = item is null ? Visibility.Hidden : Visibility.Visible;
            date.Content = item?.DueDate is DateTime due ? due.ToString("MM/dd") : "기한";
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
                tasks.Add(item);
                UpdateRow();
                AddRow(null);
            }
            else item.Title = text.Text;
            UpdateCount();
            ScheduleSave();
        };
        check.Click += (_, _) => { if (item is null) return; item.Completed = !item.Completed;
            UpdateRow(); UpdateCount(); ScheduleSave(); };
        remove.Click += (_, _) => { if (item is null) return; tasks.Remove(item);
            rows.Children.Remove(holder); UpdateCount(); ScheduleSave(); };
        date.Click += (_, _) => { if (item is not null) dateEditor.Visibility = dateEditor.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible; };
        picker.SelectedDateChanged += (_, _) => { if (item is null || rendering) return;
            item.DueDate = picker.SelectedDate; UpdateRow(); ScheduleSave(); };
        clearDate.Click += (_, _) => picker.SelectedDate = null;
    }

    private void UpdateCount()
    {
        var left = tasks.Count(x => !x.Deleted && !x.Archived && !x.Completed && !string.IsNullOrWhiteSpace(x.Title));
        count.Text = $"남은 할 일  {left}개   ·   바로 수정 가능";
    }

    private void ScheduleSave()
    {
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private bool Persist()
    {
        try { LocalStore.Save("todos", tasks); dirty = false; return true; }
        catch (Exception ex) { ReportError(this, "할 일을 저장하지 못했습니다. 편집 내용은 창에 남아 있습니다.\n" + ex.Message); return false; }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!dirty) return;
        saveTimer.Stop();
        if (!Persist()) e.Cancel = true;
    }

    private void ReloadIfChanged()
    {
        if (dirty) return;
        try
        {
            var current = LocalStore.Load<TodoItem>("todos");
            if (JsonSerializer.Serialize(current) == JsonSerializer.Serialize(tasks)) return;
            tasks.Clear();
            tasks.AddRange(current);
            Render();
        }
        catch (Exception ex) { ReportError(this, "할 일 목록을 다시 읽지 못했습니다.\n" + ex.Message); }
    }

    internal static bool AppendNote(string content)
    {
        // Flush the open editor before appending so delayed edits cannot overwrite the note.
        if (current is not null && current.dirty)
        {
            current.saveTimer.Stop();
            if (!current.Persist()) return false;
        }
        var todos = LocalStore.Load<TodoItem>("todos");
        todos.Add(new TodoItem { Title = content });
        LocalStore.Save("todos", todos);
        current?.ReloadIfChanged();
        return true;
    }

    private void TogglePin()
    {
        Topmost = !Topmost;
        pin.Content = Topmost ? "◆" : "◇";
        pin.ToolTip = Topmost ? "항상 위 해제" : "항상 위에 표시";
    }

    private static Button HeaderButton(string label, string tip, Action action)
    {
        var button = new Button { Content = label, Width = 31, Height = 29, FontSize = 20,
            FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold,
            Foreground = Ink, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = tip };
        button.Click += (_, _) => action();
        return button;
    }

    private static Canvas DuckMark()
    {
        var canvas = new Canvas { Width = 37, Height = 29, Margin = new Thickness(0, 0, 5, 0) };
        void Pixel(double x, double y, double width, double height, Brush color)
        {
            var square = new System.Windows.Shapes.Rectangle { Width = width, Height = height, Fill = color };
            Canvas.SetLeft(square, x);
            Canvas.SetTop(square, y);
            canvas.Children.Add(square);
        }
        Pixel(4, 13, 25, 13, Ink);
        Pixel(8, 17, 17, 5, DuckYellow);
        Pixel(8, 4, 17, 17, Ink);
        Pixel(12, 8, 9, 9, DuckYellow);
        Pixel(25, 12, 9, 5, Beak);
        Pixel(19, 9, 3, 3, Ink);
        Pixel(10, 25, 8, 3, Beak);
        return canvas;
    }

    private static readonly Brush Ink = Brush("#171A22");
    private static readonly Brush Blue = Brush("#6999BA");
    private static readonly Brush BlueDark = Brush("#466F9C");
    private static readonly Brush Paper = Brush("#F4F5FA");
    private static readonly Brush ClipGray = Brush("#A4AABC");
    private static readonly Brush Green = Brush("#4D9B45");
    private static readonly Brush Muted = Brush("#838B9A");
    private static readonly Brush Rule = Brush("#9DB0CE");
    private static readonly Brush DuckYellow = Brush("#FFE785");
    private static readonly Brush Beak = Brush("#F6A84A");
    private static Brush Brush(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}
