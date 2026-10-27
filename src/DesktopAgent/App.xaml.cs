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
using DesktopAgent.Features.ResourceMonitoring;
using DesktopAgent.Features.Notifications;
using DesktopAgent.Platform;
using DesktopAgent.Features.FileOrganization;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;
    public string? ThemeSettingsPath { get; set; }
    public string? MenuProfilePath { get; set; }
    public string? StorageWebProfilePath { get; set; }
    private Features.Recording.RecordingWindow? recording;
    public string? RecordingRoot { get; set; }
    public string ChatRoot { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DesktopAgent","chat-mock");
    private Features.Chat.ChatWindow? chat;
    private Features.ScheduleAutomation.ScheduleReviewWindow? scheduleReview;
    private Features.ScheduleAutomation.ScheduleRegistration? scheduleRegistration;
    private Features.Chat.LocalTaskService? chatTools;
    private Features.Chat.ChatAiConnection? chatAi;
    private readonly System.Windows.Threading.DispatcherTimer chatCleanup = new() { Interval=TimeSpan.FromDays(1) };
    public StorageController Storage { get; }
    public LocalProvider WorkItems { get; }
    public App() : this(new StorageController()) { }
    public App(StorageController storage, LocalProvider? workItems = null)
    {
        Appearance.AppTheme.Install(this);
        Storage = storage;
        WorkItems = workItems ?? new LocalProvider();
    }
    private LocalProvider? workItems;
    private CalendarWindow? calendar;
    private ResourceMonitorSession? resourceMonitor;
    private ResourceMonitorWindow? resourceMonitorWindow;
    private CharacterWindow? character;
    private LocalNotificationService? notifications;
    private Features.Timer.PomodoroSession? timerSession;
    private bool characterHidden = true;
    private System.Action? updateTimerBadge;
    public string? TimerSettingsPath { get; set; }
    public string NewsDataPath { get; set; } = Features.News.NewsStore.DefaultPath;
    public System.Func<System.Threading.Tasks.Task<string?>>? NewsKeyReader { get; set; }
    private Features.News.NewsService? news;
    private Features.News.NewsWindow? newsWindow;
    private readonly System.Windows.Threading.DispatcherTimer newsTimer = new() { Interval = System.TimeSpan.FromMinutes(1) };
    public string WeatherDataPath {get;set;}=Features.Weather.WeatherStore.DefaultPath;
    public System.Func<System.Threading.Tasks.Task<string>>? WeatherKeyReader {get;set;}
    private Features.Weather.WeatherService? weather;
    private Features.Weather.WeatherForecastWindow? weatherWindow;
    private readonly System.Windows.Threading.DispatcherTimer weatherTimer=new(){Interval=TimeSpan.FromMinutes(1)};

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        await Appearance.AppTheme.LoadAsync(ThemeSettingsPath ?? Appearance.AppTheme.DefaultPath);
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
        resourceMonitor = new ResourceMonitorSession(
            new ResourceSampleStore(),
            new ResourceMonitorSettingsStore(),
            message =>
            {
                bool shown = false;
                if (mainCharacter.Dispatcher.HasShutdownStarted) return false;
                mainCharacter.Dispatcher.Invoke(() =>
                {
                    if (mainCharacter.IsVisible && !mainCharacter.IsNotificationSuppressed)
                        shown = mainCharacter.ShowNotification(message);
                });
                return shown;
            });
        FeatureCatalog.ConfigureResources(OpenResourceMonitor);
        FeatureCatalog.ConfigureChat(OpenChat);
        chatCleanup.Tick += async (_,_)=>await MaintainChatAsync();
        chatCleanup.Start();
        _ = MaintainChatAsync();
        FeatureCatalog.ConfigureRecording(async () => {
            if (recording == null) {
                var recordingStore = new Features.Recording.RecordingStore(RecordingRoot ?? Features.Recording.RecordingStore.DefaultRoot);
                recording = new Features.Recording.RecordingWindow(recordingStore,processor:new Features.Recording.RecordingProcessor(recordingStore,
                    (request,stop)=>(chatAi??=new Features.Chat.ChatAiConnection()).SendRecordingAsync(request,stop)));
                recording.ScheduleRequested = async input => { OpenChat(); var target = chat!; await target.ImportScheduleAsync(input); };
                recording.Show(); await recording.InitializeAsync();
            } else { recording.Show(); recording.Activate(); }
        });
        news = new Features.News.NewsService(new Features.News.NewsStore(NewsDataPath), new Features.News.GNewsClient(), NewsKeyReader,
            notify: text => mainCharacter.ShowNotification(text));
        Common.Navigation.FeatureCatalog.ConfigureNews(() => {
            if (newsWindow is null) {
                newsWindow = new Features.News.NewsWindow(news);
                newsWindow.Closed += (_, _) => newsWindow = null;
            }
            newsWindow.Show(); newsWindow.Activate();
            _ = news.RefreshAsync();
        });
        weather=new Features.Weather.WeatherService(new Features.Weather.WeatherStore(WeatherDataPath),new Features.Weather.KmaWeatherClient(),WeatherKeyReader,
            notify:text=>mainCharacter.ShowNotification(text),suppressed:()=>mainCharacter.IsNotificationSuppressed||!mainCharacter.IsVisible);
        FeatureCatalog.ConfigureWeather(()=>
        {
            if(weatherWindow is null){weatherWindow=new Features.Weather.WeatherForecastWindow(weather);weatherWindow.Closed+=(_,_)=>weatherWindow=null;}
            weatherWindow.Show();weatherWindow.Activate();_=weather.RefreshAsync();
        });
        tray = new TrayController(mainCharacter, RequestShutdown);
        var notificationPresenter = new CharacterNotificationPresenter(mainCharacter);
        var localNotifications = new LocalNotificationService(
            localWorkItems,
            localWorkItems,
            notificationPresenter,
            () => mainCharacter.IsNotificationSuppressed || Volatile.Read(ref characterHidden));
        notifications = localNotifications;
        notificationPresenter.Snooze = localNotifications.SnoozeAsync;
        mainCharacter.NotificationSuppressionChanged += OnNotificationSuppressionChanged;
        mainCharacter.IsVisibleChanged += OnCharacterVisibilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.TimeChanged += OnNotificationTimeChanged;
        SystemEvents.PowerModeChanged += OnNewsPowerModeChanged;
        mainCharacter.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        mainCharacter.Show();
        _=tray.PrepareMenuAsync();
        localNotifications.Start();
        await resourceMonitor.InitializeAsync();
        if (Dispatcher.HasShutdownStarted) return;
        newsTimer.Tick += async (_, _) => { if (news is not null) await news.TickAsync(); };
        newsTimer.Start();
        weatherTimer.Tick+=async(_,_)=>{if(weather is not null)await weather.TickAsync();};weatherTimer.Start();_=weather.TickAsync();

        _ = news.RefreshAsync();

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
        try {
            await FeatureCatalog.StopTranslationAsync();
            while(scheduleRegistration?.Busy==true) await System.Threading.Tasks.Task.Delay(50);
            if (await Features.PersonalOrganizerWindow.FlushForShutdownAsync()) Shutdown();
        }
        finally {
            foreach (var window in enabledWindows) if (window.IsVisible) window.IsEnabled = true;
            exitRequested = false;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        Appearance.GenieMotion.StopAll();
        chatCleanup.Stop(); chat?.Close(); FeatureCatalog.ConfigureChat(null);
        FeatureCatalog.ConfigureResources(null);
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.TimeChanged -= OnNotificationTimeChanged;
        SystemEvents.PowerModeChanged -= OnNewsPowerModeChanged;
        if (character is not null)
        {
            character.NotificationSuppressionChanged -= OnNotificationSuppressionChanged;
            character.IsVisibleChanged -= OnCharacterVisibilityChanged;
        }
        recording?.Shutdown();
        FeatureCatalog.ConfigureRecording(null);
        calendar?.Close();
        newsTimer.Stop(); newsWindow?.Close(); FeatureCatalog.ConfigureNews(null);
        weatherTimer.Stop();weatherWindow?.Close();FeatureCatalog.ConfigureWeather(null);
        if(weather is not null)await weather.DisposeAsync();
        if (news is not null) await news.DisposeAsync();
        if (timerSession != null && updateTimerBadge != null) {
            timerSession.Engine.Updated -= updateTimerBadge;
            timerSession.Countdown.Updated -= updateTimerBadge;
        }
        timerSession?.Dispose();
        chatAi?.Dispose();
        Common.Navigation.FeatureCatalog.OpenTimer = null;
        tray?.Dispose();
        try
        {
            if (resourceMonitor is not null)
                await resourceMonitor.DisposeAsync();
        }
        finally
        {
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
    }

    private void OnNotificationSuppressionChanged(object? sender, EventArgs e)
    {
        resourceMonitor?.TryPresentPendingNotification();
        if (character is { IsNotificationSuppressed: false })
            notifications?.RequestImmediateCheck();
        if(weather is not null)_=weather.TickAsync();
    }

    private void OpenChat()
    {
        if(chat is null) {
            chatTools ??= new Features.Chat.LocalTaskService(WorkItems,
                new Features.Chat.LocalTaskStore(System.IO.Path.Combine(ChatRoot,"confirmed-tasks.db")), Storage.Session)
            {
                OpenMemo = async (id, text) => { await Dispatcher.InvokeAsync(() => Features.StickyNotes.StickyNoteWindow.OpenDraft(id, text)); },
                SaveTodo = item => Features.PersonalOrganizerWindow.SaveChatTodoAsync(WorkItems, item),
                OpenTimer = async seconds => {
                    if (timerSession is null) throw new InvalidOperationException("타이머가 아직 준비되지 않았어요.");
                    await timerSession.LoadCountdownDraftAsync(seconds);
                }
            };
            chat=new Features.Chat.ChatWindow(
                ()=>Features.Chat.ChatSession.CreateAsync(ChatRoot),
                new Features.ScheduleAutomation.LocalRuleExtractor(), WorkItems, chatTools,
                new Features.ScheduleAutomation.CalendarAiClient());
            chat.AiSend = (request, stop) => (chatAi ??= new Features.Chat.ChatAiConnection()).SendAsync(request, stop);
            chat.CanForgetDrafts=()=>scheduleRegistration?.Busy!=true;
            chat.ForgetDrafts=()=> { scheduleReview?.Close(); scheduleRegistration=null; };
            chat.ManualCalendarRequested=()=>OpenCalendar(character!);
            chat.RegisterRequested=async extraction=> {
                if(extraction.Draft is not { } draft) return (false,"일정 초안을 찾지 못했어요.");
                if(scheduleRegistration?.Draft.SourceRef!=draft.SourceRef || scheduleRegistration.Cancelled)
                    scheduleRegistration=new Features.ScheduleAutomation.ScheduleRegistration(extraction,WorkItems);
                var registration=scheduleRegistration;
                bool saved=await registration.SaveAsync(
                    draft.Summary,
                    draft.Date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
                    draft.StartTime?.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                    draft.EndTime?.ToString("HH:mm",System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                    draft.AllDay);
                return (saved,registration.Notice);
            };
            chat.ReviewRequested=extraction=> {
                if(extraction.Draft is not { } draft) return;
                if(scheduleRegistration?.Draft.SourceRef!=draft.SourceRef || scheduleRegistration.Cancelled)
                    scheduleRegistration=new Features.ScheduleAutomation.ScheduleRegistration(extraction,WorkItems);
                if(scheduleReview is null) {
                    scheduleReview=new Features.ScheduleAutomation.ScheduleReviewWindow(scheduleRegistration) { Owner=chat,WindowStartupLocation=WindowStartupLocation.CenterOwner };
                    scheduleReview.Closed+=(_,_)=>scheduleReview=null;
                }
                scheduleReview.Show(); scheduleReview.Activate();
            };
            chat.Closed+=(_,_)=>chat=null;
        }
        chat.Show(); chat.Activate();
    }
    private async System.Threading.Tasks.Task MaintainChatAsync()
    {
        try { await System.Threading.Tasks.Task.Run(()=>new Features.Recording.RecordingStore(RecordingRoot??Features.Recording.RecordingStore.DefaultRoot).PruneProcessing(DateTimeOffset.UtcNow)); }
        catch(Exception) { System.Diagnostics.Trace.TraceError("Recording retention cleanup failed."); }
        if(!System.IO.Directory.Exists(ChatRoot)) return;
        try { using var cleanup=await Features.Chat.ChatSession.CreateAsync(ChatRoot); await cleanup.PruneAsync(); }
        catch(Exception) { System.Diagnostics.Trace.TraceError("Local mock chat retention cleanup failed."); }
    }

    private void OnCharacterVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        bool hidden = !(bool)e.NewValue;
        Volatile.Write(ref characterHidden, hidden);
        if (!hidden)
        {
            notifications?.RequestImmediateCheck();
            resourceMonitor?.TryPresentPendingNotification();
        }
        if(!hidden&&weather is not null)_=weather.TickAsync();
    }

    private void OnNotificationTimeChanged(object? sender, EventArgs e)
    {
        TimeZoneInfo.ClearCachedData();
        notifications?.RequestImmediateCheck();
        if(weather is not null)Dispatcher.BeginInvoke(new Action(async()=>await weather.TickAsync()));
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

    private void OpenResourceMonitor()
    {
        if (resourceMonitor is null || character is null) return;
        if (resourceMonitorWindow?.IsVisible == true)
        {
            resourceMonitorWindow.Activate();
            return;
        }

        resourceMonitorWindow = new ResourceMonitorWindow(resourceMonitor, character);
        resourceMonitorWindow.Closed += (_, _) => resourceMonitorWindow = null;
        resourceMonitorWindow.Show();
        resourceMonitorWindow.Activate();
    }

    private void OnNewsPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Dispatcher.BeginInvoke(new System.Action(async () => { if (news is not null) await news.TickAsync(); if(weather is not null)await weather.TickAsync(); }));
    }
}
