using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace DesktopAgent.Features.Timer;

// App lifetime owns execution. Closing/hiding the view must not cancel a session.
public sealed class PomodoroSession : IDisposable
{
    private readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private TimerWindow? window;
    private readonly TimerSettingsStore? store;
    private readonly Action<DesktopAgent.Common.Notifications.DuckNotice>? notify;
    private PomodoroState previousState;
    private PomodoroPhase previousPhase;
    private int previousFocus;
    private CountdownState previousCountdown;
    public TimerPreferences Preferences { get; private set; }
    public string? StorageError => store?.Error;
    public PomodoroEngine Engine { get; }
    public CountdownEngine Countdown { get; }
    public bool IsDisposed { get; private set; }
    public bool IsTicking => ticker.IsEnabled;

    public PomodoroSession(PomodoroEngine? engine = null, CountdownEngine? countdown = null,
        TimerSettingsStore? store = null, TimerPreferences? preferences = null, Action<DesktopAgent.Common.Notifications.DuckNotice>? notify = null)
    {
        Engine = engine ?? new PomodoroEngine();
        Countdown = countdown ?? new CountdownEngine();
        this.store = store; this.notify = notify;
        Preferences = (preferences ?? new TimerPreferences()).Normalize();
        Engine.StartAllowed = () => !IsDisposed && !Countdown.IsActive;
        Countdown.StartAllowed = () => !IsDisposed && !Engine.IsActive;
        ticker.Tick += Tick;
        Engine.Updated += SyncTicker;
        Countdown.Updated += SyncTicker;
        Engine.Updated += NotifyPomodoro;
        Countdown.Updated += NotifyCountdown;
    }
    public Task SavePreferencesAsync(TimerPreferences preferences)
    {
        preferences = preferences.Normalize();
        if (preferences == Preferences) return Task.CompletedTask;
        Preferences = preferences;
        return store?.SaveAsync(preferences) ?? Task.CompletedTask;
    }
    // Same moments as before; 7-7a draws them as an icon + time (the sentence stays for tooltip and screen readers).
    private void NotifyPomodoro()
    {
        DesktopAgent.Common.Notifications.DuckNotice? notice = null;
        var o = Engine.Options;
        if (Engine.State == PomodoroState.Completed && previousState != Engine.State)
            notice = Duck("party-popper", "accent-text", null, "포모도로 모두 완료");
        else if (Engine.State == PomodoroState.Running) {
            if (previousState is PomodoroState.Ready or PomodoroState.Completed)
                notice = Duck("timer", "accent-text", o.FocusMinutes, $"집중 시작 · {DesktopAgent.Common.Notifications.DuckNotice.Minutes(o.FocusMinutes)}");
            else if (Engine.Phase != previousPhase || Engine.FocusNumber != previousFocus)
                notice = Engine.Phase switch {
                    PomodoroPhase.Break => Duck("coffee", "accent-2-text", o.BreakMinutes, $"집중 끝 · 휴식 {DesktopAgent.Common.Notifications.DuckNotice.Minutes(o.BreakMinutes)}"),
                    PomodoroPhase.LongBreak => Duck("party-popper", "accent-text", o.LongBreakMinutes, $"집중 세트 완료 · 긴 휴식 {DesktopAgent.Common.Notifications.DuckNotice.Minutes(o.LongBreakMinutes)}"),
                    _ => Duck("timer", "accent-text", o.FocusMinutes, o.BreakMinutes == 0 ? "다음 집중 시작" : "휴식 끝 · 다음 집중 시작") };
        }
        previousState = Engine.State; previousPhase = Engine.Phase; previousFocus = Engine.FocusNumber;
        if (notice != null && !IsDisposed) notify?.Invoke(notice);
    }
    private static DesktopAgent.Common.Notifications.DuckNotice Duck(string icon, string color, int? minutes, string speech) =>
        new("timer", icon, color, minutes is int m ? [new(DesktopAgent.Common.Notifications.DuckNotice.Clock(m))] : [], speech,
            DesktopAgent.Common.Notifications.DuckNoticeTarget.Timer);
    private void NotifyCountdown()
    {
        bool completed = Countdown.State == CountdownState.Completed && previousCountdown != Countdown.State;
        previousCountdown = Countdown.State;
        if (completed && !IsDisposed)
            notify?.Invoke(new("timer", "timer", "accent-text", [], "타이머 끝", DesktopAgent.Common.Notifications.DuckNoticeTarget.Timer, "check", "success"));
    }
    public TimerWindow ShowWindow()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        window ??= new TimerWindow(this);
        window.Show(); window.Activate();
        return window;
    }
    internal async Task LoadCountdownDraftAsync(int seconds)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (seconds is < 1 or > 359999 || Engine.IsActive || Countdown.IsActive)
            throw new InvalidOperationException("진행 중인 타이머 종료 후 다시 · 시간 확인");
        var desired = Preferences with { CountdownSeconds = seconds };
        if (store is not null) await store.SaveAsync(desired);
        if (StorageError is not null) throw new System.IO.IOException(StorageError);
        Preferences = desired;
        if (Engine.IsActive || Countdown.IsActive) throw new InvalidOperationException("저장 중 타이머가 시작됨 · 종료 후 다시");
        var view = ShowWindow();
        view.ShowGeneral();
        view.Hours.SetValue(seconds / 3600); view.Minutes.SetValue(seconds / 60 % 60); view.Seconds.SetValue(seconds % 60);
    }
    private void Tick(object? sender, EventArgs e) { Engine.Advance(); Countdown.Advance(); }
    private void SyncTicker()
    {
        if (!IsDisposed && (Engine.State == PomodoroState.Running || Countdown.State == CountdownState.Running)) ticker.Start();
        else ticker.Stop();
    }
    public void Dispose()
    {
        StopForDisposal();
        store?.FlushAsync().GetAwaiter().GetResult();
    }
    internal async Task DisposeAsync()
    {
        StopForDisposal();
        if (store is not null) await store.FlushAsync();
    }
    private void StopForDisposal()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        ticker.Stop(); ticker.Tick -= Tick;
        Engine.Updated -= SyncTicker;
        Countdown.Updated -= SyncTicker;
        Engine.Updated -= NotifyPomodoro;
        Countdown.Updated -= NotifyCountdown;
        window?.Close(); window = null;
        Engine.Stop();
        Countdown.Stop();
    }
}
