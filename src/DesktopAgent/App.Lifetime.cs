using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DesktopAgent.Common.Navigation;
using Microsoft.Win32;

namespace DesktopAgent;

public partial class App
{
    private readonly TaskCompletionSource startupFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<bool>? shutdownTask;
    private Task maintenanceTask = Task.CompletedTask;
    private bool exitRequested, shutdownCommitted, resourcesReleased, startupFailed;
    private readonly List<string> shutdownErrors = new();
    internal bool IsStopping => exitRequested;
    internal bool ResourcesReleased => resourcesReleased;
    internal IReadOnlyList<string> ShutdownErrors => shutdownErrors;
    internal Task StartupCompletion => startupFinished.Task;

    private async void RequestShutdown() => await ShutdownAsync();

    // UI-dispatcher owned. A veto permits retry; a committed exit remains single-flight.
    internal Task<bool> ShutdownAsync(int exitCode = 0)
    {
        Dispatcher.VerifyAccess();
        if (shutdownTask is not null) return shutdownTask;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        shutdownTask = completion.Task;
        exitRequested = true;
        _ = ShutdownCoreAsync(exitCode, completion);
        return completion.Task;
    }

    private async Task ShutdownCoreAsync(int exitCode, TaskCompletionSource<bool> completion)
    {
        var enabled = Windows.Cast<Window>().Where(w => w.IsEnabled).ToArray();
        bool accepted = false;
        try
        {
            Storage.SetSuspended(true);
            foreach (var window in enabled) window.IsEnabled = false;
            tray?.SetSuspended(true);
            await StartupCompletion;
            await FeatureCatalog.StopTranslationAsync();
            while (scheduleRegistration?.Busy == true) await Task.Delay(25);
            if (!await Features.Todos.TodoView.FlushForShutdownAsync()) return;
            shutdownCommitted = true;
            // 7-8: from here windows are closed for good; no close motion (hidden windows must not flash).
            Appearance.WindowMotion.ClosingSuppressed = true;
            await ReleaseAsync("pc-diagnostics", () => { pcDiagnostics?.Dispose(); FeatureCatalog.OpenPcDiagnostics = null; return Task.CompletedTask; });
            await ReleaseAsync("sources", () => { StopSources(); return Task.CompletedTask; });
            // Every release is observed independently: one failure must not strand later owners.
            await ReleaseAsync("chat", async () => { if (chat is not null) await chat.ShutdownAsync(); });
            await ReleaseAsync("recording", async () => { if (recording is not null) await recording.ShutdownAsync(); });
            await ReleaseAsync("maintenance", () => maintenanceTask);
            await ReleaseAsync("weather", async () => { if (weather is not null) await weather.DisposeAsync(); });
            await ReleaseAsync("news", async () => { if (news is not null) await news.DisposeAsync(); });
            await ReleaseAsync("notifications", async () => { if (notifications is not null) await notifications.DisposeAsync(); });
            await ReleaseAsync("timer", async () =>
            {
                if (timerSession is not null && updateTimerBadge is not null)
                {
                    timerSession.Engine.Updated -= updateTimerBadge;
                    timerSession.Countdown.Updated -= updateTimerBadge;
                }
                if (timerSession is not null) await timerSession.DisposeAsync();
            });
            await ReleaseAsync("ai-connection", () => { chatAi?.Dispose(); return Task.CompletedTask; });
            await ReleaseAsync("storage", () => Storage.ShutdownAsync());
            await ReleaseAsync("schedule-window", () => { scheduleReview?.Close(); return Task.CompletedTask; });
            await ReleaseAsync("planner-window", () => { Features.Planner.PlannerWindow.CloseForShutdown(); return Task.CompletedTask; });
            await ReleaseAsync("news-window", () => { newsWindow?.Close(); return Task.CompletedTask; });
            await ReleaseAsync("weather-window", () => { weatherWindow?.Close(); return Task.CompletedTask; });
            await ReleaseAsync("dashboard-window", () => { dashboard?.Close(); return Task.CompletedTask; });
            await ReleaseAsync("tray", () => { tray?.Dispose(); return Task.CompletedTask; });
            resourcesReleased = shutdownErrors.Count == 0;
            accepted = true;
            base.Shutdown(shutdownErrors.Count == 0 && !startupFailed ? exitCode : 1);
        }
        catch (Exception)
        {
            // A preflight failure retains the app and its edits; diagnostics contain no content.
            Trace.TraceError("App shutdown preflight failed.");
        }
        finally
        {
            if (!shutdownCommitted)
            {
                Storage.SetSuspended(false);
                foreach (var window in enabled) if (window.IsVisible) window.IsEnabled = true;
                tray?.SetSuspended(false);
                exitRequested = false;
                shutdownTask = null;
            }
            completion.TrySetResult(accepted && resourcesReleased);
        }
    }

    private async Task ReleaseAsync(string owner, Func<Task> release)
    {
        try { await release(); }
        catch (Exception)
        {
            shutdownErrors.Add(owner);
            Trace.TraceError("App cleanup failed: {0}", owner);
        }
    }

    private void StopSources()
    {
        Appearance.WindowMotion.ReleaseOverlays();
        chatCleanup.Stop(); newsTimer.Stop(); weatherTimer.Stop();
        FeatureCatalog.ConfigureChat(null); FeatureCatalog.ConfigureRecording(null);
        FeatureCatalog.ConfigureCalendar(null); FeatureCatalog.OpenTimer = null;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.TimeChanged -= OnNotificationTimeChanged;
        SystemEvents.PowerModeChanged -= OnNewsPowerModeChanged;
        if (character is not null)
        {
            character.NotificationSuppressionChanged -= OnNotificationSuppressionChanged;
            character.IsVisibleChanged -= OnCharacterVisibilityChanged;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // WPF/OS forced exits cannot await work here. Normal exits use ShutdownAsync.
        // Never start async cleanup on a dispatcher that is already shutting down.
        if (!shutdownCommitted)
        {
            Trace.TraceError("App exited without coordinated shutdown; async cleanup is not guaranteed.");
            StopSources(); tray?.Dispose();
        }
        base.OnExit(e);
    }
}
