using System;
using System.IO;
using System.Reflection;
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
        var characterHandle = new WindowInteropHelper(character).Handle;

        foreach (var command in new[] { "Quiet", "HideCharacter", "Linear", "Settings" })
        {
            int linearCalls = 0, settingsCalls = 0, closedCalls = 0;
            var menu = new RadialMenuWindow(character, () => linearCalls++, () => settingsCalls++, center);
            bool deactivatedDuringClose = false;
            menu.Closing += (_, _) =>
            {
                deactivatedDuringClose = true;
                typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(menu, new object[] { EventArgs.Empty });
            };
            menu.Closed += (_, _) => closedCalls++;
            menu.Open();
            await Task.Delay(100);
            Check(!character.IsVisible && !IsWindowVisible(characterHandle),
                "radial shows only the menu duck while open");
            Check(menu.FindName("NormalMode") is null, "radial has no separate default button");
            Click(menu, command);
            Check(deactivatedDuringClose && closedCalls == 1 && !menu.IsVisible,
                command + " closes once despite deactivation");
            Check(linearCalls == (command == "Linear" ? 1 : 0) &&
                settingsCalls == (command == "Settings" ? 1 : 0),
                command + " dispatches only its own callback");
            Check(character.IsVisible == (command != "HideCharacter"),
                command + " restores or intentionally hides the original duck");
            if (character.DoNotDisturb) character.ToggleDoNotDisturb();
            character.Show();
        }

        var watch = new RadialMenuWindow(character, () => { }, () => { }, center);
        watch.Open(); await Task.Delay(100); Click(watch, "WatchMode");
        Check(character.Mode == CompanionMode.WatchTogether && character.IsDotBubbleVisible,
            "watch enters mode and shows its one-time bubble");
        await Task.Delay(2200);
        Check(!character.IsDotBubbleVisible, "watch bubble ends");
        var watchOff = new RadialMenuWindow(character, () => { }, () => { }, center);
        watchOff.Open(); await Task.Delay(100); Click(watchOff, "WatchMode");
        Check(character.Mode == CompanionMode.Normal && character.IsBehaviorTimerRunning,
            "pressing active watch again returns to default state");
        var focus = new RadialMenuWindow(character, () => { }, () => { }, center);
        focus.Open(); await Task.Delay(100); Click(focus, "FocusMode");
        Check(character.Mode == CompanionMode.Focus && !character.IsBehaviorTimerRunning,
            "focus stops roaming");
        var focusOff = new RadialMenuWindow(character, () => { }, () => { }, center);
        focusOff.Open(); await Task.Delay(100); Click(focusOff, "FocusMode");
        Check(character.Mode == CompanionMode.Normal && character.IsBehaviorTimerRunning,
            "pressing active focus again returns to default state");

        foreach (var point in new[] { new System.Drawing.Point(work.Left, work.Top),
            new System.Drawing.Point(work.Right - 1, work.Top),
            new System.Drawing.Point(work.Left, work.Bottom - 1),
            new System.Drawing.Point(work.Right - 1, work.Bottom - 1) })
        {
            var menu = new RadialMenuWindow(character, () => throw new Exception("Unexpected fallback"), () => { }, point);
            menu.Open(); await Task.Delay(100);
            GetWindowRect(new WindowInteropHelper(menu).Handle, out var rect);
            Check(rect.Left >= work.Left && rect.Top >= work.Top &&
                rect.Right <= work.Right && rect.Bottom <= work.Bottom,
                "radial fits work area at " + point);
            menu.Close();
            Check(character.IsVisible && character.IsBehaviorTimerRunning,
                "dismissal restores original duck and behavior");
        }

        var preview = new RadialMenuWindow(character, () => { }, () => { }, center);
        preview.Open(); await Task.Delay(100);
        var bitmap = new RenderTargetBitmap(520, 416, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(preview);
        var pixels = new byte[520 * 416 * 4];
        bitmap.CopyPixels(pixels, 520 * 4, 0);
        Check(pixels[3] == 0 && pixels[((350 * 520) + 500) * 4 + 3] == 0 &&
            pixels[((140 * 520) + 200) * 4 + 3] == 0,
            "three-sector radial keeps outer area and open center transparent");
        var previewOutput = Environment.GetEnvironmentVariable("DESKTOP_AGENT_MENU_PREVIEW");
        if (!string.IsNullOrEmpty(previewOutput))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(previewOutput);
            encoder.Save(stream);
        }
        preview.Close();
        var escape = new RadialMenuWindow(character, () => { }, () => { }, center);
        escape.Open(); await Task.Delay(100);
        escape.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(escape), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(!escape.IsVisible && character.IsVisible, "Esc closes menu and restores duck");
        var outside = new RadialMenuWindow(character, () => { }, () => { }, center);
        outside.Open(); await Task.Delay(100);
        var other = new Window { Width = 100, Height = 100, ShowInTaskbar = false };
        other.Show(); other.Activate(); await Task.Delay(100);
        Check(!outside.IsVisible && character.IsVisible, "outside activation closes menu and restores duck");
        other.Close();

        var vertical = new LinearMenuWindow(character, () => { }, () => { }, center);
        vertical.Open(); await Task.Delay(100);
        Check(vertical.FindName("NormalMode") is null, "vertical menu has no separate default button");
        SavePreview(vertical, "DESKTOP_AGENT_LINEAR_PREVIEW");
        Click(vertical, "FocusMode");
        Check(character.Mode == CompanionMode.Focus, "vertical focus is connected");
        var verticalOff = new LinearMenuWindow(character, () => { }, () => { }, center);
        verticalOff.Open(); await Task.Delay(100); Click(verticalOff, "FocusMode");
        Check(character.Mode == CompanionMode.Normal, "vertical focus toggles off");
        var verticalHide = new LinearMenuWindow(character, () => { }, () => { }, center);
        verticalHide.Open(); await Task.Delay(100); Click(verticalHide, "HideCharacter");
        Check(!character.IsVisible, "vertical hide is connected");
        character.Show();

        bool exit = false;
        var settings = new SettingsWindow(character, () => exit = true);
        settings.Open(); await Task.Delay(100);
        SavePreview(settings, "DESKTOP_AGENT_SETTINGS_PREVIEW");
        Check(settings.Title == "설정" && settings.FindName("LinearLayout") is null &&
            settings.FindName("RadialLayout") is null && settings.FindName("NormalMode") is null,
            "PDF settings title and structure replace previous layout controls");
        foreach (var name in new[] { "FeatureA", "FeatureB", "FeatureC", "FeatureExtra1",
            "FeatureExtra2", "FeatureAI1", "FeatureAI2", "MoreFeatures",
            "WorkSpeed", "RoamingOff", "OtherBehavior" })
        {
            Check(settings.FindName(name) is Button, name + " development control exists");
            Click(settings, name);
            Check(((TextBlock)settings.FindName("DevelopmentStatus")).Text.Contains("개발 중") &&
                character.Mode == CompanionMode.Normal && !character.DoNotDisturb,
                name + " reports development without changing behavior");
        }
        Click(settings, "Quiet");
        Check(character.DoNotDisturb, "settings do not disturb is connected");
        Click(settings, "Quiet");
        Check(!character.DoNotDisturb, "settings do not disturb toggles off");
        Click(settings, "ExitApp");
        Check(exit && !settings.IsVisible, "settings exit dispatches shutdown callback");
        var closeSettings = new SettingsWindow(character, () => { });
        closeSettings.Open(); await Task.Delay(100); Click(closeSettings, "CloseSettings");
        Check(!closeSettings.IsVisible && character.IsBehaviorTimerRunning, "settings X closes without exiting");

        // Exercise actual tray handoff between the menu surfaces.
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
            Check(liveRadial.IsVisible && !character.IsVisible,
                "tray opens one-duck radial");
            Click(liveRadial, "Linear");
            await Task.Delay(100);
            var liveLinear = (LinearMenuWindow)tray.GetType().GetField("linear", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(liveLinear.IsVisible && character.IsVisible, "tray switches to vertical and restores duck");
            Click(liveLinear, "Settings");
            await Task.Delay(100);
            var liveSettings = (SettingsWindow)tray.GetType().GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(liveSettings.IsVisible, "vertical opens PDF-layout settings");
            liveSettings.Close();
            showMenu.Invoke(tray, null);
            await Task.Delay(100);
            var repeatLinear = (LinearMenuWindow)tray.GetType().GetField("linear", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tray)!;
            Check(repeatLinear.IsVisible, "vertical preference remains in menu switch");
            repeatLinear.Close();
        }
        finally { Forms.Cursor.Position = oldCursor; }
    }

    private static void Click(Window window, string name) =>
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
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rect);
}
