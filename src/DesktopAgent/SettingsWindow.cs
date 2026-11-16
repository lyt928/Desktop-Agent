using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;

namespace DesktopAgent;

// 설정 (docs/features/menu-redesign.md 7-5b): the common window frame (title '설정', close only, fixed 760×600),
// a 180px list on the left, the page on the right and one plan-B status line at the bottom. Save formats and what
// each setting does are unchanged; settings that lived in other windows are gathered here (SettingsWindow.Pages.cs).
public sealed partial class SettingsWindow : ProductWindow
{
    private const double TotalWidth = 760, TotalHeight = 600;
    private readonly CharacterWindow character;
    private readonly Action exit;
    private readonly ContentControl page = new() { Focusable = false };
    private readonly StatusLine statusLine = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border statusBar = new() { BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 32, Padding = new Thickness(16, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly List<(string Id, Border Row)> navRows = new();
    private readonly Dictionary<string, Func<FrameworkElement>> pages = new();
    private Action? statusAction;
    private string current = "";

    public SettingsWindow(CharacterWindow character, Action exit)
    {
        this.character = character; this.exit = exit;
        NameScope.SetNameScope(this, new NameScope());
        Title = "설정";
        Width = TotalWidth; Height = TotalHeight - TitlebarHeight - 1;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;

        var root = new DockPanel();
        statusLine.ActionClick += (_, _) => statusAction?.Invoke();
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        statusBar.Child = statusLine;
        DockPanel.SetDock(statusBar, Dock.Bottom); root.Children.Add(statusBar);

        // Left list (180px): pages, then 정보 and 앱 종료 at the bottom.
        var nav = new DockPanel { LastChildFill = false };
        var left = new Border { Width = 180, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12), Child = nav };
        left.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        DockPanel.SetDock(left, Dock.Left); root.Children.Add(left);
        AutomationProperties.SetName(nav, "설정 항목");
        foreach (var (id, label, icon) in new[] { ("Appearance", "모양", "palette"), ("Menus", "메뉴 표시", "layout-list"), ("Character", "캐릭터·집중", "face-slightly-smiling"),
            ("Calendar", "캘린더", "calendar"), ("Weather", "날씨 안내", "cloud-sun"), ("Subtitles", "음성 자막", "captions"), ("Ai", "AI 사용", "sparkles") })
        {
            var row = NavRow(id, label, icon, danger: false);
            DockPanel.SetDock(row, Dock.Top); nav.Children.Add(row);
        }
        var quit = NavRow("Exit", "앱 종료", "log-out", danger: true);
        DockPanel.SetDock(quit, Dock.Bottom); nav.Children.Add(quit);
        var about = NavRow("About", "정보", "info", danger: false);
        DockPanel.SetDock(about, Dock.Bottom); nav.Children.Add(about);

        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(20, 16, 20, 16), Focusable = false };
        root.Children.Add(scroll);
        Content = root;

        pages["Appearance"] = AppearancePage;
        pages["Menus"] = MenusPage;
        pages["Character"] = CharacterPage;
        pages["Calendar"] = CalendarPage;
        pages["Weather"] = WeatherPage;
        pages["Subtitles"] = SubtitlesPage;
        pages["Ai"] = AiPage;
        pages["About"] = AboutPage;
        ShowPage("Appearance");

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); } };
        Closed += (_, _) => { leavePage?.Invoke(); leavePage = null; character.SetMenuOpen(false); };
        Activated += (_, _) => { if (current == "Character") ShowPage("Character"); };
    }

    public void Open() { character.SetMenuOpen(true); Show(); Activate(); }
    /// <summary>Shows a page by id (Appearance, Menus, Character, Calendar, Weather, Subtitles, Ai, About).</summary>
    internal void OpenPage(string id) { if (pages.ContainsKey(id)) ShowPage(id); }

    // 32px row: icon 16 + name; selected: --selected + 1px accent. 앱 종료 uses the danger colour and asks first.
    private Border NavRow(string id, string label, string icon, bool danger)
    {
        var hover = new Border { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        hover.SetResourceReference(Border.BackgroundProperty, "Theme.hover");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var glyph = new LucideIcon { Kind = icon, Size = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        if (danger) { glyph.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.danger"); text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.danger"); }
        else glyph.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.muted");
        content.Children.Add(glyph); content.Children.Add(text);
        var row = new Border { Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
            Margin = new Thickness(0, 0, 0, 2), Focusable = true, FocusVisualStyle = null, Cursor = Cursors.Hand, Child = new Grid { Children = { hover, content } } };
        AutomationProperties.SetName(row, label);
        void Hover(bool on)
        {
            if (AppTheme.ReducedMotion) { hover.BeginAnimation(OpacityProperty, null); hover.Opacity = on ? 1 : 0; }
            else hover.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, MotionTokens.Hover));
        }
        row.MouseEnter += (_, _) => Hover(true);
        row.MouseLeave += (_, _) => Hover(row.IsKeyboardFocused);
        row.GotKeyboardFocus += (_, _) => Hover(true);
        row.LostKeyboardFocus += (_, _) => Hover(row.IsMouseOver);
        void Choose() { if (id == "Exit") ConfirmExit(); else ShowPage(id); }
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Choose(); };
        row.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Choose(); }
            else if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                int index = navRows.FindIndex(x => x.Row == row) + (e.Key == Key.Down ? 1 : -1);
                if (index >= 0 && index < navRows.Count) navRows[index].Row.Focus();
            }
        };
        navRows.Add((id, row));
        return row;
    }

    private void ShowPage(string id)
    {
        if (current != id) SetStatus(null, null);
        current = id;
        foreach (var (rowId, row) in navRows)
        {
            if (rowId == id) { row.SetResourceReference(Border.BackgroundProperty, "Theme.selected"); row.SetResourceReference(Border.BorderBrushProperty, "Theme.accent"); }
            else { row.Background = Brushes.Transparent; row.BorderBrush = Brushes.Transparent; }
        }
        leavePage?.Invoke(); leavePage = null;
        page.Content = pages[id]();
    }

    private void ConfirmExit()
    {
        if (ProductDialog.Show(this, "Desktop Agent 종료\n오리와 열린 창이 모두 닫힘", "앱 종료",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, danger: true) != MessageBoxResult.Yes) return;
        Close(); exit();
    }

    /// <summary>Bottom status line (plan B): 저장 중 / 저장됨 / 저장 실패 · 이전 설정 유지 for every page.</summary>
    private void SetStatus(StatusKind? kind, string? text, string? actionText = null, Action? action = null, string? tip = null)
    {
        statusLine.Kind = kind ?? StatusKind.Info; statusLine.Text = text;
        statusLine.ActionText = action is null ? null : actionText; statusAction = action;
        statusLine.ToolTip = tip;
        statusBar.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void Saving() => SetStatus(StatusKind.Info, "저장 중");
    private void Saved(string text = "저장됨") => SetStatus(StatusKind.Success, text);
    private void SaveFailed(string? tip = null) => SetStatus(StatusKind.Error, "저장 실패 · 이전 설정 유지", tip: tip);
}
