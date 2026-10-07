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
internal sealed class CharacterNotificationBubbleWindow : Window
{
    private readonly CharacterWindow character;
    private readonly StackPanel itemsPanel = new() { Margin = new Thickness(14, 6, 14, 12) };

    public CharacterNotificationBubbleWindow(CharacterWindow character)
    {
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
            Background = new SolidColorBrush(Color.FromRgb(237, 244, 248)),
            Foreground = new SolidColorBrush(Color.FromRgb(45, 59, 70)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(188, 205, 216)),
            BorderThickness = new Thickness(1),
            FontFamily = new FontFamily("Malgun Gothic"),
            FontSize = 12
        };
        closeButton.Click += (_, _) => Close();

        var header = new DockPanel { Margin = new Thickness(14, 12, 12, 4) };
        DockPanel.SetDock(closeButton, Dock.Right);
        header.Children.Add(closeButton);
        header.Children.Add(new TextBlock
        {
            Text = "일정 알림",
            FontFamily = new FontFamily("Malgun Gothic"),
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(41, 55, 67)),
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
            Background = new SolidColorBrush(Color.FromRgb(250, 253, 255)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(133, 160, 178)),
            BorderThickness = new Thickness(1),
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
                    Background = new SolidColorBrush(Color.FromRgb(225, 233, 239))
                });

            var row = new StackPanel();
            row.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontFamily = new FontFamily("Malgun Gothic"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(41, 55, 67)),
                TextWrapping = TextWrapping.Wrap
            });
            row.Children.Add(new TextBlock
            {
                Text = item.Details,
                Margin = new Thickness(0, 3, 0, 0),
                FontFamily = new FontFamily("Malgun Gothic"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(77, 91, 103)),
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
