using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent;
using DesktopAgent.Features;
using DesktopAgent.Features.Todos;
using DesktopAgent.Features.Weather;

// Process-level diagnostics are deliberately outside the legacy default selection.
// Unexpected failures remain failures (exit 1).
internal static class ShutdownBoundaryTests
{
    internal static async Task<int> RunAsync()
    {
        string[] scenarios = ["idle", "weather-pending", "todo-save-failure", "startup", "cleanup-failure", "storage-initializing"];
        var report = new TestRun(scenarios, Console.Out);
        int failures = 0;
        foreach (string scenario in scenarios)
        {
            try
            {
                await report.ExecuteAsync(scenario, async () =>
                {
                    var child = await TestChildProcess.RunAsync(TimeSpan.FromSeconds(45), "--shutdown-probe", scenario);
                    Console.Write(child.Output);
                    if (child.ExitCode != 0) throw new InvalidOperationException($"{scenario}: child exit={child.ExitCode}\n{child.Error}");
                    Check(child.Output.Contains("BOUNDARY APP_RETURNED") && child.Output.Contains("BOUNDARY VERIFIED"), "child completed boundary assertions before process exit");
                });
            }
            catch (Exception ex) { failures++; Console.Error.WriteLine(ex.Message); }
            // Each scenario has its own process and can safely continue after another fails.
        }
        report.Summary();
        return failures == 0 ? 0 : 1;
    }

