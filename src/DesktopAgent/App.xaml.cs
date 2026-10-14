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
    public string NewsDataPath { get; set; } = Features.News.NewsStore.DefaultPath;
    public System.Func<System.Threading.Tasks.Task<string?>>? NewsKeyReader { get; set; }
    private Features.News.NewsService? news;
    private Features.News.NewsWindow? newsWindow;
    private readonly System.Windows.Threading.DispatcherTimer newsTimer = new() { Interval = System.TimeSpan.FromMinutes(1) };

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var character = new CharacterWindow();
        MainWindow = character;
        character.Show();
        news = new Features.News.NewsService(new Features.News.NewsStore(NewsDataPath), new Features.News.GNewsClient(), NewsKeyReader,
            notify: text => character.ShowNotification(text));
        Common.Navigation.FeatureCatalog.ConfigureNews(() => {
            if (newsWindow is null) {
                newsWindow = new Features.News.NewsWindow(news);
                newsWindow.Closed += (_, _) => newsWindow = null;
            }
            newsWindow.Show(); newsWindow.Activate();
            _ = news.RefreshAsync();
        });
        newsTimer.Tick += async (_, _) => { if (news is not null) await news.TickAsync(); };
        newsTimer.Start();
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _ = news.RefreshAsync();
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

    protected override async void OnExit(ExitEventArgs e)
    {
        newsTimer.Stop(); newsWindow?.Close(); Common.Navigation.FeatureCatalog.ConfigureNews(null);
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (news is not null) await news.DisposeAsync();
        if (timerSession != null && updateTimerBadge != null) {
            timerSession.Engine.Updated -= updateTimerBadge;
            timerSession.Countdown.Updated -= updateTimerBadge;
        }
        timerSession?.Dispose();
        Common.Navigation.FeatureCatalog.OpenTimer = null;
        tray?.Dispose();
        base.OnExit(e);
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Dispatcher.BeginInvoke(new System.Action(async () => { if (news is not null) await news.TickAsync(); }));
    }
}
