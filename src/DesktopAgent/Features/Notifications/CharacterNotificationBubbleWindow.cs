using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DesktopAgent.Appearance;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Platform;

namespace DesktopAgent.Features.Notifications;

/// <summary>
/// Reminder bubble beside the duck (docs/features/menu-redesign.md 7-7a). 230px; per reminder three lines:
/// ① calendar · 'HH:mm' · '· 10분 뒤' (never wraps) · x  ② title (one line, …)  ③ place (one line, …) · 다시 알림 · 계획에서 보기.
/// Timing, suppression and the snooze rules belong to LocalNotificationService; this only draws and forwards.
/// </summary>
internal sealed class CharacterNotificationBubbleWindow : ProductWindow
{
    private readonly CharacterWindow character;
    private readonly StackPanel itemsPanel = new();
    public Func<NotificationCandidate, Task<string?>>? Snooze { get; set; }
    public Action<NotificationCandidate>? Dismiss { get; set; }

    public CharacterNotificationBubbleWindow(CharacterWindow character)
    {
        Headerless = true; SkipEntrance = true;
        this.character = character ?? throw new ArgumentNullException(nameof(character));
        Owner = character;
        Title = "일정 알림";
        Width = 230;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 390;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) => NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        character.LocationChanged += CharacterLocationChanged;
        Closed += (_, _) => character.LocationChanged -= CharacterLocationChanged;
        Content = new ScrollViewer { Content = itemsPanel, MaxHeight = 388, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(this, "일정 알림");
    }

    public void SetItems(IReadOnlyList<NotificationCandidate> items)
    {
        itemsPanel.Children.Clear();
        for (int index = 0; index < items.Count; index++)
        {
            if (index > 0)
            {
                var rule = new Border { Height = 1 };
                rule.SetResourceReference(Border.BackgroundProperty, "Theme.rule");
                itemsPanel.Children.Add(rule);
            }
            itemsPanel.Children.Add(items[index].Key.Kind == NotificationKind.MorningBriefing ? Briefing(items[index]) : Reminder(items[index]));
        }
    }

