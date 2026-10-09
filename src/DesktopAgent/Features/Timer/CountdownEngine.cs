using System;

namespace DesktopAgent.Features.Timer;

public enum CountdownState { Ready, Running, Paused, Completed }

public sealed class CountdownEngine
{
    private readonly Func<long> milliseconds;
    private long deadline;
    public CountdownState State { get; private set; }
    public long RemainingMilliseconds { get; private set; }
    public int DurationSeconds { get; private set; }
    internal Func<bool>? StartAllowed { get; set; }
    public bool IsActive => State is CountdownState.Running or CountdownState.Paused;
    public event Action? Updated;
    public event Action? Completed;

    public CountdownEngine(Func<long>? milliseconds = null) => this.milliseconds = milliseconds ?? TimerClock.Milliseconds;
    public bool Start(int seconds)
    {
        if (IsActive || StartAllowed?.Invoke() == false || seconds is < 1 or > 359999) return false;
        DurationSeconds = seconds;
        RemainingMilliseconds = seconds * 1000L;
        deadline = milliseconds() + RemainingMilliseconds;
        State = CountdownState.Running;
        Updated?.Invoke();
        return true;
    }
    public void Advance()
    {
        if (State != CountdownState.Running) return;
        RemainingMilliseconds = Math.Max(0, deadline - milliseconds());
        bool completed = RemainingMilliseconds == 0;
        if (completed) State = CountdownState.Completed;
        Updated?.Invoke();
        if (completed) Completed?.Invoke();
    }
    public void Pause()
    {
        Advance();
        if (State != CountdownState.Running) return;
        State = CountdownState.Paused;
        Updated?.Invoke();
    }
    public void Resume()
    {
        if (State != CountdownState.Paused) return;
        deadline = milliseconds() + RemainingMilliseconds;
        State = CountdownState.Running;
        Updated?.Invoke();
    }
    public void Stop()
    {
        State = CountdownState.Ready;
        RemainingMilliseconds = 0;
        Updated?.Invoke();
    }
}
