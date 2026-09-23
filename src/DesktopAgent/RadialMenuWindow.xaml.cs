using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using DesktopAgent.Platform;
using DesktopAgent.Character;
using Forms = System.Windows.Forms;

namespace DesktopAgent;

public partial class RadialMenuWindow : Window
{
    private readonly CharacterWindow character;
    private readonly Action linear;
    private readonly Action exit;
    private readonly System.Drawing.Point anchor;
    private bool closing;

    public RadialMenuWindow(CharacterWindow character, Action linear, Action exit,
        System.Drawing.Point anchor)
    {
        this.character = character;
        this.linear = linear;
        this.exit = exit;
        this.anchor = anchor;
        InitializeComponent();
        AssetLabel.Text = "도트 오리";
        AssetLabel.ToolTip = character.AssetStatus;
        Quiet.Content = character.DoNotDisturb ? "방해 금지 켜짐 · 해제" : "방해 금지 · 배회/반응 멈춤";
        NormalMode.Content = character.Mode == CompanionMode.Normal ? "✓ 기본" : "기본";
        WatchMode.Content = character.Mode == CompanionMode.WatchTogether ? "✓ 같이 보기" : "같이 보기";
        FocusMode.Content = character.Mode == CompanionMode.Focus ? "✓ 집중" : "집중";
        CenterMode.Text = character.Mode switch
        {
            CompanionMode.WatchTogether => "같이 보기 모드",
            CompanionMode.Focus => "집중 모드",
            _ => "기본 모드"
        };
        MarkSelected(NormalMode, character.Mode == CompanionMode.Normal);
        MarkSelected(WatchMode, character.Mode == CompanionMode.WatchTogether);
        MarkSelected(FocusMode, character.Mode == CompanionMode.Focus);
        if (character.DoNotDisturb) MarkSelected(Quiet, true);
        SourceInitialized += (_, _) =>
        {
            // Place the HWND on the target monitor before WPF measures at its DPI.
            NativeWindow.PlaceMenu(new WindowInteropHelper(this).Handle, anchor.X, anchor.Y,
                Forms.Screen.FromPoint(anchor).WorkingArea);
        };
        ContentRendered += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var bounds = NativeWindow.Bounds(handle);
            var work = Forms.Screen.FromPoint(anchor).WorkingArea;
            if (bounds.Width > work.Width || bounds.Height > work.Height)
            { Close(); linear(); return; }
            NativeWindow.PlaceMenu(handle, anchor.X - bounds.Width / 2, anchor.Y - bounds.Height / 2,
                work);
            Activate();
            Dismiss.Focus();
        };
        Deactivated += (_, _) => { if (!closing) Close(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Closed += (_, _) => character.SetMenuOpen(false);
    }

    private static void MarkSelected(Button button, bool selected)
    {
        if (!selected) return;
        button.Background = new SolidColorBrush(Color.FromRgb(195, 225, 239));
        button.BorderBrush = new SolidColorBrush(Color.FromRgb(77, 127, 154));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Destroying the active HWND can synchronously raise Deactivated before
        // Close returns. WPF forbids a second Close while the first is in progress.
        // Cover all close paths, including buttons, tray, and application shutdown.
        closing = true;
        base.OnClosing(e);
        if (e.Cancel) closing = false;
    }

    public void Open() { character.SetMenuOpen(true); Show(); }
    private void DismissClick(object sender, RoutedEventArgs e) => Close();
    private void QuietClick(object sender, RoutedEventArgs e) { character.ToggleDoNotDisturb(); Close(); }
    private void NormalModeClick(object sender, RoutedEventArgs e) { character.SetMode(CompanionMode.Normal); Close(); }
    private void WatchModeClick(object sender, RoutedEventArgs e) { character.SetMode(CompanionMode.WatchTogether); Close(); }
    private void FocusModeClick(object sender, RoutedEventArgs e) { character.SetMode(CompanionMode.Focus); Close(); }
    private void HideClick(object sender, RoutedEventArgs e) { character.Hide(); Close(); }
    private void LinearClick(object sender, RoutedEventArgs e) { Close(); linear(); }
    private void ExitClick(object sender, RoutedEventArgs e) { Close(); exit(); }
}