    internal static int RunChild(string scenario)
    {
        var app = Program.CreateApplication();
        if (scenario == "startup") return DuringStartup(app);
        BlockingWeather? client = null;
        Task? pending = null;
        TaskCompletionSource? storageReady = null;
        DesktopAgent.Features.FileOrganization.StorageWindow? storageWindow = null;
        bool requested = false, setupFailed = false, saveFailureObserved = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try
            {
                await ((CharacterWindow)app.MainWindow).AssetLoad;
                await app.StartupCompletion;
                if (scenario == "storage-initializing")
                {
                    storageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    storageWindow = new DesktopAgent.Features.FileOrganization.StorageWindow(app.Storage.Session)
                        { Initialization = storageReady.Task };
                    storageWindow.OpenRefresh = storageWindow.RefreshAfterOpenAsync();
                    pending = storageWindow.ImportAsync([Path.Combine(Path.GetTempPath(), "RF02-missing-" + Guid.NewGuid())]);
                    SetField(app.Storage, "window", storageWindow);
                }
                if (scenario is "weather-pending" or "cleanup-failure")
                {
                    await Field<WeatherService>(app, "weather").DisposeAsync();
                    client = new BlockingWeather { ThrowOnDispose = scenario == "cleanup-failure" };
                    var weather = new WeatherService(new WeatherStore(app.WeatherDataPath), client,
                        readKey: () => Task.FromResult("synthetic-key"));
                    SetField(app, "weather", weather);
                    await weather.Ready;
                    if (scenario == "weather-pending")
                    {
                        pending = weather.RefreshAsync();
                        await client.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        Console.WriteLine("BOUNDARY REQUEST_IN_FLIGHT");
                    }
                }
                if (scenario == "todo-save-failure")
                {
                    var store = new TodoStore(app.WorkItems, Path.ChangeExtension(app.WorkItems.DatabasePath, "legacy.json"));
                    PersonalOrganizerWindow.CreateStore = () => store;
                    var error = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    PersonalOrganizerWindow.ReportError = (_, _) => error.TrySetResult();
                    PersonalOrganizerWindow.OpenTodos();
                    var todo = app.Windows.OfType<PersonalOrganizerWindow>().Single();
                    await todo.Ready;
                    store.BeforeCommit = () => throw new IOException("RF-01 synthetic save failure");
                    var entry = Descendants<TextBox>(todo).First(t => t.AcceptsReturn);
                    entry.Text = "RF-01 isolated unsaved Todo";
                    _ = RequestShutdown(app);
                    await error.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    // Wait for the async shutdown handler's finally, not a guessed sleep.
                    await WaitForAsync(() => !app.IsStopping);
                    Check(todo.IsVisible && todo.IsEnabled && entry.Text == "RF-01 isolated unsaved Todo" && !app.Dispatcher.HasShutdownStarted,
                        "failed save blocks shutdown, restores window, and preserves edits");
                    Check((await store.LoadAsync()).Items.Count == 0, "failed save did not commit a Todo");
                    saveFailureObserved = true;
                    store.BeforeCommit = null;
                    Console.WriteLine("BOUNDARY SAVE_FAILURE_PRESERVED");
                }
                requested = true;
                Console.WriteLine("BOUNDARY EXIT_REQUESTED");
                var firstExit = RequestShutdown(app);
                Check(ReferenceEquals(firstExit, RequestShutdown(app)), "duplicate exit requests share one completion");
                // The request returns while an async shutdown is suspended. Releasing only
                // now guarantees that disposal had to await real outstanding work.
                client?.Release.TrySetResult();
                storageReady?.TrySetResult();
            }
            catch (Exception ex)
            {
                setupFailed = true; Console.Error.WriteLine(ex);
                client?.Release.TrySetResult(); storageReady?.TrySetResult(); app.Shutdown(1);
            }
        };
        timer.Start();
        int appExit = app.Run();
        Console.WriteLine("BOUNDARY APP_RETURNED");
        try
        {
            Check(!setupFailed && requested, "shutdown request reached the app");
            if (scenario == "cleanup-failure")
            {
                Check(appExit == 1 && app.ShutdownErrors.SequenceEqual(new[] { "weather" }) && !app.ResourcesReleased,
                    "cleanup failure is recorded and returns an error exit code");
                Check(Field<DesktopAgent.Features.Timer.PomodoroSession>(app, "timerSession").IsDisposed,
                    "later timer cleanup completes despite failed weather disposal");
                using var lease = new FileStream(app.WeatherDataPath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Check(client!.DisposeCalls == 1, "failed cleanup is not attempted twice");
            }
            else Check(appExit == 0 && app.ResourcesReleased && app.ShutdownErrors.Count == 0, "all resources released before normal exit");
            if (scenario == "weather-pending" && client is not null)
            {
                Console.WriteLine($"BOUNDARY CLEANUP cancelled={client.Cancelled.Task.IsCompleted} disposed={client.Disposed} requestCompleted={pending!.IsCompleted}");
                Check(client.Cancelled.Task.IsCompleted && client.Disposed && pending!.IsCompleted,
                    "pending weather cancelled and disposed BEFORE Application.Run returned");
            }
            if (scenario == "todo-save-failure")
            {
                Check(saveFailureObserved, "save failure was observed before retry");
                Check(app.WorkItems.ListAsync().GetAwaiter().GetResult().Any(x => x.Title == "RF-01 isolated unsaved Todo"),
                    "retry commits preserved edits before exit");
            }
            if (scenario == "storage-initializing")
                Check(pending!.IsCompletedSuccessfully && storageWindow!.Pending is null && app.Storage.Session.Items.Count == 0,
                    "queued import and refresh cannot start a scan after shutdown while initialization completes");
            Console.WriteLine("BOUNDARY VERIFIED");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static Task<bool> RequestShutdown(App app) => app.ShutdownAsync();
    private static int DuringStartup(App app)
    {
        bool requestedBeforeReady = false;
        Task<bool>? exit = null;
        app.Startup += (_, _) =>
        {
            requestedBeforeReady = !app.StartupCompletion.IsCompleted;
            exit = app.ShutdownAsync();
            Check(ReferenceEquals(exit, app.ShutdownAsync()), "startup duplicate exits share completion");
        };
        int code = app.Run();
        Console.WriteLine("BOUNDARY APP_RETURNED");
        try
        {
            Check(code == 0 && requestedBeforeReady && app.StartupCompletion.IsCompleted && exit?.IsCompletedSuccessfully == true,
                "shutdown waits for in-progress initialization");
            Check(app.MainWindow is null && app.ResourcesReleased, "late initialization does not create a character or services after exit request");
            Console.WriteLine("BOUNDARY VERIFIED"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void SetField(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static async Task WaitForAsync(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready())
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, deadline.Token);
    }
    private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T value) yield return value;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException("FAIL shutdown: " + message);
        Console.WriteLine("PASS shutdown: " + message);
    }
    private sealed class BlockingWeather : IWeatherClient
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed;
        internal bool ThrowOnDispose;
        internal int DisposeCalls;
        public async Task<WeatherBatch> FetchAsync(WeatherRegion region, DateTimeOffset issue, string key, Func<CancellationToken, Task> reserve, CancellationToken stop)
        {
            using var registration = stop.Register(() => Cancelled.TrySetResult());
            Entered.TrySetResult();
            await Cancelled.Task;
            await Release.Task;
            Console.WriteLine("BOUNDARY REQUEST_DRAINED");
            throw new OperationCanceledException(stop);
        }
        public void Dispose()
        {
            DisposeCalls++;
            if (ThrowOnDispose) throw new IOException("synthetic cleanup failure");
            Disposed = true; Console.WriteLine("BOUNDARY CLIENT_DISPOSED");
        }
    }
}
