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
    public string? ThemeSettingsPath { get; set; }
    public string? MenuSettingsPath { get; set; }
    public string? MenuProfilePath { get; set; }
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
    private CharacterWindow? character;
    private LocalNotificationService? notifications;
    private Features.PcDiagnostics.PcDiagnostics? pcDiagnostics;
    private Features.Timer.PomodoroSession? timerSession;
    private bool characterHidden = true;
    private System.Action? updateTimerBadge;
    public string? TimerSettingsPath { get; set; }
    public string NewsDataPath { get; set; } = Features.News.NewsStore.DefaultPath;
    public System.Func<System.Threading.Tasks.Task<string?>>? NewsKeyReader { get; set; }
    private Features.News.NewsService? news;
    private Features.News.NewsWindow? newsWindow;
    public string? DashboardSettingsPath { get; set; }
    private Features.Dashboard.DashboardSettings? dashboardSettings;
    private Features.Dashboard.DashboardWindow? dashboard;
    private readonly System.Windows.Threading.DispatcherTimer newsTimer = new() { Interval = System.TimeSpan.FromMinutes(1) };
    public string WeatherDataPath {get;set;}=Features.Weather.WeatherStore.DefaultPath;
    public System.Func<System.Threading.Tasks.Task<string>>? WeatherKeyReader {get;set;}
    private Features.Weather.WeatherService? weather;
    /// <summary>설정 › 날씨 안내 (7-5b) uses the same service and store as the weather window.</summary>
    internal Features.Weather.WeatherService? Weather => weather;
    private Features.Weather.WeatherWindow? weatherWindow;
    private readonly System.Windows.Threading.DispatcherTimer weatherTimer=new(){Interval=TimeSpan.FromMinutes(1)};

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try { await InitializeAsync(e); }
        catch (Exception) { startupFailed = true; System.Diagnostics.Trace.TraceError("App initialization failed."); }
        finally { startupFinished.TrySetResult(); }
        if (startupFailed) await ShutdownAsync(1);
    }

    private async System.Threading.Tasks.Task InitializeAsync(StartupEventArgs e)
    {
        await Appearance.AppTheme.LoadAsync(ThemeSettingsPath ?? Appearance.AppTheme.DefaultPath);
        await MenuVisibility.LoadAsync(MenuSettingsPath ?? (ThemeSettingsPath is null ? MenuVisibility.DefaultPath
            : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(ThemeSettingsPath))!, "menu-visibility.json")));
        if (IsStopping || Dispatcher.HasShutdownStarted) return;
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var mainCharacter = new CharacterWindow();
        character = mainCharacter;
        MainWindow = mainCharacter;
        mainCharacter.ConnectStorageFeedback(Storage.Feedback);
        var localWorkItems = WorkItems;
        workItems = localWorkItems;
        FeatureCatalog.ConfigureCalendar(OpenCalendar);
        FeatureCatalog.ConfigureChat(OpenChat);
        chatCleanup.Tick += async (_,_)=>await StartMaintenanceAsync();
        chatCleanup.Start();
        _ = StartMaintenanceAsync();
        FeatureCatalog.ConfigureRecording(() => _ = OpenRecordingAsync());
        news = new Features.News.NewsService(new Features.News.NewsStore(NewsDataPath), new Features.News.GNewsClient(), NewsKeyReader,
            notify: notice => mainCharacter.ShowNotification(notice));
        weather=new Features.Weather.WeatherService(new Features.Weather.WeatherStore(WeatherDataPath),new Features.Weather.KmaWeatherClient(),WeatherKeyReader,
            notify:notice=>mainCharacter.ShowNotification(notice),suppressed:()=>mainCharacter.IsNotificationSuppressed||!mainCharacter.IsVisible);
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
        mainCharacter.DoubleClicked += async (_, _) => await OpenDashboardAsync(mainCharacter);
        // 7-7c: the subtitle band's '설정 열기' goes to 설정 › 음성 자막.
        Views.SubtitleWindow.OpenSettings = () => { if (!IsStopping) tray?.ShowSettings("Subtitles"); };
        // 7-7a: clicking a duck notice opens its window.
        mainCharacter.NoticeOpened = target =>
        {
            if (IsStopping) return;
            switch (target)
            {
                case Common.Notifications.DuckNoticeTarget.Timer: timerSession?.ShowWindow(); break;
                case Common.Notifications.DuckNoticeTarget.News: OpenNews(); break;
                case Common.Notifications.DuckNoticeTarget.Weather: OpenWeather(); break;
                case Common.Notifications.DuckNoticeTarget.PcDiagnostics: pcDiagnostics?.Open(); break;
            }
        };
        mainCharacter.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        mainCharacter.Show();
        pcDiagnostics = new Features.PcDiagnostics.PcDiagnostics(Dispatcher, text => !mainCharacter.IsNotificationVisible && mainCharacter.ShowNotification(new Common.Notifications.DuckNotice("pc-diagnostics", "triangle-exclamation-point", "warning", new[] { new Common.Notifications.DuckNoticeValue("PC 문제") }, text, Common.Notifications.DuckNoticeTarget.PcDiagnostics)));
        FeatureCatalog.OpenPcDiagnostics = () => pcDiagnostics?.Open();
        pcDiagnostics.Start();
        _=tray.PrepareMenuAsync();
        localNotifications.Start();
        newsTimer.Tick += async (_, _) => { if (news is not null) await news.TickAsync(); };
        newsTimer.Start();
        weatherTimer.Tick+=async(_,_)=>{if(weather is not null)await weather.TickAsync();};weatherTimer.Start();_=weather.TickAsync();

        _ = news.RefreshAsync();

        var store = new Features.Timer.TimerSettingsStore(TimerSettingsPath ?? Features.Timer.TimerSettingsStore.DefaultPath);
        var preferences = await store.LoadAsync();
        if (IsStopping || Dispatcher.HasShutdownStarted) return;
        timerSession = new Features.Timer.PomodoroSession(store: store, preferences: preferences,
            notify: notice => mainCharacter.ShowNotification(notice));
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
        if (System.Array.IndexOf(e.Args, "--timer-preview") >= 0)
        {
            timerSession.ShowWindow();
        }
    }

    private void OnNotificationSuppressionChanged(object? sender, EventArgs e)
    {
        if (IsStopping) return;
        if (character is { IsNotificationSuppressed: false })
            notifications?.RequestImmediateCheck();
        if(weather is not null)_=weather.TickAsync();
    }

    internal string RecordingStoreRoot => RecordingRoot ?? Features.Recording.RecordingStore.DefaultRoot;

    // Opens the recording window; with an ID (an imported audio file) it also selects that recording.
    internal async System.Threading.Tasks.Task OpenRecordingAsync(string? selectId = null)
    {
        if (IsStopping) return;
        if (recording == null) {
            var recordingStore = new Features.Recording.RecordingStore(RecordingStoreRoot);
            recording = new Features.Recording.RecordingWindow(recordingStore,processor:new Features.Recording.RecordingProcessor(recordingStore,
                (request,stop)=>(chatAi??=new Features.Chat.ChatAiConnection()).SendRecordingAsync(request,stop)));
            // 7-3b: a meeting sentence goes to the planner's 공지에서 찾기 panel (the chat import stays for its other callers).
            // The meeting time resolves relative dates, the source and its reference go into the saved items, and the
            // result is checked again right before saving.
            recording.ScheduleRequested = async input =>
            {
                input.Validate();
                if (input.RevalidateSource is not null) await input.RevalidateSource();
                Features.Planner.PlannerWindow.OpenNoticeText(input.Text, new Features.Campus.NoticeOrigin(
                    DateOnly.FromDateTime(input.ReferenceTime.ToLocalTime().DateTime), input.Source, input.SourceRef, input.RevalidateSource));
            };
            recording.Show(); await recording.InitializeAsync();
        } else { recording.Show(); recording.Activate(); }
        if (selectId is not null) await recording.ShowRecordingAsync(selectId);
    }

    private void OpenChat()
    {
        if (IsStopping) return;
        if(chat is null) {
            chatTools ??= new Features.Chat.LocalTaskService(WorkItems,
                new Features.Chat.LocalTaskStore(System.IO.Path.Combine(ChatRoot,"confirmed-tasks.db")), Storage.Session)
            {
                OpenMemo = async (id, text) => { await Dispatcher.InvokeAsync(() => Features.StickyNotes.StickyNoteWindow.OpenDraft(id, text)); },
                SaveTodo = item => Features.Todos.TodoView.SaveChatTodoAsync(WorkItems, item),
                OpenTimer = async seconds => {
                    if (timerSession is null) throw new InvalidOperationException("타이머가 아직 준비되지 않았어요.");
                    await timerSession.LoadCountdownDraftAsync(seconds);
                }
            };
            chat=new Features.Chat.ChatWindow(
                ()=>Features.Chat.ChatSession.CreateAsync(ChatRoot),
                new Features.ScheduleAutomation.LocalRuleExtractor(), WorkItems, chatTools);
            chat.AiSend = (request, stop) => (chatAi ??= new Features.Chat.ChatAiConnection()).SendAsync(request, stop);
            chat.ReadDiagnostics = () => pcDiagnostics?.Recent() ?? System.Threading.Tasks.Task.FromException<System.Collections.Generic.List<Features.PcDiagnostics.Incident>>(new InvalidOperationException("PC 진단이 준비되지 않았습니다."));
            chat.OpenDiagnostics = () => pcDiagnostics?.Open();
            chat.CanForgetDrafts=()=>scheduleRegistration?.Busy!=true;
            chat.ForgetDrafts=()=> { scheduleReview?.Close(); scheduleRegistration=null; };
            chat.ManualCalendarRequested=OpenCalendar;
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
    private System.Threading.Tasks.Task StartMaintenanceAsync()
    {
        if (!IsStopping && maintenanceTask.IsCompleted) maintenanceTask = MaintainChatAsync();
        return maintenanceTask;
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
        if (IsStopping) return;
        bool hidden = !(bool)e.NewValue;
        Volatile.Write(ref characterHidden, hidden);
        if (!hidden) notifications?.RequestImmediateCheck();
        if(!hidden&&weather is not null)_=weather.TickAsync();
    }

    private void OnNotificationTimeChanged(object? sender, EventArgs e)
    {
        if (IsStopping) return;
        TimeZoneInfo.ClearCachedData();
        notifications?.RequestImmediateCheck();
        if(weather is not null)Dispatcher.BeginInvoke(new Action(async()=>await weather.TickAsync()));
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (IsStopping) return;
        if (e.Mode == PowerModes.Resume)
            notifications?.RequestImmediateCheck();
    }

    // 7-1a: the calendar is the 캘린더 tab of the single planner window.
    private void OpenCalendar()
    {
        if (IsStopping) return;
        Features.Planner.PlannerWindow.Open(Features.Planner.PlannerTab.Calendar);
    }

    private void OpenNews() => OpenNews(false);
    private void OpenNews(bool settings)
    {
        if (IsStopping || news is null) return;
        if (newsWindow is null) {
            newsWindow = new Features.News.NewsWindow(news);
            newsWindow.Closed += (_, _) => newsWindow = null;
        }
        newsWindow.Show(); newsWindow.Activate();
        if (settings) newsWindow.ShowSettings();
        _ = news.RefreshAsync();
    }

    private void OpenWeather()
    {
        if (IsStopping || weather is null) return;
        if(weatherWindow is null){weatherWindow=new Features.Weather.WeatherWindow(weather);weatherWindow.Closed+=(_,_)=>weatherWindow=null;}
        weatherWindow.Show();weatherWindow.Activate();_=weather.RefreshAsync();
    }

    private async System.Threading.Tasks.Task OpenDashboardAsync(CharacterWindow character)
    {
        if (IsStopping) return;
        if (dashboard is not null) { dashboard.Open(); return; }
        if (dashboardSettings is null)
        {
            var loaded = new Features.Dashboard.DashboardSettings(DashboardSettingsPath);
            await loaded.LoadAsync();
            if (IsStopping) return;
            dashboardSettings = loaded;
        }
        if (dashboard is not null) { dashboard.Open(); return; }
        dashboard = new Features.Dashboard.DashboardWindow(workItems!, dashboardSettings, character, weather, OpenWeather,
            news: news, openNews: OpenNews, openNewsSettings: () => OpenNews(true), timer: timerSession, openTimer: () => { if (!IsStopping) timerSession?.ShowWindow(); });
        dashboard.Closed += (_, _) => dashboard = null;
        dashboard.Open();
    }

    private void OnNewsPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (IsStopping) return;
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Dispatcher.BeginInvoke(new System.Action(async () => { if (news is not null) await news.TickAsync(); if(weather is not null)await weather.TickAsync(); }));
    }
}
