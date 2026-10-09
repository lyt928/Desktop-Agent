using System;

namespace DesktopAgent.Features.Timer;

public enum PomodoroState { Ready, Running, Paused, Completed }
public enum PomodoroPhase { Focus, Break, LongBreak }
public sealed record PomodoroOptions(int FocusMinutes, int BreakMinutes, int ExtraRepeats,
    bool LongBreakEnabled, int LongBreakMinutes);

// UI-independent state machine; the clock is injectable for deterministic tests.
public sealed class PomodoroEngine
{
    private readonly Func<long> milliseconds;
    private long deadline;
    private long remaining;
    public PomodoroState State { get; private set; }
    public PomodoroPhase Phase { get; private set; }
    public PomodoroOptions Options { get; private set; } = new(0, 0, 0, true, 0);
    public int FocusNumber { get; private set; }
    public int CompletedFocusCount { get; private set; }
    public int TotalFocusCount => Options.ExtraRepeats + 1;
    public long RemainingMilliseconds => remaining;
    internal Func<bool>? StartAllowed { get; set; }
    public bool IsActive => State is PomodoroState.Running or PomodoroState.Paused;
    public event Action? Updated;
    public event Action? Completed;

    public PomodoroEngine(Func<long>? milliseconds = null) =>
        this.milliseconds = milliseconds ?? TimerClock.Milliseconds;

    public bool Start(PomodoroOptions options)
    {
        if (IsActive || StartAllowed?.Invoke() == false) return false;
        if (options.FocusMinutes is < 1 or > 5999 || options.BreakMinutes is < 0 or > 5999 ||
            options.LongBreakMinutes is < 0 or > 5999 || options.ExtraRepeats is < 0 or > 99)
            return false;
        Options = options;
        Phase = PomodoroPhase.Focus;
        FocusNumber = 1; CompletedFocusCount = 0;
        remaining = options.FocusMinutes * 60000L;
        deadline = milliseconds() + remaining;
        State = PomodoroState.Running;
        Updated?.Invoke();
        return true;
    }

    public void Advance()
    {
        if (State != PomodoroState.Running) return;
        long now = milliseconds();
        bool completed = false;
        // Keep deadlines anchored to prior deadlines, including delayed ticks/sleep.
        // At most 100 focus phases and their breaks can be crossed in one update.
        while (now >= deadline && State == PomodoroState.Running)
        {
            if (Phase == PomodoroPhase.Focus)
            {
                CompletedFocusCount++;
                if (FocusNumber == TotalFocusCount)
                {
                    if (Options.LongBreakEnabled && Options.LongBreakMinutes > 0)
                        Enter(PomodoroPhase.LongBreak, Options.LongBreakMinutes);
                    else Finish();
                }
                else if (Options.BreakMinutes > 0) Enter(PomodoroPhase.Break, Options.BreakMinutes);
                else { FocusNumber++; Enter(PomodoroPhase.Focus, Options.FocusMinutes); }
            }
            else if (Phase == PomodoroPhase.Break)
            {
                FocusNumber++; Enter(PomodoroPhase.Focus, Options.FocusMinutes);
            }
            else Finish();
        }
        remaining = State == PomodoroState.Running ? Math.Max(0, deadline - now) : 0;
        Updated?.Invoke();
        if (completed) Completed?.Invoke();
        void Finish() { State = PomodoroState.Completed; completed = true; }
    }

    private void Enter(PomodoroPhase phase, int minutes)
    {
        Phase = phase;
        deadline += minutes * 60000L;
    }

    public void Pause()
    {
        Advance();
        if (State != PomodoroState.Running) return;
        State = PomodoroState.Paused;
        Updated?.Invoke();
    }
    public void Resume()
    {
        if (State != PomodoroState.Paused) return;
        deadline = milliseconds() + remaining;
        State = PomodoroState.Running;
        Updated?.Invoke();
    }
    public void Stop()
    {
        State = PomodoroState.Ready; Phase = PomodoroPhase.Focus;
        remaining = 0; FocusNumber = 0; CompletedFocusCount = 0;
        Updated?.Invoke();
    }

}
