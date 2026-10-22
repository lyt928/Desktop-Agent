using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DesktopAgent;

internal sealed class TestContext(App application)
{
    internal App Application { get; } = application;
    internal CharacterWindow Character => (CharacterWindow)Application.MainWindow;
    internal Func<bool>? NoteShutdownCheck { get; set; }
}

internal sealed record TestSuite(string Id, string Kind, bool Default, Func<TestContext, Task> Run);
internal sealed record TestOption(string Name, string[] Suites);

// Registration is the source of both selection and --list output. Existing mixed suites
// remain mixed; a label does not claim that their WPF dependencies have been removed.
internal static class TestCatalog
{
    private static TestSuite Suite(string id, string kind, Func<Task> run) => new(id, kind, true, _ => run());
    internal static readonly TestSuite[] Suites =
    [
        Suite("news", "mixed/WPF+HTTP-mock", NewsTests.RunAsync),
        Suite("weather", "mixed/WPF+HTTP-mock", WeatherTests.RunAsync),
        new("character-ready", "WPF", true, c => c.Character.AssetLoad),
        Suite("local-provider", "SQLite+child-process", LocalProviderTests.RunAsync),
        Suite("ai-service", "SQLite+mock", AiServiceTests.RunAsync),
        Suite("ai-relay", "loopback+mock", AiRelayTests.RunAsync),
        Suite("character-assets", "WPF/assets", CharacterAssetTests.RunAsync),
        new("behavior", "logic", true, _ => { BehaviorTests.Run(); return Task.CompletedTask; }),
        Suite("motion", "WPF", MotionTests.RunAsync),
        new("native-window", "Windows/WPF", true, c => Program.RunNativeAsync(c.Character)),
        new("menu", "Windows/WPF", true, c => MenuTests.RunAsync(c.Character)),
        new("glass-menu", "Windows/WebView2", true, c => GlassMenuTests.RunAsync(c.Character)),
        new("character-interactions", "Windows/WPF+local-input", true, c => CharacterInteractionTests.RunAsync(c.Character)),
        Suite("chat", "mixed/WPF", ChatTests.RunAsync),
        Suite("chat-tasks", "mixed/WPF+SQLite", ChatTaskTests.RunAsync),
        Suite("chat-ai", "mixed/WPF+mock", ChatAiTests.RunAsync),
        Suite("schedule-inputs", "mixed/WPF+SQLite", ScheduleInputTests.RunAsync),
        Suite("schedule-prepared", "mixed/WPF+synthetic", () => SchedulePreparedResultTests.RunAsync()),
        Suite("schedule-automation", "mixed/WPF", ScheduleAutomationTests.RunAsync),
        Suite("todo-store", "SQLite+child-process", TodoStoreTests.RunAsync),
        Suite("organizer", "WPF+SQLite", OrganizerTests.RunAsync),
        Suite("todo-schedule", "mixed/WPF", TodoScheduleTests.RunAsync),
        Suite("campus-import", "mixed/WPF+SQLite", CampusImportTests.RunAsync),
        new("unified-search", "logic", true, _ => { UnifiedSearchTests.Run(); return Task.CompletedTask; }),
        new("gantt-timeline", "logic", true, _ => { GanttTimelineTests.Run(); return Task.CompletedTask; }),
        Suite("calendar-holiday", "mixed/WPF", CalendarHolidayTests.RunAsync),
        new("calendar-merge", "Windows/WPF", true, c => CalendarMergeTests.RunAsync(c.Character)),
        new("notifications", "mixed/WPF+SQLite", true, c => T18NotificationTests.RunAsync(c.Character)),
        Suite("storage", "mixed/WPF+files", StorageTests.RunAsync),
        Suite("storage-persistence", "SQLite+child-process", StoragePersistenceTests.RunAsync),
        Suite("storage-feedback", "mixed/WPF", StorageFeedbackTests.RunAsync),
        Suite("storage-refresh", "mixed/WPF+files", StorageRefreshTests.RunAsync),
        Suite("storage-navigation", "Windows/WebView2+synthetic-files", StorageNavigationTests.RunAsync),
        Suite("storage-glass", "Windows/WebView2", StorageGlassTests.RunAsync),
        Suite("timer-ui", "WPF", TimerUiTests.RunAsync),
        Suite("pomodoro", "logic", PomodoroTests.RunAsync),
        Suite("countdown", "logic", CountdownTests.RunAsync),
        new("timer-integration", "WPF", true, c => TimerIntegrationTests.RunAsync(c.Character)),
        Suite("recording", "mixed/WPF+synthetic-audio", RecordingTests.RunAsync),
        Suite("recording-processing", "mixed/WPF+mock", RecordingProcessingTests.RunAsync),
        Suite("recording-workspace", "WPF+synthetic-recordings", RecordingWorkspaceTests.RunAsync),
        Suite("recording-discard", "synthetic-files+capture", RecordingDiscardTests.RunAsync),
        Suite("translation-recovery", "mixed/WPF+mock", TranslationRecoveryTests.RunAsync),
        new("note-shutdown-prepare", "WPF", true, c => { c.NoteShutdownCheck = OrganizerTests.PrepareNoteShutdownCheck(); return Task.CompletedTask; }),
        new("query-cost", "SQLite/synthetic-benchmark", false, _ => QueryCostTests.RunAsync()),
        new("ui-performance", "Windows/WPF+WebView2/synthetic-benchmark", false, _ => UiPerformanceTests.RunAsync()),
        new("appearance", "Windows/WPF+WebView2", false, c => AppearanceTests.RunAsync(c.Character)),
        new("modern-ui", "Windows/WPF+WebView2+settings", true, c => ModernUiTests.RunAsync(c.Character)),
        new("appearance-extra", "Windows/WPF+WebView2", false, c => AppearanceTests.ExtraAsync(c.Character)),
        new("appearance-controls", "Windows/WPF", false, c => AppearanceTests.ControlsAsync(c.Character)),
        new("schedule-prepared-real", "existing-local-artifact/WPF", false, _ => SchedulePreparedResultTests.RunAsync(true)),
        new("warehouse-after-theme", "Windows/WebView2", false, c => AfterThemeAsync(c, "closed")),
        new("warehouse-after-theme-plain", "Windows/WebView2", false, c => AfterThemeAsync(c, "plain")),
        new("warehouse-after-theme-live", "Windows/WebView2", false, c => AfterThemeAsync(c, "live"))
    ];

