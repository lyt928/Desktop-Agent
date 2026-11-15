using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using DesktopAgent.Appearance;
using DesktopAgent.Features.Todos;

namespace DesktopAgent.Features.StickyNotes;

// A note is session-only unless the user explicitly moves it to Todos (docs/features/menu-redesign.md 7-3c).
// The paper keeps its five colours and #302C37 text in every theme; the window frame gives the B2 border and radius.
internal sealed class StickyNoteWindow : ProductWindow
{
    private static readonly (string Name, string Hex)[] Colors =
    {
        ("레몬", "#FFF1A8"), ("민트", "#CFF1D2"), ("하늘", "#CFE9FB"),
        ("라벤더", "#E6D7FA"), ("분홍", "#F9D4E5")
    };
    private static readonly Brush Ink = Frozen(Color.FromRgb(0x30, 0x2C, 0x37));
    private static readonly Brush InkSoft = Frozen(Color.FromArgb(158, 0x30, 0x2C, 0x37));   // 62%
    private static readonly Brush InkLine = Frozen(Color.FromArgb(64, 0x30, 0x2C, 0x37));    // 25%
    private static readonly Brush InkWash = Frozen(Color.FromArgb(20, 0x30, 0x2C, 0x37));    // 8%
    private static readonly Brush ErrorInk = Frozen(Color.FromRgb(0xB3, 0x26, 0x1E));
    private static int nextPosition;
    private readonly TextBox editor = new();
    private readonly TextBlock placeholder = new() { Text = "메모 입력", FontSize = 13, IsHitTestVisible = false, Foreground = InkSoft, Margin = new Thickness(16, 6, 16, 0), Tag = "ThemeTitle" };
    private readonly Border paper = new();
    private readonly TextBlock tag = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Tag = "ThemeTitle" };
    private readonly TextBlock message = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "ThemeTitle" };
    private readonly Button move;
    private readonly Button pin;
    private readonly List<(Ellipse Dot, string Hex)> dots = new();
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

        paper.Tag = "ThemeSwatch";
        Content = paper;
        var layout = new DockPanel();
        paper.Child = layout;

        // Top row (40px): + · five colour dots · eraser · pin · x. Dragging the empty part moves the note.
        var bar = new DockPanel { Height = 40, LastChildFill = false, Margin = new Thickness(6, 0, 6, 0), Background = Brushes.Transparent };
        DockPanel.SetDock(bar, Dock.Top);
        layout.Children.Add(bar);
        bar.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 1 || IsInButton(e.OriginalSource as DependencyObject, bar)) return;
            DragMove();
        };
        var newButton = IconButton("plus", "새 메모 (Ctrl+N)", OpenNew);
        DockPanel.SetDock(newButton, Dock.Left);
        bar.Children.Add(newButton);
        var colors = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        DockPanel.SetDock(colors, Dock.Left);
        bar.Children.Add(colors);
        foreach (var (name, hex) in Colors)
        {
            var dot = new Ellipse { Width = 12, Height = 12, Fill = Frozen((Color)ColorConverter.ConvertFromString(hex)) };
            var swatch = Chrome(dot, name + "색");
            swatch.Width = 18; swatch.Height = 28; swatch.Margin = new Thickness(0);
            swatch.Click += (_, _) => ApplyNoteColor(hex);
            dots.Add((dot, hex));
            colors.Children.Add(swatch);
        }
        var close = IconButton("x", "닫기 · 내용 버리기", Close);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        pin = IconButton("pin", "항상 위에 표시", TogglePin);
        DockPanel.SetDock(pin, Dock.Right);
        bar.Children.Add(pin);
        var clear = IconButton("eraser", "내용 지우기", editor.Clear);
        DockPanel.SetDock(clear, Dock.Right);
        bar.Children.Add(clear);

        // Bottom row (40px): 알림 닫으면 삭제 · 할 일로 옮기기. Failures use the same place.
        var footer = new DockPanel { Height = 40, Margin = new Thickness(14, 0, 8, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var moveContent = new StackPanel { Orientation = Orientation.Horizontal };
        moveContent.Children.Add(PaperIcon("list-todo"));
        moveContent.Children.Add(new TextBlock { Text = "할 일로 옮기기", FontSize = 12, FontWeight = FontWeights.Medium, Foreground = Ink, FontFamily = AppTheme.Font,
            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" });
        move = Chrome(moveContent, "할 일로 옮기기");
        move.Height = 28; move.Padding = new Thickness(10, 0, 10, 0); move.Margin = new Thickness(6, 0, 0, 0);
        move.Background = Frozen(Color.FromArgb(140, 255, 255, 255));
        move.BorderBrush = InkLine; move.BorderThickness = new Thickness(1);
        move.ToolTip = "할 일에 저장한 뒤 메모 닫기";
        move.Click += async (_, _) => await MoveToTodo();
        DockPanel.SetDock(move, Dock.Right);
        footer.Children.Add(move);
        tag.FontFamily = AppTheme.PixelMonoFont;
        message.FontFamily = AppTheme.Font;
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { tag, message } });
        ShowLine(null, "닫으면 삭제");

        editor.AcceptsReturn = true;
        editor.MaxLength = 2000;
        editor.TextWrapping = TextWrapping.Wrap;
        editor.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        editor.BorderThickness = new Thickness(0);
        editor.Padding = new Thickness(12, 4, 12, 4);
        editor.Background = Brushes.Transparent;
        editor.Foreground = Ink;
        editor.CaretBrush = Ink;
        editor.SelectionBrush = InkLine;
        editor.FontSize = 13;
        editor.FontFamily = AppTheme.Font;
        editor.Tag = "ThemeSwatch";
        editor.FocusVisualStyle = null;
        TextBlock.SetLineHeight(editor, 20.8);
        AutomationProperties.SetName(editor, "메모 내용");
        SpellCheck.SetIsEnabled(editor, true);
        editor.TextChanged += (_, _) =>
        {
            placeholder.Visibility = editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (tag.Text == "오류" || tag.Text == "주의") ShowLine(null, "닫으면 삭제");
        };
        placeholder.FontFamily = AppTheme.Font;
        layout.Children.Add(new Grid { Children = { editor, placeholder } });
        ApplyNoteColor(Colors[0].Hex);
        Loaded += (_, _) => editor.Focus();
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.N) { OpenNew(); e.Handled = true; }
            if (e.Key == Key.W) { Close(); e.Handled = true; }
        };
    }

    public static void OpenNew() => new StickyNoteWindow().Show();
    private static readonly Dictionary<Guid, StickyNoteWindow> drafts = new();
    internal static StickyNoteWindow OpenDraft(Guid id, string text)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(text) || text.Length > 8000) throw new ArgumentException("임시 메모 내용 확인 필요");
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
            ShowLine("주의", "메모 내용 없음");
            editor.Focus();
            return;
        }
        try
        {
            transferring = true; IsEnabled = false;
            if (await TodoView.AppendNoteAsync(content, transferId)) Close();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Sticky note transfer failed: " + ex);
            ShowLine("오류", "할 일로 옮기기 실패 · 메모 유지");
        }
        finally { transferring = false; IsEnabled = true; }
    }

    // Plan B line: 알림 닫으면 삭제 by default; 주의 / 오류 replace it until the text changes.
    private void ShowLine(string? kind, string text)
    {
        tag.Text = kind ?? "알림";
        tag.Foreground = kind == "오류" ? ErrorInk : InkSoft;
        message.Text = text;
    }

    private void TogglePin()
    {
        Topmost = !Topmost;
        string hint = Topmost ? "항상 위 해제" : "항상 위에 표시";
        pin.ToolTip = hint; AutomationProperties.SetName(pin, hint);
        pin.Background = Topmost ? InkWash : Brushes.Transparent;
        pin.BorderBrush = Topmost ? InkLine : Brushes.Transparent;
    }

    private static bool IsInButton(DependencyObject? source, DependencyObject stop)
    {
        for (var node = source; node is not null && node != stop;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is ButtonBase) return true;
        return false;
    }

    private static SolidColorBrush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    private void ApplyNoteColor(string hex)
    {
        paper.Background = Frozen((Color)ColorConverter.ConvertFromString(hex));
        // The chosen colour: 2px text-colour ring; the others a 1px faint ring.
        foreach (var (dot, value) in dots)
        {
            bool chosen = value == hex;
            dot.Stroke = chosen ? Ink : InkLine;
            dot.StrokeThickness = chosen ? 2 : 1;
        }
    }

    private static LucideIcon PaperIcon(string kind)
    {
        var icon = new LucideIcon { Kind = kind, Size = 16, VerticalAlignment = VerticalAlignment.Center };
        icon.SetValue(LucideIcon.ForegroundProperty, Ink);
        return icon;
    }

    private static Button IconButton(string icon, string hint, Action action)
    {
        var button = Chrome(PaperIcon(icon), hint);
        button.Width = 28; button.Height = 28;
        button.Click += (_, _) => action();
        return button;
    }

    // Paper buttons keep the note's own colours in every theme (tagged so the theme pass leaves them alone).
    private static Button Chrome(object content, string name)
    {
        var button = new Button { Content = content, ToolTip = name, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1), Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Template = ChromeTemplate, Tag = "ThemeSwatch" };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static readonly ControlTemplate ChromeTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Grid>
            <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6"/>
            <Border x:Name="Wash" Background="#302C37" Opacity="0" CornerRadius="6"/>
            <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Wash" Property="Opacity" Value="0.08"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Wash" Property="Opacity" Value="0.14"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
}
