using System.Windows;
using System.Windows.Forms.Integration;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;
    private Features.Timer.PomodoroSession? timerSession;
    private System.Action? updateTimerBadge;
    public string? TimerSettingsPath { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var character = new CharacterWindow();
        MainWindow = character;
        character.Show();
        var store = new Features.Timer.TimerSettingsStore(TimerSettingsPath ?? Features.Timer.TimerSettingsStore.DefaultPath);
        var preferences = await store.LoadAsync();
        if (Dispatcher.HasShutdownStarted) return;
        timerSession = new Features.Timer.PomodoroSession(store: store, preferences: preferences,
            notify: text => character.ShowNotification(text));
        updateTimerBadge = () => {
            bool focusActive = timerSession.Engine.IsActive;
            bool countdownActive = timerSession.Countdown.IsActive;
            long remaining = focusActive ? timerSession.Engine.RemainingMilliseconds : timerSession.Countdown.RemainingMilliseconds;
            long seconds = (long)System.Math.Ceiling(remaining / 1000d);
            bool paused = focusActive ? timerSession.Engine.State == Features.Timer.PomodoroState.Paused
                : timerSession.Countdown.State == Features.Timer.CountdownState.Paused;
            character.SetTimerBadge(focusActive || countdownActive
                ? $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}" : null, paused);
        };
        timerSession.Engine.Updated += updateTimerBadge;
        timerSession.Countdown.Updated += updateTimerBadge;
        Common.Navigation.FeatureCatalog.OpenTimer = () => timerSession.ShowWindow();
        tray = new TrayController(character, Shutdown);
        timerSession.GoBack = tray.ShowToolsMenu;
        character.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        if (System.Array.IndexOf(e.Args, "--timer-preview") >= 0)
        {
            timerSession.ShowWindow();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (timerSession != null && updateTimerBadge != null) {
            timerSession.Engine.Updated -= updateTimerBadge;
            timerSession.Countdown.Updated -= updateTimerBadge;
        }
        timerSession?.Dispose();
        Common.Navigation.FeatureCatalog.OpenTimer = null;
        tray?.Dispose();
        base.OnExit(e);
    }
}
