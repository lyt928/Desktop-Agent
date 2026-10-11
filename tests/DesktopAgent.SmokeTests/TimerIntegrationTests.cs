using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Features.Timer;
using Forms = System.Windows.Forms;

internal static class TimerIntegrationTests
{
    public static async Task RunAsync(CharacterWindow character)
    {
        var directory = Path.Combine(Path.GetTempPath(), "DesktopAgent.TimerTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        var store = new TimerSettingsStore(path);
        Check(await store.LoadAsync() == new TimerPreferences(), "missing settings starts at zero");
        var settings = new TimerPreferences(125, 5, 3, false, 75, 3661);
        await store.SaveAsync(settings);
        Check(await store.LoadAsync() == settings, "all settings round trip including OFF duration");
        var oldSave = store.SaveAsync(settings with { CountdownSeconds = 10 });
        var newSave = store.SaveAsync(settings with { CountdownSeconds = 20 });
        await Task.WhenAll(oldSave, newSave);
        Check((await store.LoadAsync()).CountdownSeconds == 20, "latest queued save wins");
        await File.WriteAllTextAsync(path, "{broken");
        Check(await store.LoadAsync() == new TimerPreferences() && store.Error != null, "corrupt settings fall back with warning");
        await store.SaveAsync(settings with { FocusMinutes = -1, CountdownSeconds = int.MaxValue });
        var bounded = await store.LoadAsync();
        Check(bounded.FocusMinutes == 0 && bounded.CountdownSeconds == 359999, "stored ranges normalized");
        var blocked = new TimerSettingsStore(Path.Combine(path, "cannot-write.json"));
        await blocked.SaveAsync(settings);
        Check(blocked.Error != null, "write failure reported without crashing");

        using (var session = new PomodoroSession(store: store, preferences: settings)) {
            var view = session.ShowWindow();
            Check(view.FocusHours.Value == 2 && view.FocusMinutes.Value == 5 && view.LongMinutes.Value == 15 &&
                !view.LongMinutes.IsEnabled && view.Seconds.Value == 1, "saved settings hydrate both tabs");
            view.FocusMinutes.Editor.Text = "7";
            view.Close();
            await store.FlushAsync();
            Check((await store.LoadAsync()).FocusMinutes == 127, "close commits active edit before saving");
        }
        using (var restarted = new PomodoroSession(store: store, preferences: await store.LoadAsync())) {
            Check(restarted.Engine.State == PomodoroState.Ready && restarted.Countdown.State == CountdownState.Ready &&
                !restarted.IsTicking, "restart restores settings without starting clocks");
        }

        long now = 0;
        var notices = new List<string>();
        using (var session = new PomodoroSession(new PomodoroEngine(() => now), new CountdownEngine(() => now), notify: notices.Add)) {
            session.Engine.Start(new PomodoroOptions(1, 1, 1, true, 1));
            now = 60000; session.Engine.Advance();
            now = 120000; session.Engine.Advance();
            now = 180000; session.Engine.Advance();
            now = 240000; session.Engine.Advance(); session.Engine.Advance();
            Check(notices.Count == 5 && notices[0].Contains("집중 시작") && notices[1].Contains("잠깐 쉬세요") &&
                notices[2].Contains("휴식 끝") && notices[3].Contains("푹 쉬세요") && notices[4].Contains("모두 완료"),
                "one notice per actual focus/break/long-break/completion transition");
            session.Engine.Start(new PomodoroOptions(1, 0, 0, false, 0));
            int count = notices.Count;
            session.Engine.Pause(); session.Engine.Resume(); session.Engine.Stop();
            Check(notices.Count == count, "pause/resume/cancel do not fake completion");
            session.Countdown.Start(1); now += 1000; session.Countdown.Advance(); session.Countdown.Advance();
            Check(notices.Count == count + 1 && notices[^1].Contains("설정한 시간"), "countdown notification once");
        }

        character.Show(); character.SetMenuOpen(false); character.SetMode(CompanionMode.Focus);
        if (character.DoNotDisturb) character.ToggleDoNotDisturb();
        var foreground = GetForegroundWindow();
        Check(character.ShowNotification("집중 시간이 끝났습니다. 잠깐 쉬세요."), "character displays text bubble");
        await Task.Delay(100);
        Check(character.IsNotificationVisible && GetForegroundWindow() == foreground, "notification does not steal focus");
        var popup = (Popup)character.FindName("NotificationBubble");
        var handle = ((HwndSource)PresentationSource.FromVisual(popup.Child)).Handle;
        long style = GetWindowLongPtr(handle, -20).ToInt64();
        Check((style & 0x08000020) == 0x08000020, "notification native window is passive and click-through");
        Render((FrameworkElement)popup.Child, "timer-notification.png");
        character.ToggleDoNotDisturb();
        Check(!character.IsNotificationVisible && !character.ShowNotification("숨겨야 함"), "DND suppresses notices");
        character.ToggleDoNotDisturb(); character.SetMenuOpen(true);
        Check(!character.ShowNotification("숨겨야 함"), "open menu suppresses notices");
        character.SetMenuOpen(false); character.Hide();
        Check(!character.ShowNotification("숨겨야 함"), "hidden character suppresses notices");
        character.Show(); character.ShowNotification("설정한 시간이 끝났습니다!");
        await Task.Delay(5200);
        Check(!character.IsNotificationVisible, "text bubble expires using existing bubble timer");
        character.SetMode(CompanionMode.Normal);

        var feature = FeatureCatalog.Groups.Single(g => g.Id == "Tools").Entries.Single(e => e.Id == "Timer");
        Check(feature.CanOpen && feature.Label == "포모도로 & 타이머", "catalog exposes real timer");
        var work = Forms.Screen.PrimaryScreen!.WorkingArea;
        var anchor = new System.Drawing.Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
        var radial = new RadialMenuWindow(character, () => { }, () => { }, anchor);
        radial.Open(); await Task.Delay(50);
        Click((Button)radial.FindName("Category_Tools")); Click((Button)radial.FindName("Feature_Timer"));
        var timerView = Application.Current.Windows.OfType<TimerWindow>().Single(w => w.IsVisible);
        Check((GetWindowLongPtr(new WindowInteropHelper(timerView).Handle, -16).ToInt64() & 0x00C00000) == 0 &&
            !timerView.ShowInTaskbar, "timer panel has no native caption or taskbar entry");
        Check(!radial.IsVisible && timerView.IsVisible, "radial timer entry opens real window");
        feature.Open!();
        Check(Application.Current.Windows.OfType<TimerWindow>().Count(w => w.IsVisible) == 1, "repeated menu open uses single view");
        Click(timerView.BackButton);
        await Task.Delay(50);
        var backMenu = Application.Current.Windows.OfType<GlassMenuWindow>().Single(w => w.IsVisible);
        await GlassMenuTests.WaitReady(backMenu);
        Check(await backMenu.EvaluateScriptAsync("document.querySelector('[data-id=Timer]')!==null") == "true", "back returns to glass tools menu");
        await backMenu.EvaluateScriptAsync("document.querySelector('[data-id=Timer]').click()");
        await Task.Delay(150);
        Check(timerView.IsVisible && !backMenu.IsVisible, "linear entry reopens same timer");
        timerView.Close();
        var tray = typeof(App).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Application.Current)!;
        var trayMenu = (Forms.ContextMenuStrip)tray.GetType().GetField("menu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
        ((Forms.ToolStripMenuItem)trayMenu.Items["Category_Tools"]!).DropDownItems["Feature_Timer"]!.PerformClick();
        Check(timerView.IsVisible, "tray entry opens timer");
        TimerUiTests.Render(timerView, "timer-final-pomodoro.png");
        Click(timerView.GeneralTab); TimerUiTests.Render(timerView, "timer-final-countdown.png");
        character.SetMode(CompanionMode.Focus);
        timerView.Seconds.SetValue(10); Click(timerView.TimerStart);
        Check(character.IsTimerBadgeVisible && character.TimerBadgeTime == "00:00:10", "duck badge shows countdown");
        timerView.Close();
        await Task.Delay(1150);
        Check(character.IsTimerBadgeVisible && character.TimerBadgeTime != "00:00:10", "duck badge ticks with panel hidden");
        var badge = (Popup)character.FindName("TimerBadge");
        var badgeChild = (FrameworkElement)badge.Child;
        var badgeHandle = ((HwndSource)PresentationSource.FromVisual(badgeChild)).Handle;
        Check((GetWindowLongPtr(badgeHandle, -20).ToInt64() & 0x08000020) == 0x08000020,
            "badge is passive and click-through");
        var bottom = character.PointToScreen(new Point(0, character.ActualHeight));
        Check(badgeChild.PointToScreen(new Point()).Y >= bottom.Y, "badge fits below duck near screen edge");
        RenderDuckBadge(character, badgeChild);
        feature.Open!(); Click(timerView.TimerPauseResume);
        string pausedTime = character.TimerBadgeTime;
        await Task.Delay(250);
        Check(character.TimerBadgeTime == pausedTime, "paused badge keeps exact display");
        character.Hide(); Check(!character.IsTimerBadgeVisible, "badge hides with duck");
        character.Show(); await Task.Delay(50);
        Check(character.IsTimerBadgeVisible && character.TimerBadgeTime == pausedTime, "badge restores with duck");
        character.SetMenuOpen(true); Check(!character.IsTimerBadgeVisible, "menu hides badge");
        character.SetMenuOpen(false);
        character.ToggleDoNotDisturb(); Check(!character.IsTimerBadgeVisible, "DND hides badge");
        character.ToggleDoNotDisturb();
        Click(timerView.TimerPauseResume); Click(timerView.TimerStop);
        Check(!character.IsTimerBadgeVisible, "stop clears badge");
        Click(timerView.PomodoroTab); timerView.FocusMinutes.SetValue(1); Click(timerView.FocusStart);
        Check(character.IsTimerBadgeVisible && character.TimerBadgeTime == "00:01:00", "duck badge also shows focus time");
        Click(timerView.StopSession); Click(timerView.GeneralTab);
        // Actual app wiring: completion reaches the character, not just a test callback.
        timerView.Seconds.SetValue(1); Click(timerView.TimerStart);
        await Task.Delay(1250);
        Check(character.IsNotificationVisible && character.NotificationMessage == "설정한 시간이 끝났습니다!",
            "actual app countdown completion reaches character");
        Check(!character.IsTimerBadgeVisible, "completion clears badge");
        timerView.Close();
        character.SetMenuOpen(true); character.SetMenuOpen(false);
        character.SetMode(CompanionMode.Normal);
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool passed, string message) {
        if (!passed) throw new InvalidOperationException("Timer integration: " + message);
        Console.WriteLine("PASS: Timer integration " + message);
    }
    private static void Render(FrameworkElement element, string name) {
        element.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name)); encoder.Save(file);
    }
    private static void RenderDuckBadge(CharacterWindow character, FrameworkElement badge) {
        var canvas = new DrawingVisual();
        using (var drawing = canvas.RenderOpen()) {
            drawing.DrawRectangle(new VisualBrush(character), null, new Rect(0, 0, 96, 96));
            drawing.DrawRectangle(new VisualBrush(badge), null,
                new Rect((96 - badge.ActualWidth) / 2, 98, badge.ActualWidth, badge.ActualHeight));
        }
        var image = new RenderTargetBitmap(96, 124, 96, 96, PixelFormats.Pbgra32);
        image.Render(canvas); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, "duck-timer-badge.png")); encoder.Save(file);
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
}
