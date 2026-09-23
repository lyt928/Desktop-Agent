using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopAgent;

public sealed class SettingsWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Action exit;
    private readonly Canvas canvas = new();
    private TextBlock status = null!;
    private Button quiet = null!;

    public SettingsWindow(CharacterWindow character, Action exit)
    {
        this.character = character;
        this.exit = exit;
        NameScope.SetNameScope(this, new NameScope());
        Title = "설정";
        Width = 900; Height = 510;
        MinWidth = Width; MinHeight = Height;
        MaxWidth = Width; MaxHeight = Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiSkin.Surface;
        Foreground = UiSkin.Foreground;
        FontFamily = new FontFamily("Malgun Gothic");
        ShowInTaskbar = false;
        Topmost = true;
        Content = canvas;
        canvas.Width = 900; canvas.Height = 510;
        canvas.Background = UiSkin.Surface;
        Add(new Border { Width = 892, Height = 502, BorderBrush = UiSkin.Foreground,
            BorderThickness = new Thickness(4), IsHitTestVisible = false }, 4, 4);
        var title = Text("설정", 24, true);
        title.Width = 300;
        title.TextAlignment = TextAlignment.Center;
        Add(title, 300, 30);
        title.MouseLeftButtonDown += (_, _) => DragMove();
        AddButton("CloseSettings", "×", 38, 38, 841, 20, Close);
        Add(Text("기능 선택", 17, true), 40, 104);
        Add(new Border { Width = 820, Height = 82, Background = UiSkin.Surface,
            BorderBrush = UiSkin.Foreground, BorderThickness = new Thickness(3), IsHitTestVisible = false }, 40, 134);

        var features = new[] {
            ("FeatureA", "기능 A"), ("FeatureB", "기능 B"), ("FeatureC", "기능 C"),
            ("FeatureExtra1", "추가 1"), ("FeatureExtra2", "추가 2"),
            ("FeatureAI1", "AI 1"), ("FeatureAI2", "AI 2")
        };
        for (int i = 0; i < features.Length; i++)
        {
            var (name, label) = features[i];
            var button = UiSkin.Button("", 104, 68);
            button.Name = name;
            button.Content = DevelopmentLabel(label);
            button.ToolTip = label + " · 개발 중";
            button.Click += (_, _) => Development(label);
            Add(button, 45 + 108 * i, 141);
            RegisterName(name, button);
        }
        var more = AddButton("MoreFeatures", "›", 46, 68, 802, 141,
            () => Development("추가 기능"));
        more.Content = DevelopmentLabel("›");

        var speedTitle = Text("작업 속도", 17, true);
        speedTitle.Width = 300;
        speedTitle.TextAlignment = TextAlignment.Center;
        Add(speedTitle, 300, 254);
        Add(Text("여유", 15, true), 43, 297);
        Add(Text("재빠름", 15, true), 787, 297);
        var speed = new Button { Name = "WorkSpeed", Width = 706, Height = 40,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand, ToolTip = "작업 속도 · 개발 중" };
        var track = new Canvas { Width = 706, Height = 40, IsHitTestVisible = false };
        track.Children.Add(new Rectangle { Width = 686, Height = 8, Fill = UiSkin.Foreground,
            Margin = new Thickness(10, 16, 0, 0) });
        track.Children.Add(new Rectangle { Width = 30, Height = 30, Fill = UiSkin.Surface,
            Stroke = UiSkin.Foreground, StrokeThickness = 3, Margin = new Thickness(338, 5, 0, 0) });
        speed.Content = track;
        speed.Click += (_, _) => Development("작업 속도");
        Add(speed, 97, 286);
        RegisterName("WorkSpeed", speed);
        status = Text("개발 중인 항목은 아직 동작하지 않습니다", 13, false);
        status.Name = "DevelopmentStatus";
        status.Width = 700;
        status.TextAlignment = TextAlignment.Center;
        Add(status, 100, 353);
        RegisterName(status.Name, status);

        quiet = AddButton("Quiet", "", 192, 42, 42, 416, () =>
        {
            character.ToggleDoNotDisturb();
            RefreshQuiet();
        });
        AddDevelopmentToggle("RoamingOff", "배회 금지", 273);
        AddDevelopmentToggle("OtherBehavior", "기타 동작", 490);
        AddButton("ExitApp", "앱 종료", 139, 49, 713, 411, () =>
        {
            Close();
            exit();
        });
        RefreshQuiet();

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) => character.SetMenuOpen(false);
    }

    private void AddDevelopmentToggle(string name, string label, int x)
    {
        var button = AddButton(name, "□ " + label, 188, 42, x, 416, () => Development(label));
        button.ToolTip = label + " · 개발 중";
        Add(Text("개발 중", 11, false), x + 55, 460);
    }

    private void RefreshQuiet()
    {
        quiet.Content = character.DoNotDisturb ? "☑ 방해 금지" : "□ 방해 금지";
        UiSkin.SetSelected(quiet, character.DoNotDisturb);
    }

    private void Development(string label) => status.Text = label + " · 개발 중";

    private static StackPanel DevelopmentLabel(string label)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = label, TextAlignment = TextAlignment.Center,
            FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiSkin.Foreground });
        stack.Children.Add(new TextBlock { Text = "개발 중", TextAlignment = TextAlignment.Center,
            FontSize = 10, Foreground = UiSkin.Foreground });
        return stack;
    }

    private static TextBlock Text(string value, int size, bool strong) =>
        new() { Text = value, Foreground = UiSkin.Foreground, FontSize = size,
            FontWeight = strong ? FontWeights.Bold : FontWeights.Normal,
            FontFamily = new FontFamily("Malgun Gothic") };

    private Button AddButton(string name, string label, int width, int height, int x, int y, Action action)
    {
        var button = UiSkin.Button(label, width, height);
        button.Name = name;
        button.Click += (_, _) => action();
        Add(button, x, y);
        RegisterName(name, button);
        return button;
    }

    private void Add(UIElement element, int x, int y)
    {
        canvas.Children.Add(element);
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
    }

    public void Open() { character.SetMenuOpen(true); Show(); Activate(); }
}
