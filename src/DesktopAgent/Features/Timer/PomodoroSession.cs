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
    private readonly Action<string>? notify;
    private PomodoroState previousState;
    private PomodoroPhase previousPhase;
    private int previousFocus;
    private CountdownState previousCountdown;
    public TimerPreferences Preferences { get; private set; }
    public string? StorageError => store?.Error;
    public Action? GoBack { get; set; }
    public PomodoroEngine Engine { get; }
    public CountdownEngine Countdown { get; }
    public bool IsDisposed { get; private set; }
    public bool IsTicking => ticker.IsEnabled;

    public PomodoroSession(PomodoroEngine? engine = null, CountdownEngine? countdown = null,
        TimerSettingsStore? store = null, TimerPreferences? preferences = null, Action<string>? notify = null)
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
    private void NotifyPomodoro()
    {
        string? text = null;
        if (Engine.State == PomodoroState.Completed && previousState != Engine.State)
            text = "포모도로를 모두 완료했습니다!";
        else if (Engine.State == PomodoroState.Running) {
            if (previousState is PomodoroState.Ready or PomodoroState.Completed)
                text = $"집중 시작! {Engine.Options.FocusMinutes}분 남았습니다.";
            else if (Engine.Phase != previousPhase || Engine.FocusNumber != previousFocus)
                text = Engine.Phase switch {
                    PomodoroPhase.Break => "집중 시간이 끝났습니다. 잠깐 쉬세요.",
                    PomodoroPhase.LongBreak => "집중 세트를 완료했습니다. 푹 쉬세요.",
                    _ => Engine.Options.BreakMinutes == 0 ? "다음 집중을 시작합니다." : "휴식 끝! 다음 집중을 시작합니다." };
        }
        previousState = Engine.State; previousPhase = Engine.Phase; previousFocus = Engine.FocusNumber;
        if (text != null && !IsDisposed) notify?.Invoke(text);
    }
    private void NotifyCountdown()
    {
        bool completed = Countdown.State == CountdownState.Completed && previousCountdown != Countdown.State;
        previousCountdown = Countdown.State;
        if (completed && !IsDisposed) notify?.Invoke("설정한 시간이 끝났습니다!");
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
            throw new InvalidOperationException("진행 중인 타이머를 먼저 멈추거나 유효한 시간을 선택하세요.");
        var desired = Preferences with { CountdownSeconds = seconds };
        if (store is not null) await store.SaveAsync(desired);
        if (StorageError is not null) throw new System.IO.IOException(StorageError);
        Preferences = desired;
        if (Engine.IsActive || Countdown.IsActive) throw new InvalidOperationException("설정 저장 중 타이머가 시작되었습니다. 진행 중인 타이머를 먼저 멈춰 주세요.");
        var view = ShowWindow();
        view.GeneralTab.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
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
