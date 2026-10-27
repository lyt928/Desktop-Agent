using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Threading.Tasks;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.StickyNotes;

// A note is session-only unless the user explicitly moves it to Todos.
internal sealed class StickyNoteWindow : DesktopAgent.Appearance.ProductWindow
{
    internal static Action<Window, string> ReportError = (owner, message) => DesktopAgent.Appearance.ProductDialog.Show(owner, message);
    private static readonly (string Name, string Hex)[] Colors =
    {
        ("레몬", "#FFF1A8"), ("민트", "#CFF1D2"), ("하늘", "#CFE9FB"),
        ("라벤더", "#E6D7FA"), ("분홍", "#F9D4E5")
    };
    private static int nextPosition;
    private readonly TextBox editor = new();
    private readonly Border paper = new();
    private readonly TextBlock lifetime = new();
    private readonly Button move = new();
    private readonly System.Collections.Generic.List<Button> chromeButtons = new();
    private readonly Button pin;
    private readonly Guid transferId = Guid.NewGuid();
    private bool transferring;

    private StickyNoteWindow()
    {
        Headerless = true;
        Title = "스티커 메모";
        Width = 300;
        Height = 290;
        MinWidth = 300;
        MinHeight = 190;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var work = SystemParameters.WorkArea;
        var offset = (nextPosition++ % 7) * 28;
        Left = Math.Min(work.Right - Width, work.Left + 80 + offset);
        Top = Math.Min(work.Bottom - Height, work.Top + 80 + offset);

        paper.Background = Appearance.AppTheme.Brush("hover");
        paper.BorderBrush = Appearance.AppTheme.Brush("edge");
        paper.BorderThickness = new Thickness(1);
        Content = paper;
        var layout = new DockPanel();
        paper.Child = layout;
        var grip = new Border { Height = 14, Background = Brushes.Transparent };
        DockPanel.SetDock(grip, Dock.Top);
        layout.Children.Add(grip);
        grip.PreviewMouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) DragMove(); };
        var bar = new DockPanel { Height = 38, LastChildFill = false, Margin = new Thickness(8, 4, 5, 0), Background = Brushes.Transparent };
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        bar.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || IsInButton(e.OriginalSource as DependencyObject, bar)) return;
            DragMove();
        };
        var newButton = IconButton("+", "새 메모 (Ctrl+N)", OpenNew);
        chromeButtons.Add(newButton);
        DockPanel.SetDock(newButton, Dock.Left);
        bar.Children.Add(newButton);
        var colors = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(colors, Dock.Left);
        bar.Children.Add(colors);
        foreach (var (name, hex) in Colors)
        {
            var swatch = new Button { Width = 17, Height = 17, Margin = new Thickness(3, 0, 1, 0),
                Background = ColorBrush(hex), BorderBrush = Appearance.AppTheme.Brush("edge"),
                BorderThickness = new Thickness(1), ToolTip = name + "색" };
            swatch.Tag="ThemeSwatch";
            swatch.Click += (_, _) => ApplyNoteColor(hex);
            colors.Children.Add(swatch);
        }
        var close = IconButton("×", "닫기 · 내용 버리기", Close);
        chromeButtons.Add(close);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        pin = IconButton("◇", "항상 위에 표시", TogglePin);
        chromeButtons.Add(pin);
        DockPanel.SetDock(pin, Dock.Right);
        bar.Children.Add(pin);
        var clear = IconButton("⌫", "내용 지우기", editor.Clear);
        chromeButtons.Add(clear);
        DockPanel.SetDock(clear, Dock.Right);
        bar.Children.Add(clear);

        var footer = new DockPanel { Height = 62, Margin = new Thickness(8, 0, 8, 6) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        lifetime.Text = "닫거나 앱을 종료하면 내용이 사라집니다.";
        lifetime.FontSize = 12;
        lifetime.Foreground = Appearance.AppTheme.Brush("muted");
        lifetime.Margin = new Thickness(0, 0, 0, 5);
        DockPanel.SetDock(lifetime, Dock.Top);
        footer.Children.Add(lifetime);
        move.Content = "✓  할 일로 옮기기";
        move.Padding = new Thickness(10, 3, 10, 3);
        move.HorizontalAlignment = HorizontalAlignment.Right;
        move.Background = Appearance.AppTheme.Brush("hover");
        move.BorderBrush = Appearance.AppTheme.Brush("edge");
        move.ToolTip = "Todo에 저장한 뒤 이 메모를 닫습니다.";
        move.Click += async (_, _) => await MoveToTodo();
        footer.Children.Add(move);

        editor.AcceptsReturn = true;
        editor.MaxLength = 2000;
        editor.TextWrapping = TextWrapping.Wrap;
        editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        editor.BorderThickness = new Thickness(0);
        editor.Padding = new Thickness(12, 8, 12, 12);
        editor.Background = Appearance.AppTheme.Brush("field");
        editor.Foreground = Appearance.AppTheme.Brush("ink");
        editor.FontSize = 16;
        SpellCheck.SetIsEnabled(editor, true);
        layout.Children.Add(editor);
        Loaded += (_, _) => editor.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.N) { OpenNew(); e.Handled = true; }
            if (e.Key == Key.W) { Close(); e.Handled = true; }
        };
    }

    public static void OpenNew() => new StickyNoteWindow().Show();
    private static readonly System.Collections.Generic.Dictionary<Guid, StickyNoteWindow> drafts = new();
    internal static StickyNoteWindow OpenDraft(Guid id, string text)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(text) || text.Length > 8000) throw new ArgumentException("임시 메모 내용을 확인하세요.");
        if (drafts.TryGetValue(id, out var existing)) { existing.Activate(); return existing; }
        var note = new StickyNoteWindow(); note.editor.Text = text; drafts.Add(id, note);
        note.Closed += (_, _) => drafts.Remove(id);
        note.Show(); return note;
    }

    private async Task MoveToTodo()
    {
        if (transferring) return;
        var content = editor.Text.Trim();
        if (content.Length == 0)
        {
            ReportError(this, "옮길 메모 내용을 입력하세요.");
            editor.Focus();
            return;
        }
        try
        {
            transferring = true; IsEnabled = false;
            if (await PersonalOrganizerWindow.AppendNoteAsync(content, transferId)) Close();
        }
        catch (Exception ex)
        {
            ReportError(this, "할 일로 옮기지 못했습니다. 메모는 그대로 남아 있습니다.\n" + ex.Message);
        }
        finally { transferring = false; IsEnabled = true; }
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

    private static SolidColorBrush ColorBrush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private void ApplyNoteColor(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var surface = new SolidColorBrush(color);
        var ink = ColorBrush("#302C37");
        paper.Background = surface;
        paper.BorderBrush = new SolidColorBrush(Color.FromRgb(
            (byte)(color.R * .75), (byte)(color.G * .75), (byte)(color.B * .75)));
        editor.Background = surface;
        editor.Foreground = ink;
        editor.CaretBrush = ink;
        lifetime.Foreground = ink;
        foreach (var button in chromeButtons) button.Foreground = ink;
        move.Foreground = ink;
        move.Background = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
        move.BorderBrush = paper.BorderBrush;
    }

    private static Button IconButton(string label, string hint, Action action)
    {
        var button = new Button { Content = label, Width = 27, Height = 27,
            FontSize = 18, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            ToolTip = hint, Margin = new Thickness(1, 0, 0, 0) };
        button.Click += (_, _) => action();
        return button;
    }
}