    internal static readonly TestOption[] Options =
    [
        new("--character-interactions-only", ["character-ready", "character-interactions"]),
        new("--query-cost-only", ["query-cost"]),
        new("--ui-performance-only", ["ui-performance"]),
        new("--notifications-only", ["notifications"]),
        new("--chat-tasks-only", ["chat-tasks"]), new("--chat-ai-only", ["chat-ai"]),
        new("--schedule-inputs-only", ["schedule-inputs"]),
        new("--translation-recovery-only", ["translation-recovery"]),
        new("--schedule-prepared-only", ["schedule-prepared"]), new("--schedule-prepared-real", ["schedule-prepared-real"]),
        new("--appearance-only", ["appearance"]), new("--appearance-extra", ["appearance-extra"]), new("--appearance-controls", ["appearance-controls"]),
        new("--modern-ui-only", ["modern-ui"]),
        new("--glass-only", ["character-ready", "glass-menu"]),
        new("--warehouse-only", ["storage", "storage-persistence", "storage-feedback", "storage-refresh", "storage-navigation", "storage-glass"]),
        new("--storage-navigation-only", ["storage-navigation"]),
        new("--warehouse-web-only", ["storage-glass"]),
        new("--warehouse-after-theme", ["warehouse-after-theme"]),
        new("--warehouse-after-theme-plain", ["warehouse-after-theme-plain"]),
        new("--warehouse-after-theme-live", ["warehouse-after-theme-live"]),
        new("--chat-only", ["chat", "schedule-automation"]), new("--recording-only", ["recording"]),
        new("--recording-ai-only", ["recording-processing"]),
        new("--recording-workspace-only", ["recording-workspace"]),
        new("--recording-ux-only", ["recording", "recording-processing", "recording-workspace", "recording-discard", "schedule-prepared"]),
        new("--recording-discard-only", ["recording-discard"]),
        new("--todo-only", ["todo-store", "organizer", "todo-schedule", "note-shutdown-prepare"]),
        new("--campus-only", ["campus-import"]),
        new("--news-only", ["news"]), new("--weather-only", ["weather"]),
        new("--ai-only", ["ai-service", "ai-relay"]), new("--storage-only", ["local-provider"])
    ];

