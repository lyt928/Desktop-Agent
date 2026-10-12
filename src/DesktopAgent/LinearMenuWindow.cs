using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Platform;
using Forms = System.Windows.Forms;

namespace DesktopAgent;

public sealed class LinearMenuWindow : Window
{
    private readonly CharacterWindow character;
    private readonly System.Drawing.Point anchor;
    private bool closing;

    public LinearMenuWindow(CharacterWindow character, Action ring, Action settings, System.Drawing.Point anchor)
    {
        this.character = character;
        this.anchor = anchor;
        NameScope.SetNameScope(this, new NameScope());
        Title = "Desktop Agent 세로 메뉴";
        Width = 280;
        var dpi = VisualTreeHelper.GetDpi(character);
        Height = Math.Min(530, Forms.Screen.FromPoint(anchor).WorkingArea.Height / dpi.DpiScaleY);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        var grid = new Grid();
        Content = grid;
        var frame = new Border
        {
            Margin = new Thickness(4, 4, 4, 17), Padding = new Thickness(12),
            Background = UiSkin.Surface, BorderBrush = UiSkin.Foreground,
            BorderThickness = new Thickness(3)
        };
        grid.Children.Add(frame);
        var stack = new StackPanel();
        var pages = new Grid();
        frame.Child = pages;
        var rootScroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        pages.Children.Add(rootScroll);
        FeatureMenuPanel panel = null!;
        panel = new FeatureMenuPanel(this, () => { panel.Visibility = Visibility.Collapsed; rootScroll.Visibility = Visibility.Visible;
            ((Button)FindName("Category_Recording")).Focus(); }) { Visibility = Visibility.Collapsed };
        panel.RegisterBack();
        pages.Children.Add(panel);
        void ShowCategory(FeatureGroup group) {
            if (group.DirectEntry is { } direct) { Close(); direct.Open!(); return; }
            rootScroll.Visibility = Visibility.Collapsed; panel.Visibility = Visibility.Visible; panel.ShowGroup(group, Close);
        }
        stack.Children.Add(new TextBlock { Text = "오리 메뉴", FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.Bold, Foreground = UiSkin.Foreground, Margin = new Thickness(4, 2, 0, 8) });
        foreach (var group in FeatureCatalog.Groups)
            Add("Category_" + group.Id, group.Label + (group.DirectEntry is null ? "  ›" : ""), () => ShowCategory(group), false);
        Add("CharacterMenu", "캐릭터  ›", () => {
            rootScroll.Visibility = Visibility.Collapsed; panel.Visibility = Visibility.Visible; panel.ShowCharacter(character, Close);
        }, false);
        Add("Quiet", character.DoNotDisturb ? "✓ 방해 금지" : "방해 금지",
            character.ToggleDoNotDisturb);
        Add("HideCharacter", "숨기기", character.Hide);
        Add("Settings", "⚙ 설정", settings);
        Add("Radial", "◉ 원형 메뉴", ring);
        void Add(string name, string label, Action action, bool close = true)
        {
            var button = UiSkin.Button(label, 230, 38, label.StartsWith("✓", StringComparison.Ordinal));
            button.Width = double.NaN;
            if (name == "Settings") button.Content = UiSkin.IconLabel("icon-settings-mask.png", "설정");
            if (name == "Radial") button.Content = UiSkin.IconLabel("icon-to-ring-mask.png", "원형 메뉴");
            button.Name = name;
            button.Margin = new Thickness(0, 0, 0, 5);
            button.Click += (_, _) => { if (close) Close(); action(); };
            stack.Children.Add(button);
            RegisterName(name, button);
        }
        var tip = new System.Windows.Shapes.Polygon
        {
            Points = new PointCollection { new Point(2, 0), new Point(28, 0), new Point(15, 12) },
            Fill = UiSkin.Surface, Stroke = UiSkin.Foreground, StrokeThickness = 3,
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4), Width = 30, Height = 14, IsHitTestVisible = false
        };
        grid.Children.Add(tip);
        SourceInitialized += (_, _) => NativeWindow.PlaceMenu(new WindowInteropHelper(this).Handle,
            anchor.X, anchor.Y, Forms.Screen.FromPoint(anchor).WorkingArea);
        ContentRendered += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var bounds = NativeWindow.Bounds(handle);
            var work = Forms.Screen.FromPoint(anchor).WorkingArea;
            int above = anchor.Y - bounds.Height - 25;
            int y = above >= work.Top ? above : anchor.Y + 25;
            NativeWindow.PlaceMenu(handle, anchor.X - bounds.Width / 2, y, work);
            Activate();
            ((Button)FindName("Category_Recording")).Focus();
        };
        Deactivated += (_, _) => { if (!closing) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) => character.SetMenuOpen(false);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        closing = true;
        base.OnClosing(e);
        if (e.Cancel) closing = false;
    }

    public void Open() { character.SetMenuOpen(true); Show(); }
}
