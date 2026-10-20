using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Platform;

namespace DesktopAgent.Features.Notifications;

/// <summary>A small, non-modal bubble anchored beside the character window.</summary>
internal sealed class CharacterNotificationBubbleWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly CharacterWindow character;
    private readonly StackPanel itemsPanel = new() { Margin = new Thickness(14, 6, 14, 12) };
    public Func<NotificationCandidate, Task<string?>>? Snooze { get; set; }

    public CharacterNotificationBubbleWindow(CharacterWindow character)
    {
        Headerless=true;SkipEntrance=true;
        this.character = character ?? throw new ArgumentNullException(nameof(character));
        Owner = character;
        Title = "Desktop Agent · 일정 알림";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 390;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) => NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        character.LocationChanged += CharacterLocationChanged;
        Closed += (_, _) => character.LocationChanged -= CharacterLocationChanged;

        var closeButton = new Button
        {
            Content = "닫기",
            MinWidth = 44,
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(8, 0, 0, 0),
            Background = DesktopAgent.Appearance.AppTheme.Brush("hover"),
            Foreground = DesktopAgent.Appearance.AppTheme.Brush("ink"),
            BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("edge"),
            BorderThickness = new Thickness(1),
            FontFamily = DesktopAgent.Appearance.AppTheme.Font,
            FontSize = 12
        };
        closeButton.Click += (_, _) => Close();
        AutomationProperties.SetName(closeButton, "알림 말풍선 닫기");

        var header = new DockPanel { Margin = new Thickness(14, 12, 12, 4) };
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);
        header.Children.Add(new TextBlock
        {
            Text = "일정 알림",
            FontFamily = DesktopAgent.Appearance.AppTheme.Font,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = DesktopAgent.Appearance.AppTheme.Brush("ink"),
            VerticalAlignment = VerticalAlignment.Center
        });

        var content = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);
        content.Children.Add(new ScrollViewer
        {
            Content = itemsPanel,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        Content = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = DesktopAgent.Appearance.AppTheme.Brush("edge"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Child = content
        };
    }

    public void SetItems(IReadOnlyList<NotificationCandidate> items)
    {
        itemsPanel.Children.Clear();
        for (int index = 0; index < items.Count; index++)
        {
            NotificationCandidate item = items[index];
            if (index > 0)
                itemsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 8, 0, 8),
                    Background = DesktopAgent.Appearance.AppTheme.Brush("rule")
                });

            var row = new StackPanel();
            row.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontFamily = DesktopAgent.Appearance.AppTheme.Font,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = DesktopAgent.Appearance.AppTheme.Brush("ink"),
                TextWrapping = TextWrapping.Wrap
            });
            row.Children.Add(new TextBlock
            {
                Text = item.Details,
                Margin = new Thickness(0, 3, 0, 0),
                FontFamily = DesktopAgent.Appearance.AppTheme.Font,
                FontSize = 12,
                Foreground = DesktopAgent.Appearance.AppTheme.Brush("muted"),
                TextWrapping = TextWrapping.Wrap
            });
            if (item.Key.Kind == NotificationKind.StartReminder && Snooze is not null)
            {
                var snooze = new Button { Content = "10분 뒤 다시 알림", FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
                    Padding = new Thickness(10, 6, 10, 6), Tag = item.Key };
                AutomationProperties.SetName(snooze, item.Title + " · 10분 뒤 다시 알림");
                var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                    Foreground = DesktopAgent.Appearance.AppTheme.Brush("danger"), Visibility = Visibility.Collapsed,
                    Margin = new Thickness(0, 5, 0, 0) };
                AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
                if (item.ExpiresAtUtc is DateTimeOffset end && DateTimeOffset.UtcNow.AddMinutes(10) >= end)
                {
                    snooze.IsEnabled = false; feedback.Visibility = Visibility.Visible;
                    feedback.Text = "10분 뒤에는 일정이 끝나요.";
                }
                snooze.Click += async (_, _) =>
                {
                    if (!snooze.IsEnabled) return;
                    snooze.IsEnabled = false; snooze.Content = "저장 중…"; feedback.Visibility = Visibility.Collapsed;
                    string? error;
                    try { error = await Snooze(item); }
                    catch { error = "다시 알림을 저장하지 못했어요. 다시 시도해 주세요."; }
                    if (error is not null)
                    {
                        feedback.Text = error; feedback.Visibility = Visibility.Visible;
                        snooze.Content = "10분 뒤 다시 알림"; snooze.IsEnabled = true;
                    }
                };
                row.Children.Add(snooze); row.Children.Add(feedback);
            }
            itemsPanel.Children.Add(row);
        }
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
