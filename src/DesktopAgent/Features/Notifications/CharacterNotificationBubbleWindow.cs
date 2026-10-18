using System;
using System.Collections.Generic;
using System.Windows;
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
