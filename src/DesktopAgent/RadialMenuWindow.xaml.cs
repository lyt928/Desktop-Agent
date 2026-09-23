using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Character;
using DesktopAgent.Platform;
using Forms = System.Windows.Forms;

namespace DesktopAgent;

public partial class RadialMenuWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Action linear;
    private readonly Action settings;
    private readonly System.Drawing.Point anchor;
    private bool closing;
    private bool restoreCharacter;

    public RadialMenuWindow(CharacterWindow character, Action linear, Action settings,
        System.Drawing.Point anchor)
    {
        this.character = character;
        this.linear = linear;
        this.settings = settings;
        this.anchor = anchor;
        InitializeComponent();

        RingBase.Source = UiSkin.Image(UiSkin.Dark ? "radial-three-dark.png" : "radial-three-light.png");
        var mask = new ImageBrush(UiSkin.Image("radial-three-mask.png")) { Stretch = Stretch.Fill };
        SelectedWedge.OpacityMask = mask;
        SelectedWedge.Fill = UiSkin.Accent;
        SelectedWedge.Opacity = character.Mode == CompanionMode.Normal ? 0 : 1;
        SelectedWedge.RenderTransform = new RotateTransform(character.Mode switch
        {
            CompanionMode.Focus => 120,
            _ => 0
        });
        QuietWedge.OpacityMask = mask;
        QuietWedge.Fill = UiSkin.Accent;
        QuietWedge.Opacity = character.DoNotDisturb ? 0.5 : 0;
        QuietWedge.RenderTransform = new RotateTransform(240);
        var duckPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Character", "duck-idle.png");
        if (File.Exists(duckPath)) Duck.Source = new BitmapImage(new Uri(duckPath));
        StyleButton(WatchMode, character.Mode == CompanionMode.WatchTogether ? "✓ 같이 보기" : "같이 보기",
            character.Mode == CompanionMode.WatchTogether);
        StyleButton(FocusMode, character.Mode == CompanionMode.Focus ? "✓ 집중" : "집중",
            character.Mode == CompanionMode.Focus);
        StyleButton(Quiet, character.DoNotDisturb ? "✓ 방해 금지" : "방해 금지",
            character.DoNotDisturb);
        StyleButton(HideCharacter, "숨기기");
        StyleButton(Settings, "⚙ 설정");
        StyleButton(Linear, "☷ 세로 메뉴");
        Settings.Content = UiSkin.IconLabel("icon-settings-mask.png", "설정");
        Linear.Content = UiSkin.IconLabel("icon-to-list-mask.png", "세로 메뉴");
        SourceInitialized += (_, _) => NativeWindow.PlaceMenu(new WindowInteropHelper(this).Handle,
            anchor.X, anchor.Y, Forms.Screen.FromPoint(anchor).WorkingArea);
        ContentRendered += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var bounds = NativeWindow.Bounds(handle);
            var work = Forms.Screen.FromPoint(anchor).WorkingArea;
            if (bounds.Width > work.Width || bounds.Height > work.Height)
            { Close(); linear(); return; }
            NativeWindow.PlaceMenu(handle, anchor.X - bounds.Width / 2, anchor.Y - bounds.Height / 2, work);
            Activate();
            WatchMode.Focus();
        };
        Deactivated += (_, _) => { if (!closing) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) =>
        {
            if (restoreCharacter) character.Show();
            character.SetMenuOpen(false);
        };
    }

    private static void StyleButton(Button button, string label, bool selected = false)
    {
        var source = UiSkin.Button(label, (int)button.Width, (int)button.Height, selected);
        button.Content = source.Content;
        button.Background = source.Background;
        button.Foreground = source.Foreground;
        button.BorderThickness = new Thickness(0);
        button.FontFamily = source.FontFamily;
        button.FontWeight = source.FontWeight;
        button.FontSize = source.FontSize;
        button.Cursor = Cursors.Hand;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        closing = true;
        base.OnClosing(e);
        if (e.Cancel) closing = false;
    }

    public void Open()
    {
        restoreCharacter = character.IsVisible;
        character.SetMenuOpen(true);
        if (restoreCharacter) character.Hide();
        Show();
    }
    private void QuietClick(object sender, RoutedEventArgs e) { character.ToggleDoNotDisturb(); Close(); }
    private void WatchModeClick(object sender, RoutedEventArgs e) { character.ToggleMode(CompanionMode.WatchTogether); Close(); }
    private void FocusModeClick(object sender, RoutedEventArgs e) { character.ToggleMode(CompanionMode.Focus); Close(); }
    private void HideClick(object sender, RoutedEventArgs e) { restoreCharacter = false; character.Hide(); Close(); }
    private void LinearClick(object sender, RoutedEventArgs e) { Close(); linear(); }
    private void SettingsClick(object sender, RoutedEventArgs e) { Close(); settings(); }
}
