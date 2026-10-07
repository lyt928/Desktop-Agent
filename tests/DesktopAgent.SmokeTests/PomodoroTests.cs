using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopAgent.Features.Timer;

internal static class PomodoroTests
{
    public static async Task RunAsync()
    {
        long now = 0;
        var engine = new PomodoroEngine(() => now);
        int completions = 0;
        engine.Completed += () => completions++;
        var options = new PomodoroOptions(1, 1, 1, true, 2);
        Check(!engine.Start(options with { FocusMinutes = 0 }), "zero focus rejected");
        Check(!engine.Start(options with { ExtraRepeats = 100 }), "repeat range enforced");
        Check(engine.Start(options), "start accepted");
        Check(!engine.Start(options), "duplicate start rejected");
        now = 60000; engine.Advance();
        Check(engine.Phase == PomodoroPhase.Break && engine.CompletedFocusCount == 1, "focus to break");
        now = 120000; engine.Advance();
        Check(engine.Phase == PomodoroPhase.Focus && engine.FocusNumber == 2, "break to next focus");
        now = 180000; engine.Advance();
        Check(engine.Phase == PomodoroPhase.LongBreak && engine.RemainingMilliseconds == 120000,
            "last focus goes directly to long break");
        now = 300000; engine.Advance(); engine.Advance();
        Check(engine.State == PomodoroState.Completed && completions == 1, "complete exactly once");

        engine.Start(options with { ExtraRepeats = 0, LongBreakEnabled = false });
        now += 1234; engine.Pause();
        Check(engine.State == PomodoroState.Paused && engine.RemainingMilliseconds == 58766, "pause keeps subsecond remainder");
        Check(!engine.Start(options), "paused session blocks duplicate start");
        now += 999999; engine.Advance(); engine.Pause();
        Check(engine.RemainingMilliseconds == 58766, "paused clock does not elapse");
        engine.Resume(); engine.Resume();
        now += 58765; engine.Advance();
        Check(engine.State == PomodoroState.Running && engine.RemainingMilliseconds == 1, "resume does not round or double subtract");
        now++; engine.Advance();
        Check(engine.State == PomodoroState.Completed && engine.CompletedFocusCount == 1 && completions == 2,
            "zero repeats and long break OFF finishes after one focus");

        engine.Start(options with { ExtraRepeats = 0, LongBreakMinutes = 0 });
        now += 60000; engine.Advance();
        Check(engine.State == PomodoroState.Completed, "zero long break skipped");
        engine.Start(options with { ExtraRepeats = 99, BreakMinutes = 0, LongBreakEnabled = false });
        now += 5999999; engine.Advance();
        Check(engine.FocusNumber == 100 && engine.CompletedFocusCount == 99 && engine.RemainingMilliseconds == 1,
            "large clock jump catches up without drift and skips zero breaks");
        now++; engine.Advance();
        Check(engine.State == PomodoroState.Completed && engine.CompletedFocusCount == 100, "maximum repeat batch finishes");
        int previousCompletions = completions;
        engine.Start(options); engine.Stop(); now += 999999; engine.Advance();
        Check(engine.State == PomodoroState.Ready && completions == previousCompletions, "stop is not completion");
        engine.Start(options); now += 999999; engine.Pause();
        Check(engine.State == PomodoroState.Completed, "pause after deadline cannot revive completed session");

        using var session = new PomodoroSession(new PomodoroEngine(() => now));
        var window = session.ShowWindow();
        await Task.Delay(50);
        Click(window.FocusStart);
        Check(session.Engine.State == PomodoroState.Ready, "UI zero focus does not start");
        window.FocusMinutes.Editor.Text = "1";
        window.LongBreakEnabled.IsChecked = false;
        Click(window.FocusStart);
        Check(session.Engine.State == PomodoroState.Running && session.IsTicking && !window.FocusMinutes.IsEnabled &&
            !window.GeneralTab.IsEnabled && window.DisplayTime == "00:01:00", "UI start commits input and locks settings");
        Click(window.PauseResume);
        Check(session.Engine.State == PomodoroState.Paused && !session.IsTicking, "UI pause stops ticker");
        Click(window.PauseResume);
        now += 1500; session.Engine.Advance();
        Check(window.DisplayTime == "00:00:59", "display rounds remaining time upwards");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Check(!window.IsVisible && session.Engine.State == PomodoroState.Running && session.IsTicking,
            "closing view keeps execution alive");
        now += 1500;
        var reopened = session.ShowWindow();
        Check(ReferenceEquals(window, reopened) && window.DisplayTime == "00:00:57", "reopen uses same window and session");
        TimerUiTests.Render(window, "pomodoro-running.png");
        now += 57000; session.Engine.Advance();
        Check(session.Engine.State == PomodoroState.Completed && !session.IsTicking && window.DisplayTime == "00:00:00",
            "completion updates view and stops ticker");
        TimerUiTests.Render(window, "pomodoro-completed.png");
        Click(window.FocusStart);
        Check(session.Engine.State == PomodoroState.Running && window.FocusMinutes.Value == 1, "restart preserves settings");
        Click(window.StopSession);
        Check(session.Engine.State == PomodoroState.Ready && window.FocusMinutes.IsEnabled && window.DisplayTime == "00:01:00",
            "UI stop returns to configuration");
        session.Dispose();
        Check(!session.IsTicking && !window.IsVisible, "dispose closes window and stops ticker");
        using var realSession = new PomodoroSession();
        realSession.Engine.Start(options);
        await Task.Delay(250);
        Check(realSession.Engine.RemainingMilliseconds < 60000 && realSession.Engine.RemainingMilliseconds > 0,
            "native Windows clock advances through the actual dispatcher");
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Pomodoro: " + message);
        Console.WriteLine("PASS: Pomodoro " + message);
    }
}
