using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace DesktopAgent.Appearance;

/// <summary>
/// Body of a tabbed product window (rule 2-1 window frame; first used by 계획 7-1a, shared with 펫 창고 7-4a):
/// a 48px tool row (view tabs | per-tab tools | actions at the right), the tab body under a 1px rule, a right
/// detail panel (collapsed while empty) and a bottom status line (summary at the left, plan-B status, Galmuri Mono
/// note at the right; collapsed while empty). The window owns the tabs' behaviour; the frame only lays them out.
/// </summary>
public sealed class WorkspaceFrame : DockPanel
{
    private readonly RadioButton[] tabButtons;
    private readonly ContentControl tools = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Focusable = false };
    private readonly ContentControl actions = new() { VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly Border detail;
    private readonly ContentControl detailContent = new() { Focusable = false };
    private readonly ContentControl body = new() { Focusable = false };
    private readonly Border statusBar;
    private readonly StatusLine statusLine = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel summaryPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock summaryLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock summaryText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "ThemeTitle" };
    private readonly TextBlock note = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Tag = "ThemeTitle", Visibility = Visibility.Collapsed };
    private Action? statusAction;
    private bool switching;

    /// <summary>Raised when the user picks a tab. The window switches (or calls <see cref="CheckTab"/> to undo the pick).</summary>
    public event Action<int>? TabRequested;

    /// <param name="tabs">Tab labels with an optional Lucide icon (14px).</param>
    public WorkspaceFrame(IReadOnlyList<(string Label, string? Icon)> tabs)
    {
        LastChildFill = true;
        // Tool row: 32px parts + 8px above and below = 48px.
        var toolbar = new DockPanel { Margin = new Thickness(16, 8, 16, 8), LastChildFill = true };
        SetDock(toolbar, Dock.Top); Children.Add(toolbar);
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var tabGroup = new Border { Child = group, VerticalAlignment = VerticalAlignment.Center };
        tabGroup.SetResourceReference(StyleProperty, "Ui.TabGroup");
        SetDock(tabGroup, Dock.Left); toolbar.Children.Add(tabGroup);
        tabButtons = new RadioButton[tabs.Count];
        string name = "workspace-view-" + GetHashCode();
        for (int i = 0; i < tabs.Count; i++)
        {
            int index = i;
            var (label, icon) = tabs[i];
            object content = label;
            if (icon is not null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new LucideIcon { Kind = icon, Size = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                content = row;
            }
            var button = new RadioButton { Content = content, GroupName = name };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.SetResourceReference(StyleProperty, "Ui.Tab");
            button.Checked += (_, _) => { if (!switching) TabRequested?.Invoke(index); };
            tabButtons[i] = button; group.Children.Add(button);
        }
        SetDock(actions, Dock.Right); toolbar.Children.Add(actions);
        toolbar.Children.Add(tools);

        statusLine.ActionClick += (_, _) => statusAction?.Invoke();
        summaryLabel.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        summaryText.FontFamily = AppTheme.PixelMonoFont;
        note.FontFamily = AppTheme.PixelMonoFont;
        note.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        summaryPanel.Children.Add(summaryLabel); summaryPanel.Children.Add(summaryText);
        var statusRow = new DockPanel { LastChildFill = true };
        SetDock(summaryPanel, Dock.Left); statusRow.Children.Add(summaryPanel);
        SetDock(note, Dock.Right); statusRow.Children.Add(note);
        statusRow.Children.Add(statusLine);
        statusBar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), MinHeight = 32, Padding = new Thickness(16, 0, 16, 0), Child = statusRow, Visibility = Visibility.Collapsed };
        statusBar.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        SetDock(statusBar, Dock.Bottom); Children.Add(statusBar);

        detail = new Border { Width = 300, BorderThickness = new Thickness(1, 0, 0, 0), Child = detailContent, Visibility = Visibility.Collapsed };
        detail.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        SetDock(detail, Dock.Right); Children.Add(detail);

        var rule = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = body };
        rule.SetResourceReference(Border.BorderBrushProperty, "Theme.rule");
        Children.Add(rule);
    }

    /// <summary>The tabs' content (all views can stay in the tree; the window shows one).</summary>
    public UIElement? Body { get => body.Content as UIElement; set => body.Content = value; }

    /// <summary>Marks a tab as selected without raising <see cref="TabRequested"/>.</summary>
    public void CheckTab(int index)
    {
        if (tabButtons[index].IsChecked == true) return;
        switching = true; tabButtons[index].IsChecked = true; switching = false;
    }

    /// <summary>Middle of the tool row (per-tab tools).</summary>
    public void SetTools(UIElement? content) => tools.Content = content;

    /// <summary>Right end of the tool row (the tab's primary button, and icon buttons before it).</summary>
    public void SetActions(UIElement? content) => actions.Content = content;

    /// <summary>Right detail panel (default 300px); collapsed while empty.</summary>
    public void ShowDetail(UIElement? content, double width = 300)
    {
        detailContent.Content = content;
        detail.Width = width;
        detail.Visibility = content is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public bool HasDetail => detailContent.Content is not null;

    /// <summary>
    /// Bottom status line, rule 2-1 plan B: a Galmuri Mono tag (알림·완료·주의·오류) is the only colour, one line, no fill,
    /// and an optional text action at the right ("[다시 시도]").
    /// </summary>
    public void SetStatus(StatusKind? kind, string? text, string? actionText = null, Action? action = null)
    {
        statusLine.Kind = kind ?? StatusKind.Info;
        statusLine.Text = text;
        statusLine.ActionText = action is null ? null : actionText;
        statusAction = action;
        statusLine.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusBar();
    }

    /// <summary>Details behind the one-line status (numbers, reasons), shown on hover.</summary>
    public void SetStatusToolTip(object? tip) => statusLine.ToolTip = tip;

    /// <summary>Left part of the status line: a muted label and Galmuri Mono counts, e.g. "11월" "일정 6 · 할 일 4".</summary>
    public void SetSummary(string? label, string? text)
    {
        summaryLabel.Text = label ?? string.Empty;
        summaryText.Text = text ?? string.Empty;
        summaryPanel.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusBar();
    }

    /// <summary>Right end of the status line in Galmuri Mono, e.g. "글 12 · 한 항목 10,000자까지".</summary>
    public void SetNote(string? text)
    {
        note.Text = text ?? string.Empty;
        note.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatusBar();
    }

    private void UpdateStatusBar() => statusBar.Visibility =
        statusLine.Visibility == Visibility.Visible || summaryPanel.Visibility == Visibility.Visible || note.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
}