    private static TextBlock Mono(string text, string color)
    {
        var block = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, Tag = "ThemeTitle" };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "Theme.PixelMonoFont");
        block.SetResourceReference(TextBlock.ForegroundProperty, "Theme." + color);
        return block;
    }

    private static Button IconButton(string icon, string name, string? tip = null)
    {
        var button = new Button { Width = 28, Height = 28, Padding = new Thickness(0), ToolTip = tip ?? name };
        button.SetResourceReference(StyleProperty, "Ui.Button.Icon");
        UiPart.SetIcon(button, icon);
        AutomationProperties.SetName(button, name);
        return button;
    }

    // ① calendar · time · '· N분 뒤' · x
    private DockPanel Head(NotificationCandidate item, string time, string? when, string label)
    {
        var head = new DockPanel { Height = 28, LastChildFill = false };
        var close = IconButton("x", label + " 닫기", "닫기");
        close.Click += (_, _) => Dismiss?.Invoke(item);
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        var calendar = new LucideIcon { Kind = "calendar", Size = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        calendar.SetResourceReference(LucideIcon.ForegroundProperty, "Theme.accent-text");
        foreach (var part in new UIElement[] { calendar, Mono(time, "accent-text") }) { DockPanel.SetDock(part, Dock.Left); head.Children.Add(part); }
        if (when is not null) { var after = Mono(" · " + when, "muted"); DockPanel.SetDock(after, Dock.Left); head.Children.Add(after); }
        return head;
    }

    private FrameworkElement Reminder(NotificationCandidate item)
    {
        var local = item.AtUtc?.ToLocalTime();
        string time = local?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        string? when = item.AtUtc is DateTimeOffset at ? WhenText(at, item.IsDue) : null;
        string label = item.Title;
        var card = new StackPanel { Margin = new Thickness(12, 8, 6, 8) };
        card.Children.Add(Head(item, time.Length > 0 ? time : item.Details, when, label));
        var title = new TextBlock { Text = item.Title, FontSize = 13, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Title, Margin = new Thickness(0, 0, 6, 0) };
        card.Children.Add(title);

        // ③ place · snooze · open in the planner
        var foot = new DockPanel { Height = 28, LastChildFill = true };
        var open = IconButton("external-link", label + " · 계획에서 보기", "계획에서 보기");
        open.Click += async (_, _) => await Planner.PlannerWindow.OpenItemAsync(item.Key.ItemId, local is { } d ? DateOnly.FromDateTime(d.DateTime) : null);
        DockPanel.SetDock(open, Dock.Right); foot.Children.Add(open);
        if (item.Key.Kind == NotificationKind.StartReminder && Snooze is not null)
        {
            var snooze = IconButton("alarm-clock-plus", label + " · 10분 뒤 다시 알림", "10분 뒤 다시 알림");
            AutomationProperties.SetLiveSetting(snooze, AutomationLiveSetting.Polite);
            void Problem(string message)
            {
                UiPart.SetIcon(snooze, "triangle-exclamation-point");
                snooze.ToolTip = message; AutomationProperties.SetHelpText(snooze, message);
            }
            if (item.ExpiresAtUtc is DateTimeOffset end && DateTimeOffset.UtcNow.AddMinutes(10) >= end)
            {
                snooze.IsEnabled = false; Problem("10분 뒤엔 일정 끝남");
                ToolTipService.SetShowOnDisabled(snooze, true);
            }
            snooze.Click += async (_, _) =>
            {
                if (!snooze.IsEnabled) return;
                snooze.IsEnabled = false;
                UiPart.SetIcon(snooze, "loader-circle"); snooze.ToolTip = "다시 알림 저장 중";
                string? error;
                try { error = await Snooze(item); }
                catch { error = "다시 알림 저장 실패"; }
                if (error is not null) { snooze.IsEnabled = true; Problem(error); }
            };
            DockPanel.SetDock(snooze, Dock.Right); foot.Children.Add(snooze);
        }
        var place = new TextBlock { Text = item.Location ?? "", FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = item.Location };
        place.SetResourceReference(TextBlock.ForegroundProperty, "Theme.muted");
        foot.Children.Add(place);
        card.Children.Add(foot);
        AutomationProperties.SetName(card, $"{item.Title} · {item.Details}" + (string.IsNullOrEmpty(item.Location) ? "" : " · " + item.Location));
        return card;
    }

    // Morning briefing: '오늘 · N건' and the day's lines (text is needed here).
    private FrameworkElement Briefing(NotificationCandidate item)
    {
        var lines = item.Details.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var card = new StackPanel { Margin = new Thickness(12, 8, 6, 8) };
        card.Children.Add(Head(item, "오늘", $"{lines.Length}건", item.Title));
        foreach (var line in lines.Take(6))
        {
            var text = new TextBlock { Text = line, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = line, Margin = new Thickness(0, 0, 6, 2) };
            card.Children.Add(text);
        }
        if (lines.Length > 6) card.Children.Add(Mono($"외 {lines.Length - 6}건", "muted"));
        var foot = new DockPanel { Height = 28, LastChildFill = false };
        var open = IconButton("external-link", "오늘 일정 · 계획에서 보기", "계획에서 보기");
        open.Click += async (_, _) => await Planner.PlannerWindow.OpenCalendarAtAsync(DateOnly.FromDateTime(DateTime.Now));
        DockPanel.SetDock(open, Dock.Right); foot.Children.Add(open);
        card.Children.Add(foot);
        AutomationProperties.SetName(card, item.Title + " · " + string.Join(" · ", lines));
        return card;
    }

    /// <summary>'10분 뒤' · '1시간 뒤' · '진행 중' (event started) · '마감' (to-do).</summary>
    internal static string WhenText(DateTimeOffset at, bool due, DateTimeOffset? now = null)
    {
        if (due) return "마감";
        var left = at - (now ?? DateTimeOffset.UtcNow);
        if (left <= TimeSpan.Zero) return "진행 중";
        int minutes = (int)Math.Ceiling(left.TotalMinutes);
        if (minutes < 60) return $"{minutes}분 뒤";
        return minutes % 60 == 0 ? $"{minutes / 60}시간 뒤" : $"{minutes / 60}시간 {minutes % 60}분 뒤";
    }

    public void PositionBesideCharacter()
    {
        UpdateLayout();
        Rect workArea = SystemParameters.WorkArea;
        double desiredLeft = character.Left + character.Width - Width * 0.72;
        double desiredTop = character.Top - ActualHeight - 10;
        if (desiredTop < workArea.Top)
            desiredTop = character.Top + character.Height + 10;

        Left = Math.Clamp(desiredLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
        Top = Math.Clamp(desiredTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - ActualHeight));
    }

    private void CharacterLocationChanged(object? sender, EventArgs e)
    {
        if (IsVisible)
            PositionBesideCharacter();
    }
}
