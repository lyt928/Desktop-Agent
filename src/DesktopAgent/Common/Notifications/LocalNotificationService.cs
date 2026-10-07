using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;

namespace DesktopAgent.Common.Notifications;

/// <summary>
/// Polls local work items, persists deduplication keys, and hands new batches to a UI presenter.
/// It has no WPF dependency; callers provide the current quiet/focus state and presenter.
/// </summary>
public sealed class LocalNotificationService : IAsyncDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private readonly IWorkItemProvider workItems;
    private readonly INotificationLogStore notificationLog;
    private readonly NotificationDecisionService decisionService;
    private readonly INotificationPresenter presenter;
    private readonly Func<bool> notificationsSuppressed;
    private readonly SemaphoreSlim immediateCheck = new(0, 1);
    private readonly SemaphoreSlim checkGate = new(1, 1);
    private readonly object lifecycleLock = new();
    private CancellationTokenSource? lifetime;
    private Task? runTask;
    private bool morningBriefingPending = true;

    public LocalNotificationService(
        IWorkItemProvider workItems,
        INotificationLogStore notificationLog,
        INotificationPresenter presenter,
        Func<bool> notificationsSuppressed,
        TimeZoneInfo? timeZone = null)
    {
        this.workItems = workItems ?? throw new ArgumentNullException(nameof(workItems));
        this.notificationLog = notificationLog ?? throw new ArgumentNullException(nameof(notificationLog));
        this.presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        this.notificationsSuppressed = notificationsSuppressed ?? throw new ArgumentNullException(nameof(notificationsSuppressed));
        decisionService = new NotificationDecisionService(timeZone);
    }

    public void Start()
    {
        lock (lifecycleLock)
        {
            if (lifetime is not null)
                return;

            lifetime = new CancellationTokenSource();
            runTask = RunAsync(lifetime.Token);
        }
    }

    /// <summary>Requests a scan after resume or when quiet/focus mode has just been turned off.</summary>
    public void RequestImmediateCheck()
    {
        lock (lifecycleLock)
        {
            if (lifetime is null || lifetime.IsCancellationRequested)
                return;

            try
            {
                immediateCheck.Release();
            }
            catch (SemaphoreFullException)
            {
                // Several resume/mode signals can be coalesced into the next scan.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? stopping;
        Task? running;
        lock (lifecycleLock)
        {
            stopping = lifetime;
            running = runTask;
            lifetime = null;
        }

        if (stopping is null)
            return;

        stopping.Cancel();
        try
        {
            if (running is not null)
                await running.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            stopping.Dispose();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        await CheckSafelyAsync(cancellationToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(PollInterval);
        while (!cancellationToken.IsCancellationRequested)
        {
            using var waitCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<bool> timerWait = timer.WaitForNextTickAsync(waitCancellation.Token).AsTask();
            Task signalWait = immediateCheck.WaitAsync(waitCancellation.Token);
            Task completed = await Task.WhenAny(timerWait, signalWait).ConfigureAwait(false);
            waitCancellation.Cancel();

            try { await completed.ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { }

            Task other = ReferenceEquals(completed, timerWait) ? signalWait : timerWait;
            try { await other.ConfigureAwait(false); }
            catch (OperationCanceledException) { }

            if (!cancellationToken.IsCancellationRequested)
                await CheckSafelyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CheckSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Trace.TraceError("Local notification check failed: {0}", error);
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        await checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (notificationsSuppressed())
                return;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            IReadOnlyList<WorkItem> items = await workItems.ListAsync(null, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<NotificationCandidate> candidates = decisionService.Evaluate(
                items,
                now,
                includeMorningBriefing: morningBriefingPending);
            morningBriefingPending = false;

            if (candidates.Count == 0 || notificationsSuppressed())
                return;

            IReadOnlyList<NotificationKey> recorded = await notificationLog.RecordNotificationsAsync(
                candidates.Select(candidate => candidate.Key),
                cancellationToken).ConfigureAwait(false);
            if (recorded.Count == 0)
                return;

            var newlyRecorded = new HashSet<NotificationKey>(recorded);
            NotificationCandidate[] itemsToPresent = candidates
                .Where(candidate => candidate.ShouldDisplay && newlyRecorded.Contains(candidate.Key.Normalize()))
                .ToArray();
            if (itemsToPresent.Length == 0)
                return;

            await presenter.PresentAsync(
                new NotificationBatch(now, itemsToPresent),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            checkGate.Release();
        }
    }
}