    internal static readonly Dictionary<string, int> Helpers = new()
    {
        ["--t24-prepared-read"] = 2, ["--t25-read"] = 2, ["--t13-results-read"] = 3,
        ["--t24-inputs-read"] = 2, ["--t14-tasks-read"] = 2, ["--t18-pending"] = 2,
        ["--t32-seed"] = 2, ["--t32-verify"] = 2, ["--t32-init"] = 2,
        ["--theme-check"] = 3, ["--todo-crash-migrate"] = 2, ["--todo-crash-save"] = 2, ["--todo-restart"] = 2,
        ["--menu-visibility-check"] = 3,
        ["--recording-management-crash"] = 3, ["--recording-crash"] = 2, ["--ai-crash"] = 3,
        ["--storage-seed"] = 2, ["--storage-verify"] = 2, ["--storage-crash"] = 2, ["--storage-refresh-check"] = 2,
        ["--shutdown-probe"] = 2
    };
    internal static readonly string[] ExplicitConnectionOptions =
        ["--weather-live-check", "--recording-ai-connection-check", "--chat-ai-connection-check"];

    internal static bool ValidArguments(string[] args) => args.Length == 0 ||
        (args.Length == 1 && (Options.Any(o => o.Name == args[0]) || ExplicitConnectionOptions.Contains(args[0]) ||
            args[0] is "--list" or "--runner-only" or "--shutdown-only")) ||
        (args.Length > 0 && Helpers.TryGetValue(args[0], out int count) && args.Length == count &&
            (args[0] != "--shutdown-probe" || args[1] is "idle" or "weather-pending" or "todo-save-failure" or "startup" or "cleanup-failure" or "storage-initializing"));

    internal static TestSuite[] Select(string[] args)
    {
        if (args.Length == 0) return Suites.Where(s => s.Default).ToArray();
        var option = Options.Single(o => o.Name == args[0]);
        return option.Suites.Select(id => Suites.Single(s => s.Id == id)).ToArray();
    }

    internal static void List()
    {
        Console.WriteLine("Default suites (registration order); all run in the Windows app harness:");
        foreach (var suite in Suites) Console.WriteLine($"{suite.Id}\t{suite.Kind}\tdefault={suite.Default}");
        Console.WriteLine("Application return is reported separately; it does not prove async cleanup completion.");
        foreach (var option in Options) Console.WriteLine($"{option.Name}\t{string.Join(",", option.Suites)}");
        Console.WriteLine("--runner-only\tisolated runner self-checks; no app startup");
        Console.WriteLine("--shutdown-only\tchild-process exit diagnostics; outside default; real failures return 1");
        foreach (string option in ExplicitConnectionOptions) Console.WriteLine(option + "\texplicit connection/live check; outside default");
        foreach (var helper in Helpers) Console.WriteLine($"{helper.Key}\thelper; {helper.Value - 1} argument(s); not an independent default suite");
        Console.WriteLine("T32PersistenceTests and RecordingManagementTests are nested in local-provider and recording respectively.");
    }

    private static async Task AfterThemeAsync(TestContext context, string mode)
    {
        var before = new SettingsWindow(context.Character, () => { }) { PreserveSurface = mode == "plain" };
        before.Show(); await Task.Delay(100);
        if (mode == "live") before.Hide(); else before.Close();
        await Task.Delay(100);
        await StorageGlassTests.RunAsync();
    }
}
