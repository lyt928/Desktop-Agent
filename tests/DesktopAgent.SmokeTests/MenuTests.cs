using System;
using System.Reflection;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Character;
using Forms = System.Windows.Forms;

internal static class MenuTests
{
    public static async Task RunAsync(CharacterWindow character)
    {
        var work = Forms.Screen.PrimaryScreen!.WorkingArea;
        var center = new System.Drawing.Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
        // Windows can synchronously deactivate an active HWND while Close is still
        // in progress. Reproduce that ordering independently of foreground policy.
        foreach (var command in new[] { "Quiet", "HideCharacter", "Linear", "Settings" })
        {
            int linearCalls = 0, settingsCalls = 0, closedCalls = 0;
            var regression = new RadialMenuWindow(character, () => linearCalls++, () => settingsCalls++, center);
            bool deactivatedDuringClose = false;
            regression.Closing += (_, _) =>
            {
                deactivatedDuringClose = true;
                typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(regression, new object[] { EventArgs.Empty });
            };
            regression.Closed += (_, _) => closedCalls++;
            regression.Open();
            await Task.Delay(100);
            Click(regression, command);
            Check(deactivatedDuringClose && closedCalls == 1 && !regression.IsVisible,
                command + " tolerates deactivation during Close exactly once");
            Check(linearCalls == (command == "Linear" ? 1 : 0) && settingsCalls == (command == "Settings" ? 1 : 0),
                command + " invokes only its own command callback");
            Check(character.IsVisible == (command != "HideCharacter") &&
                character.DoNotDisturb == (command == "Quiet"), command + " preserves intended character state");
            if (character.DoNotDisturb) character.ToggleDoNotDisturb();
            character.Show();
            Check(character.IsBehaviorTimerRunning, command + " leaves application usable");
        }
        var watch = new RadialMenuWindow(character, () => { }, () => { }, center);
        watch.Open(); await Task.Delay(100); Click(watch, "WatchMode");
        Check(character.Mode == CompanionMode.WatchTogether && !character.IsBehaviorTimerRunning &&
            character.IsDotBubbleVisible, "watch mode pauses roaming and shows one quiet dot bubble");
        await Task.Delay(2200);
        Check(!character.IsDotBubbleVisible, "watch bubble disappears after two seconds");
        character.SetMode(CompanionMode.WatchTogether);
        await Task.Delay(200);
        Check(!character.IsDotBubbleVisible, "watch mode does not repeat the bubble");
        var focus = new RadialMenuWindow(character, () => { }, () => { }, center);
        focus.Open(); await Task.Delay(100); Click(focus, "FocusMode");
        Check(character.Mode == CompanionMode.Focus && !character.IsBehaviorTimerRunning &&
            !character.IsDotBubbleVisible, "focus mode pauses roaming without a bubble");
        character.ToggleDoNotDisturb();
        character.SetMode(CompanionMode.WatchTogether);
        Check(!character.IsDotBubbleVisible, "do not disturb suppresses watch bubble");
        character.ToggleDoNotDisturb();
        Check(!character.IsDotBubbleVisible, "leaving do not disturb does not replay bubble");
        var normal = new RadialMenuWindow(character, () => { }, () => { }, center);
        normal.Open(); await Task.Delay(100); Click(normal, "NormalMode");
        Check(character.Mode == CompanionMode.Normal && character.IsBehaviorTimerRunning,
            "normal mode resumes roaming");
        foreach (var point in new[] { new System.Drawing.Point(work.Left, work.Top),
            new System.Drawing.Point(work.Right - 1, work.Top),
            new System.Drawing.Point(work.Left, work.Bottom - 1),
            new System.Drawing.Point(work.Right - 1, work.Bottom - 1) })
        {
            var menu = new RadialMenuWindow(character, () => throw new Exception("Unexpected fallback"), () => { }, point);
            menu.Open();
            await Task.Delay(150);
            GetWindowRect(new WindowInteropHelper(menu).Handle, out var rect);
            Check(menu.IsVisible && rect.Left >= work.Left && rect.Top >= work.Top &&
                rect.Right <= work.Right && rect.Bottom <= work.Bottom, "radial fits actual work-area corner " + point);
            Check(!character.IsBehaviorTimerRunning, "radial pauses roaming");
            menu.Close();
            Check(character.IsBehaviorTimerRunning, "radial dismissal resumes roaming");
        }

        var quiet = new RadialMenuWindow(character, () => { }, () => { }, center);
        quiet.Open();
        await Task.Delay(100);
        var bitmap = new RenderTargetBitmap(520, 416, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(quiet);
        var pixels = new byte[520 * 416 * 4];
        bitmap.CopyPixels(pixels, 520 * 4, 0);
        Check(pixels[3] == 0 && pixels[((350 * 520) + 500) * 4 + 3] == 0 &&
            pixels[((140 * 520) + 200) * 4 + 3] == 0,
            "radial outer area and unoccupied center remain transparent");
        var output = Environment.GetEnvironmentVariable("DESKTOP_AGENT_MENU_PREVIEW");
        if (!string.IsNullOrEmpty(output))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(output);
            encoder.Save(stream);
        }
        Click(quiet, "Quiet");
        Check(character.DoNotDisturb && character.IsVisible && !character.IsBehaviorTimerRunning,
            "do not disturb stops behavior without hiding");
        character.Hide(); character.Show();
        character.SetMenuOpen(true); character.SetMenuOpen(false);
        Check(!character.IsBehaviorTimerRunning, "show and menu dismissal preserve do not disturb");
        character.ToggleDoNotDisturb();
        Check(character.IsBehaviorTimerRunning, "do not disturb off resumes behavior");

        var escape = new RadialMenuWindow(character, () => { }, () => { }, center);
        escape.Open(); await Task.Delay(100);
        escape.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(escape), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(!escape.IsVisible && character.IsBehaviorTimerRunning, "routed Esc dismisses radial");

        var outside = new RadialMenuWindow(character, () => { }, () => { }, center);
        outside.Open(); await Task.Delay(100);
        var other = new Window { Width = 100, Height = 100, ShowInTaskbar = false };
        other.Show(); other.Activate();
        await Task.Delay(100);
        Check(!outside.IsVisible, "foreground activation outside dismisses radial");
        other.Close();

        var hidden = new RadialMenuWindow(character, () => { }, () => { }, center);
        hidden.Open(); await Task.Delay(100); Click(hidden, "HideCharacter");
        Check(!character.IsVisible && !character.IsBehaviorTimerRunning, "hide command keeps app alive and pauses behavior");
        character.Show();
        bool linear = false, exit = false;
        var alternative = new RadialMenuWindow(character, () => linear = true, () => { }, center);
        alternative.Open(); await Task.Delay(100); Click(alternative, "Linear");
        Check(linear && !alternative.IsVisible, "linear menu handoff closes radial");
        var openingSettings = new RadialMenuWindow(character, () => { }, () => exit = true, center);
        openingSettings.Open(); await Task.Delay(100); Click(openingSettings, "Settings");
        Check(exit && !openingSettings.IsVisible, "settings dispatches dedicated callback");

        var vertical = new LinearMenuWindow(character, () => linear = true, () => exit = true, center);
        vertical.Open(); await Task.Delay(100);
        SavePreview(vertical, "DESKTOP_AGENT_LINEAR_PREVIEW");
        ((Button)vertical.FindName("FocusMode")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.Mode == CompanionMode.Focus && !vertical.IsVisible, "vertical focus action is connected");
        character.SetMode(CompanionMode.Normal);
        linear = false;
        var backToRing = new LinearMenuWindow(character, () => linear = true, () => { }, center);
        backToRing.Open(); await Task.Delay(100);
        ((Button)backToRing.FindName("Radial")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(linear && !backToRing.IsVisible, "vertical ring switch is connected");
        var verticalHide = new LinearMenuWindow(character, () => { }, () => { }, center);
        verticalHide.Open(); await Task.Delay(100);
        ((Button)verticalHide.FindName("HideCharacter")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!character.IsVisible && !verticalHide.IsVisible, "vertical hide is connected");
        character.Show();
        bool preferLinear = false;
        var settings = new SettingsWindow(character, () => preferLinear, value => preferLinear = value, () => exit = true);
        settings.Open(); await Task.Delay(100);
        SavePreview(settings, "DESKTOP_AGENT_SETTINGS_PREVIEW");
        ((Button)settings.FindName("LinearLayout")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(preferLinear, "settings changes menu layout preference");
        ((Button)settings.FindName("RadialLayout")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!preferLinear, "settings switches back to radial layout");
        ((Button)settings.FindName("WatchMode")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.Mode == CompanionMode.WatchTogether, "settings watch mode is connected");
        ((Button)settings.FindName("NormalMode")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.Mode == CompanionMode.Normal, "settings normal mode is connected");
        ((Button)settings.FindName("Quiet")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.DoNotDisturb, "settings do not disturb is connected");
        ((Button)settings.FindName("Quiet")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((Button)settings.FindName("Visibility")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!character.IsVisible, "settings hides character");
        ((Button)settings.FindName("Visibility")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.IsVisible, "settings restores character");
        ((Button)settings.FindName("Primary")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(character.IsVisible, "settings returns character to primary display");
        ((Button)settings.FindName("ExitApp")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(exit && !settings.IsVisible, "settings exit dispatches shutdown callback");

        // Exercise the actual character/tray controller handoff, not only menu callbacks.
        var tray = typeof(App).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(Application.Current)!;
        var showMenu = tray.GetType().GetMethod("ShowMenu")!;
        var oldCursor = Forms.Cursor.Position;
        try
        {
            Forms.Cursor.Position = center;
            showMenu.Invoke(tray, null);
            await Task.Delay(100);
            var liveRadial = (RadialMenuWindow)tray.GetType().GetField("radial", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Click(liveRadial, "Linear");
            await Task.Delay(100);
            var liveLinear = (LinearMenuWindow)tray.GetType().GetField("linear", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(liveLinear.IsVisible, "tray switches from radial to real vertical menu");
            ((Button)liveLinear.FindName("Settings")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(100);
            var liveSettings = (SettingsWindow)tray.GetType().GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(liveSettings.IsVisible, "vertical menu opens live settings");
            ((Button)liveSettings.FindName("RadialLayout")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            liveSettings.Close();
            showMenu.Invoke(tray, null);
            await Task.Delay(100);
            liveRadial = (RadialMenuWindow)tray.GetType().GetField("radial", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(liveRadial.IsVisible, "settings layout choice returns to radial menu");
            liveRadial.Close();
        }
        finally { Forms.Cursor.Position = oldCursor; }
    }

    private static void Click(RadialMenuWindow window, string name) =>
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void SavePreview(Window window, string variable)
    {
        var output = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(output)) return;
        var bitmap = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(output);
        encoder.Save(stream);
    }
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
}

