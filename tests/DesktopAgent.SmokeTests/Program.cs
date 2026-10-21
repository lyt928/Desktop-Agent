using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopAgent;
using Forms = System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--t24-prepared-read")
        {try{SchedulePreparedResultTests.VerifyRestartAsync(args[1]).GetAwaiter().GetResult();return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
        if(args.Length==2&&args[0]=="--t25-read")
        {try{WeatherTests.VerifyRestartAsync(args[1]).GetAwaiter().GetResult();return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
        if(args.Length==1&&args[0]=="--weather-live-check")
        {try{return WeatherTests.LiveAsync().GetAwaiter().GetResult();}catch{Console.Error.WriteLine("FAIL T25 live check; credential and URL details omitted.");return 1;}}
        if(args.Length==3&&args[0]=="--t13-results-read")
        {try{RecordingProcessingTests.ReadProcessAsync(args[1],args[2]).GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
        if(args.Length==1&&args[0]=="--recording-ai-connection-check")
        {try{RecordingProcessingTests.CheckConfiguredConnectionAsync().GetAwaiter().GetResult();return 0;}catch{Console.Error.WriteLine("FAIL T13 configured connection check; private details omitted.");return 1;}}
        if(args.Length==2&&args[0]=="--t24-inputs-read")
        {try{ScheduleInputTests.VerifyRestartAsync(args[1]).GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
        if(args.Length==1&&args[0]=="--chat-ai-connection-check")
        {try{ChatAiTests.CheckConfiguredConnectionAsync().GetAwaiter().GetResult();return 0;}catch{Console.Error.WriteLine("FAIL T14 configured gateway connection; credentials and exception details omitted.");return 1;}}
        if (args.Length == 2 && args[0] == "--t14-tasks-read")
        { try { ChatTaskTests.VerifyRestartAsync(args[1]).GetAwaiter().GetResult(); return 0; } catch(Exception ex) { Console.Error.WriteLine(ex); return 1; } }
        if (args.Length == 2 && args[0] == "--t18-pending")
        {
            try { T18NotificationTests.SeedPendingAsync(args[1]).GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--t32-seed" or "--t32-verify" or "--t32-init")
        {
            try { return T32PersistenceTests.ProcessAsync(args[0], args[1]).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if(args.Length==3&&args[0]=="--theme-check")return AppearanceTests.RestartCheck(args[1],args[2]);
        if (args.Length == 2 && args[0].StartsWith("--todo-")) return TodoStoreTests.ProcessCommand(args[0], args[1]);
        if (args.Length == 3 && args[0] == "--recording-management-crash")
            return RecordingManagementTests.Crash(args[1], args[2]);
        if (args.Length == 2 && args[0] == "--recording-crash")
            return RecordingTests.CrashWriter(args[1]);
        if (args.Length == 3 && args[0] == "--ai-crash")
            return AiServiceTests.CrashAfterReservation(args[1], args[2]);
        if (args.Length == 1 && args[0] == "--ai-only")
        {
            try { AiServiceTests.RunAsync().GetAwaiter().GetResult(); AiRelayTests.RunAsync().GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 1 && args[0] == "--storage-only")
        {
            try
            {
                LocalProviderTests.RunAsync().GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }
        if (args.Length == 1 && args[0] == "--campus-only")
        {
            try { CampusImportTests.RunAsync().GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        if (args.Length == 2 && args[0] is "--storage-seed" or "--storage-verify")
        {
            try
            {
                LocalProviderTests.RunPersistenceCommandAsync(args[0], args[1]).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }


        if (args.Length == 2 && args[0] == "--storage-crash")
            return StoragePersistenceTests.CrashWriter(args[1]);
        if (args.Length == 2 && args[0] == "--storage-refresh-check")
            return StorageRefreshTests.RestartCheck(args[1]);
        var isolatedDatabase = Path.Combine(Path.GetTempPath(), "DesktopAgent-Merge-Smoke-" + Guid.NewGuid(), "events.db");
        var application = new App(
            new DesktopAgent.Features.FileOrganization.StorageController(new DesktopAgent.Features.FileOrganization.StorageSession()),
            new DesktopAgent.Common.Events.LocalProvider(isolatedDatabase))
        { RecordingRoot = Path.Combine(Path.GetTempPath(), "DesktopAgent-RecordingAppTests-" + Guid.NewGuid().ToString("N")), TimerSettingsPath = Path.Combine(Path.GetTempPath(), "DesktopAgent.TimerTests",
            Guid.NewGuid().ToString("N"), "app-settings.json") };
        application.ThemeSettingsPath = Path.Combine(Path.GetTempPath(),"DesktopAgent-ThemeTests-"+Guid.NewGuid(),"appearance.json");
        DesktopAgent.Features.PersonalOrganizerWindow.CreateStore=()=>new DesktopAgent.Features.Todos.TodoStore(application.WorkItems,Path.ChangeExtension(isolatedDatabase,"legacy-todos.json"));
        application.ChatRoot = Path.Combine(Path.GetTempPath(),"DesktopAgent-ChatTests-"+Guid.NewGuid());
        application.MenuProfilePath = Path.Combine(Path.GetTempPath(),"DesktopAgent-MenuTests-"+Guid.NewGuid());
        application.StorageWebProfilePath = Path.Combine(Path.GetTempPath(),"DesktopAgent-StorageWebTests-"+Guid.NewGuid());
        application.NewsDataPath = Path.Combine(Path.GetTempPath(), "DesktopAgent-NewsAppTests-" + Guid.NewGuid(), "news.json");
        application.NewsKeyReader = () => System.Threading.Tasks.Task.FromResult<string?>(null);
        application.WeatherDataPath=Path.Combine(Path.GetTempPath(),"DesktopAgent-WeatherAppTests-"+Guid.NewGuid(),"weather.json");
        application.WeatherKeyReader=()=>System.Threading.Tasks.Task.FromResult("");
        DesktopAgent.Appearance.AppTheme.MotionOverride = true;
        application.InitializeComponent();
        int result = 1;
        Func<bool>? noteShutdownCheck = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try
            {
                if (args.Length == 1 && args[0] == "--notifications-only")
                {
                    await T18NotificationTests.RunAsync((CharacterWindow)application.MainWindow); result = 0; return;
                }
                if (args.Length == 1 && args[0] == "--chat-tasks-only")
                { await ChatTaskTests.RunAsync(); result = 0; return; }
                if (args.Length == 1 && args[0] == "--chat-ai-only")
                { await ChatAiTests.RunAsync(); result = 0; return; }
                if (args.Length == 1 && args[0] == "--schedule-inputs-only")
                { await ScheduleInputTests.RunAsync(); result = 0; return; }
                if (args.Length == 1 && args[0] == "--translation-recovery-only")
                { await TranslationRecoveryTests.RunAsync(); result = 0; return; }
                if (args.Length == 1 && args[0] is "--schedule-prepared-only" or "--schedule-prepared-real")
                { await SchedulePreparedResultTests.RunAsync(args[0] == "--schedule-prepared-real"); result = 0; return; }
                if (args.Length == 1 && args[0] == "--appearance-only") { await AppearanceTests.RunAsync((CharacterWindow)application.MainWindow); result=0; return; }
                if (args.Length == 1 && args[0] == "--appearance-extra") { await AppearanceTests.ExtraAsync((CharacterWindow)application.MainWindow); result=0; return; }
                if (args.Length == 1 && args[0] == "--appearance-controls") { await AppearanceTests.ControlsAsync((CharacterWindow)application.MainWindow); result=0; return; }
                if (args.Length == 1 && args[0] == "--glass-only")
                {
                    var pet = (CharacterWindow)application.MainWindow;
                    await pet.AssetLoad;
                    await GlassMenuTests.RunAsync(pet); result = 0; return;
                }
                if (args.Length == 1 && args[0] == "--warehouse-only")
                {
                    await StorageTests.RunAsync(); await StoragePersistenceTests.RunAsync();
                    await StorageFeedbackTests.RunAsync(); await StorageRefreshTests.RunAsync();
                    await StorageGlassTests.RunAsync(); result = 0; return;
                }
                if (args.Length == 1 && args[0] == "--warehouse-web-only")
                {
                    await StorageGlassTests.RunAsync(); result = 0; return;
                }
                if(args.Length==1&&args[0].StartsWith("--warehouse-after-theme")) {
                    var before=new SettingsWindow((CharacterWindow)application.MainWindow,()=>{}) {PreserveSurface=args[0].EndsWith("-plain")};before.Show();await System.Threading.Tasks.Task.Delay(100);
                    if(args[0].EndsWith("-live"))before.Hide();else before.Close();await System.Threading.Tasks.Task.Delay(100);
                    await StorageGlassTests.RunAsync();result=0;return;
                }
                if (args.Length == 1 && args[0] == "--chat-only")
                {
                    await ChatTests.RunAsync(); await ScheduleAutomationTests.RunAsync(); result = 0; return;
                }
                if (args.Length == 1 && args[0] == "--recording-only")
                {
                    await RecordingTests.RunAsync(); result = 0; return;
                }
                if(args.Length==1&&args[0]=="--recording-ai-only")
                {await RecordingProcessingTests.RunAsync();result=0;return;}
                if (args.Length == 1 && args[0] == "--todo-only")
                {
                    await TodoStoreTests.RunAsync(); await OrganizerTests.RunAsync(); await TodoScheduleTests.RunAsync();
                    noteShutdownCheck = OrganizerTests.PrepareNoteShutdownCheck(); result = 0; return;
                }
                if (args.Length == 1 && args[0] == "--news-only") { await NewsTests.RunAsync(); result = 0; return; }
                if(args.Length==1&&args[0]=="--weather-only"){await WeatherTests.RunAsync();result=0;return;}
                await NewsTests.RunAsync();
                await WeatherTests.RunAsync();
                var window = (CharacterWindow)application.MainWindow;
                await window.AssetLoad;
                await LocalProviderTests.RunAsync();
                await AiServiceTests.RunAsync();
                await AiRelayTests.RunAsync();
                await CharacterAssetTests.RunAsync();
                BehaviorTests.Run();
                await MotionTests.RunAsync();
                window.ReturnToPrimaryScreen();
                window.UpdateLayout();
                var handle = new WindowInteropHelper(window).Handle;
                Check(handle != IntPtr.Zero && IsWindowVisible(handle), "native window visible");
                long style = GetWindowLongPtr(handle, -20).ToInt64();
                Check((style & 0x80000) != 0, "layered window");
                Check((style & 0x08000000) != 0, "no-activate style");
                Check((style & 0x80) != 0 && !window.ShowInTaskbar, "tool window; no taskbar entry");
                Check((style & 0x20) == 0, "character input not globally disabled");
                Check(GetForegroundWindow() != handle, "startup did not take foreground");
                Check(Math.Abs(window.Width - 96) < 0.01 && Math.Abs(window.Height - 96) < 0.01,
                    "default size restored to 96 DIP");
                Check(!window.IsPlaceholder, "bundled duck PNG loads as runtime sprite");
                Check(window.InputHitTest(new Point(36, 30)) != null, "original-size character has input geometry");
                // Transparent WPF backgrounds can participate in managed hit testing.
                // Native layered-window pass-through instead depends on rendered alpha.
                int size = (int)Math.Ceiling(window.Width);
                var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var characterPreview = Environment.GetEnvironmentVariable("DESKTOP_AGENT_CHARACTER_PREVIEW");
                if (!string.IsNullOrEmpty(characterPreview))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(characterPreview);
                    encoder.Save(stream);
                }
                var pixels = new byte[size * size * 4];
                bitmap.CopyPixels(pixels, size * 4, 0);
                Check(pixels[(4 * size + 4) * 4 + 3] == 0, "padding renders zero alpha");
                Check(pixels[(30 * size + 36) * 4 + 3] == 255, "original-size character renders opaque");
                uint dpi = GetDpiForWindow(handle);
                Check(dpi > 0, "window DPI available");
                Console.WriteLine($"DPI={dpi}; WPF scale={VisualTreeHelper.GetDpi(window).DpiScaleX}; monitors={Forms.Screen.AllScreens.Length}");
                foreach (var screen in Forms.Screen.AllScreens)
                    Console.WriteLine($"Screen primary={screen.Primary}; bounds={screen.Bounds}; work={screen.WorkingArea}");
                window.Hide();
                Check(!IsWindowVisible(handle), "hide keeps process alive");
                Check(!window.IsBehaviorTimerRunning, "hidden window stops behavior timer");
                window.Show();
                window.ReturnToPrimaryScreen();
                Check(IsWindowVisible(handle), "show restores native window");
                Check(window.IsBehaviorTimerRunning, "show restarts behavior timer");
                window.SetMenuOpen(true);
                Check(!window.IsBehaviorTimerRunning && window.Behavior.Suspended, "menu pauses behavior timer");
                window.SetMenuOpen(false);
                Check(window.IsBehaviorTimerRunning && !window.Behavior.Suspended, "menu close resumes behavior");
                window.Left = -5000;
                window.Top = -5000;
                await System.Threading.Tasks.Task.Delay(250);
                Check(window.Left >= 0 && window.Top >= 0, "real window recovers from offscreen on this primary display");
                // A second, deterministic window exercises the real dispatcher/native movement.
                var moving = new CharacterWindow(() => 0.25);
                moving.Show();
                await moving.AssetLoad;
                moving.ReturnToPrimaryScreen();
                var initialLeft = moving.Left;
                await System.Threading.Tasks.Task.Delay(2800);
                Check(moving.Left < initialLeft, "dispatcher roaming moves native window");
                Check(GetForegroundWindow() != new WindowInteropHelper(moving).Handle, "moving character does not take foreground");
                moving.Close();
                Check(GetForegroundWindow() != handle, "roaming and recovery do not take foreground");
                // Regression: WPF must route messages through WinForms filters,
                // which ContextMenuStrip uses to handle Esc and outside clicks.
                var filter = new MenuMessageFilter();
                Forms.Application.AddMessageFilter(filter);
                try
                {
                    var message = new MSG { hwnd = handle, message = MenuMessageFilter.ProbeMessage };
                    ComponentDispatcher.RaiseThreadMessage(ref message);
                    Check(filter.Received, "WPF dispatcher forwards to WinForms menu filters");
                }
                finally
                {
                    Forms.Application.RemoveMessageFilter(filter);
                }
                await MenuTests.RunAsync(window);
                await GlassMenuTests.RunAsync(window);
                await ChatTests.RunAsync();
                await ChatTaskTests.RunAsync();
                await ChatAiTests.RunAsync();
                await ScheduleInputTests.RunAsync();
                await SchedulePreparedResultTests.RunAsync();
                await ScheduleAutomationTests.RunAsync();
                await TodoStoreTests.RunAsync();
                await OrganizerTests.RunAsync();
                await TodoScheduleTests.RunAsync();
                await CampusImportTests.RunAsync();
                UnifiedSearchTests.Run();
                GanttTimelineTests.Run();
                await CalendarHolidayTests.RunAsync();
                await CalendarMergeTests.RunAsync(window);
                await T18NotificationTests.RunAsync(window);
                await StorageTests.RunAsync();
                await StoragePersistenceTests.RunAsync();
                await StorageFeedbackTests.RunAsync();
                await StorageRefreshTests.RunAsync();
                await StorageGlassTests.RunAsync();
                await TimerUiTests.RunAsync();
                await PomodoroTests.RunAsync();
                await CountdownTests.RunAsync();
                await TimerIntegrationTests.RunAsync(window);
                await RecordingTests.RunAsync();
                await RecordingProcessingTests.RunAsync();
                await TranslationRecoveryTests.RunAsync();
                noteShutdownCheck = OrganizerTests.PrepareNoteShutdownCheck();
                result = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
            }
            finally
            {
                application.Shutdown(result);
            }
        };
        timer.Start();
        application.Run();
        if (result == 0 && noteShutdownCheck is not null)
        {
            if (noteShutdownCheck()) Console.WriteLine("PASS: T30 app shutdown closes open session note");
            else { Console.Error.WriteLine("FAIL: T30 session note remained open after shutdown"); result = 1; }
        }
        Console.WriteLine(result == 0 ? "PASS: application shutdown returned (tray disposed)." : "FAIL");
        return result;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS: {name}");
    }

    private sealed class MenuMessageFilter : Forms.IMessageFilter
    {
        public const int ProbeMessage = 0x8000 + 71;
        public bool Received { get; private set; }

        public bool PreFilterMessage(ref Forms.Message message)
        {
            if (message.Msg != ProbeMessage) return false;
            Received = true;
            return true;
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr handle);
}
