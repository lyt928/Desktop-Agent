using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DesktopAgent.Features.Timer;

internal static class CountdownTests
{
    public static async Task RunAsync()
    {
        long now = 0;
        var engine = new CountdownEngine(() => now);
        int completed = 0;
        engine.Completed += () => completed++;
        Check(!engine.Start(0) && !engine.Start(-1) && !engine.Start(360000), "invalid durations rejected");
        Check(engine.Start(1) && !engine.Start(2), "one second starts only once");
        now = 333; engine.Pause();
        Check(engine.RemainingMilliseconds == 667, "subsecond remainder kept");
        now += 1000000; engine.Advance(); engine.Pause();
        Check(engine.RemainingMilliseconds == 667 && !engine.Start(2), "pause holds time and blocks restart");
        engine.Resume(); engine.Resume();
        now += 666; engine.Advance();
        Check(engine.State == CountdownState.Running && engine.RemainingMilliseconds == 1, "no rounding on resume");
        now++; engine.Advance(); engine.Advance();
        Check(engine.State == CountdownState.Completed && completed == 1, "completion exactly once");
        Check(engine.Start(359999), "maximum duration accepted");
        now += 359999000; engine.Advance();
        Check(engine.State == CountdownState.Completed && completed == 2, "large elapsed jump completes");
        engine.Start(60); engine.Stop(); now += 60000; engine.Advance();
        Check(engine.State == CountdownState.Ready && completed == 2, "stop does not complete");
        engine.Start(1); now += 1000; engine.Pause(); engine.Resume();
        Check(engine.State == CountdownState.Completed && completed == 3, "late pause cannot revive completion");

        using var session = new PomodoroSession(new PomodoroEngine(() => now), new CountdownEngine(() => now));
        var options = new PomodoroOptions(1, 0, 0, false, 0);
        session.Engine.Start(options);
        Check(!session.Countdown.Start(5), "focus blocks countdown start");
        session.Engine.Pause();
        Check(!session.Countdown.Start(5), "paused focus blocks countdown start");
        session.Engine.Stop(); session.Countdown.Start(5);
        Check(!session.Engine.Start(options), "countdown blocks focus start");
        session.Countdown.Pause();
        Check(!session.Engine.Start(options), "paused countdown blocks focus start");
        session.Countdown.Stop();

        var window = session.ShowWindow();
        await Task.Delay(50);
        Click(window.GeneralTab);
        Click(window.TimerStart);
        Check(session.Countdown.State == CountdownState.Ready, "zero UI duration rejected");
        window.Seconds.Editor.Text = "5"; Click(window.TimerStart);
        Check(session.Countdown.IsActive && session.IsTicking && window.DisplayTime == "00:00:05" &&
            !window.Seconds.IsEnabled && !window.TimerReset.IsEnabled && !window.PomodoroTab.IsEnabled,
            "UI start commits and locks settings/reset/other tab");
        window.AddSeconds(60);
        Check(window.Seconds.Value == 5 && window.Minutes.Value == 0, "quick add cannot edit active timer");
        now += 1250; Click(window.TimerPauseResume);
        Check(session.Countdown.State == CountdownState.Paused && !session.IsTicking && window.DisplayTime == "00:00:04",
            "UI pause freezes countdown");
        TimerUiTests.Render(window, "countdown-paused.png");
        now += 10000; Click(window.TimerPauseResume);
        window.Close(); now += 1000;
        Check(ReferenceEquals(window, session.ShowWindow()) && window.DisplayTime == "00:00:03",
            "close/reopen keeps same countdown");
        TimerUiTests.Render(window, "countdown-running.png");
        now += 2750; session.Countdown.Advance();
        Check(session.Countdown.State == CountdownState.Completed && !session.IsTicking && window.DisplayTime == "00:00:00",
            "UI completion stops ticker");
        TimerUiTests.Render(window, "countdown-completed.png");
        Click(window.TimerStart);
        Check(session.Countdown.State == CountdownState.Running && window.DisplayTime == "00:00:05", "restart keeps configured duration");
        Click(window.TimerStop);
        Check(session.Countdown.State == CountdownState.Ready && window.DisplayTime == "00:00:05" && window.Seconds.IsEnabled,
            "stop returns to configured time");
        Click(window.TimerReset);
        Check(window.DisplayTime == "00:00:00" && window.Seconds.Value == 0, "reset clears configured time");
        Click(window.PomodoroTab); window.FocusMinutes.SetValue(1); Click(window.FocusStart);
        Check(session.Engine.IsActive && !session.Countdown.IsActive, "switch back can start focus");
        session.Dispose();
        Check(!session.IsTicking && !session.Countdown.Start(1) && !session.Engine.Start(options), "disposed session blocks starts");
        using var live = new PomodoroSession();
        live.Countdown.Start(1);
        await Task.Delay(1250);
        Check(live.Countdown.State == CountdownState.Completed && !live.IsTicking, "real one-second countdown completes");
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Countdown: " + message);
        Console.WriteLine("PASS: Countdown " + message);
    }
}
