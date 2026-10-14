using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using Microsoft.Win32;

namespace DesktopAgent;

internal static class UiSkin
{
    public static bool Dark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
    }

    public static Brush Accent => new SolidColorBrush(SystemParameters.WindowGlassColor);
    public static Brush AccentText
    {
        get
        {
            var color = SystemParameters.WindowGlassColor;
            var brightness = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
            return new SolidColorBrush(brightness < 150 ? Colors.White : Color.FromRgb(25, 33, 42));
        }
    }
    public static Brush Foreground => new SolidColorBrush(Dark ? Color.FromRgb(239, 245, 249) : Color.FromRgb(43, 54, 67));
    public static Brush Surface => new SolidColorBrush(Dark ? Color.FromRgb(33, 43, 52) : Color.FromRgb(247, 251, 255));

    public static BitmapImage Image(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "UI", name);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static Brush ButtonBackground(bool selected)
    {
        var baseDrawing = new ImageDrawing(Image(Dark ? "button-dark-base.png" : "button-light-base.png"),
            new Rect(0, 0, 192, 56));
        if (!selected) return new DrawingBrush(baseDrawing) { Stretch = Stretch.Fill };
        var accent = new DrawingGroup
        {
            OpacityMask = new ImageBrush(Image("button-accent-mask.png")) { Stretch = Stretch.Fill }
        };
        accent.Children.Add(new GeometryDrawing(Accent, null, new RectangleGeometry(new Rect(0, 0, 192, 56))));
        var layers = new DrawingGroup();
        layers.Children.Add(baseDrawing);
        layers.Children.Add(accent);
        return new DrawingBrush(layers) { Stretch = Stretch.Fill };
    }

    public static void SetSelected(Button button, bool selected)
    {
        button.Background = ButtonBackground(selected);
        button.Foreground = selected ? AccentText : Foreground;
    }

    public static Button Button(string label, int width, int height, bool selected = false)
    {
        var button = new Button
        {
            Content = label, Width = width, Height = height,
            Cursor = System.Windows.Input.Cursors.Hand,
            FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold,
            FontSize = 13, Foreground = selected ? AccentText : Foreground,
            BorderThickness = new Thickness(0),
            Background = ButtonBackground(selected),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        return button;
    }

    public static StackPanel IconLabel(string name, string label, bool selected = false)
    {
        var ink = selected ? AccentText : Foreground;
        var stack = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new Rectangle { Width = 20, Height = 20, Fill = ink,
            OpacityMask = new ImageBrush(Image(name)) { Stretch = Stretch.Fill },
            IsHitTestVisible = false, Margin = new Thickness(0, 0, 5, 0) });
        stack.Children.Add(new TextBlock { Text = label, Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center });
        return stack;
    }
}
