using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using System.Windows.Forms.Integration;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Notifications;
using DesktopAgent.Platform;
using DesktopAgent.Features.FileOrganization;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;
    private Features.Recording.RecordingWindow? recording;
    public string? RecordingRoot { get; set; }
    public StorageController Storage { get; }
    public LocalProvider WorkItems { get; }
    public App() : this(new StorageController()) { }
    public App(StorageController storage, LocalProvider? workItems = null)
    {
        Storage = storage;
        WorkItems = workItems ?? new LocalProvider();
    }
    private LocalProvider? workItems;
    private CalendarWindow? calendar;
    private CharacterWindow? character;
    private LocalNotificationService? notifications;
    private Features.Timer.PomodoroSession? timerSession;
    private bool characterHidden = true;
    private System.Action? updateTimerBadge;
    public string? TimerSettingsPath { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var mainCharacter = new CharacterWindow();
        character = mainCharacter;
        MainWindow = mainCharacter;
        mainCharacter.ConnectStorageFeedback(Storage.Feedback);
        var localWorkItems = WorkItems;
        workItems = localWorkItems;
        FeatureCatalog.ConfigureCalendar(() => OpenCalendar(mainCharacter));
        FeatureCatalog.ConfigureRecording(async () => {
            if (recording == null) {
                recording = new Features.Recording.RecordingWindow(new Features.Recording.RecordingStore(RecordingRoot ?? Features.Recording.RecordingStore.DefaultRoot));
                recording.Show(); await recording.InitializeAsync();
            } else { recording.Show(); recording.Activate(); }
        });
        tray = new TrayController(mainCharacter, RequestShutdown);
        var localNotifications = new LocalNotificationService(
            localWorkItems,
            localWorkItems,
            new CharacterNotificationPresenter(mainCharacter),
            () => mainCharacter.IsNotificationSuppressed || Volatile.Read(ref characterHidden));
        notifications = localNotifications;
        mainCharacter.NotificationSuppressionChanged += OnNotificationSuppressionChanged;
        mainCharacter.IsVisibleChanged += OnCharacterVisibilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        mainCharacter.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        mainCharacter.Show();
        localNotifications.Start();
        var store = new Features.Timer.TimerSettingsStore(TimerSettingsPath ?? Features.Timer.TimerSettingsStore.DefaultPath);
        var preferences = await store.LoadAsync();
        if (Dispatcher.HasShutdownStarted) return;
        timerSession = new Features.Timer.PomodoroSession(store: store, preferences: preferences,
            notify: text => mainCharacter.ShowNotification(text));
        updateTimerBadge = () => {
            bool focusActive = timerSession.Engine.IsActive;
            bool countdownActive = timerSession.Countdown.IsActive;
            long remaining = focusActive ? timerSession.Engine.RemainingMilliseconds : timerSession.Countdown.RemainingMilliseconds;
            long seconds = (long)System.Math.Ceiling(remaining / 1000d);
            bool paused = focusActive ? timerSession.Engine.State == Features.Timer.PomodoroState.Paused
                : timerSession.Countdown.State == Features.Timer.CountdownState.Paused;
            mainCharacter.SetTimerBadge(focusActive || countdownActive
                ? $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}" : null, paused);
        };
        timerSession.Engine.Updated += updateTimerBadge;
        timerSession.Countdown.Updated += updateTimerBadge;
        Common.Navigation.FeatureCatalog.OpenTimer = () => timerSession.ShowWindow();
        timerSession.GoBack = tray.ShowToolsMenu;
        if (System.Array.IndexOf(e.Args, "--timer-preview") >= 0)
        {
            timerSession.ShowWindow();
        }
    }

    private bool exitRequested;
    private async void RequestShutdown()
    {
        if (exitRequested) return;
        exitRequested = true;
        var enabledWindows = Windows.Cast<Window>().Where(w => w.IsEnabled).ToArray();
        foreach (var window in enabledWindows) window.IsEnabled = false;
        try { if (await Features.PersonalOrganizerWindow.FlushForShutdownAsync()) Shutdown(); }
        finally {
            foreach (var window in enabledWindows) if (window.IsVisible) window.IsEnabled = true;
            exitRequested = false;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (character is not null)
        {
            character.NotificationSuppressionChanged -= OnNotificationSuppressionChanged;
            character.IsVisibleChanged -= OnCharacterVisibilityChanged;
        }
        recording?.Shutdown();
        FeatureCatalog.ConfigureRecording(null);
        calendar?.Close();
        if (timerSession != null && updateTimerBadge != null) {
            timerSession.Engine.Updated -= updateTimerBadge;
            timerSession.Countdown.Updated -= updateTimerBadge;
        }
        timerSession?.Dispose();
        Common.Navigation.FeatureCatalog.OpenTimer = null;
        tray?.Dispose();
        try
        {
            if (notifications is not null)
                await notifications.DisposeAsync();
        }
        finally
        {
            Storage.Shutdown();
            base.OnExit(e);
        }
    }

    private void OnNotificationSuppressionChanged(object? sender, EventArgs e)
    {
        if (character is { IsNotificationSuppressed: false })
            notifications?.RequestImmediateCheck();
    }

    private void OnCharacterVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        bool hidden = !(bool)e.NewValue;
        Volatile.Write(ref characterHidden, hidden);
        if (!hidden) notifications?.RequestImmediateCheck();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            notifications?.RequestImmediateCheck();
    }

    private void OpenCalendar(CharacterWindow character)
    {
        if (calendar?.IsVisible == true)
        {
            calendar.Activate();
            return;
        }

        calendar = new CalendarWindow(workItems!, character);
        calendar.Closed += (_, _) => calendar = null;
        calendar.Open();
    }
}
