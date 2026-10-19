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
    private readonly INotificationDeliveryStore notificationLog;
    private readonly NotificationDecisionService decisionService;
    private readonly INotificationPresenter presenter;
    private readonly Func<bool> notificationsSuppressed;
    private readonly SemaphoreSlim immediateCheck = new(0, 1);
    private readonly SemaphoreSlim checkGate = new(1, 1);
    private readonly object lifecycleLock = new();
    private CancellationTokenSource? lifetime;
    private Task? runTask;
    private readonly Func<DateTimeOffset> utcNow;

    public LocalNotificationService(
        IWorkItemProvider workItems,
        INotificationDeliveryStore notificationLog,
        INotificationPresenter presenter,
        Func<bool> notificationsSuppressed,
        TimeZoneInfo? timeZone = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        this.workItems = workItems ?? throw new ArgumentNullException(nameof(workItems));
        this.notificationLog = notificationLog ?? throw new ArgumentNullException(nameof(notificationLog));
        this.presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        this.notificationsSuppressed = notificationsSuppressed ?? throw new ArgumentNullException(nameof(notificationsSuppressed));
        decisionService = new NotificationDecisionService(timeZone);
        this.utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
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
            await CheckNowAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Trace.TraceError("Local notification check failed: {0}", error);
        }
    }

    public async Task CheckNowAsync(CancellationToken cancellationToken = default)
    {
        await checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (notificationsSuppressed())
                return;

            DateTimeOffset now = utcNow().ToUniversalTime();
            IReadOnlyList<WorkItem> items = await workItems.ListAsync(null, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<NotificationCandidate> candidates = decisionService.Evaluate(
                items,
                now,
                includeMorningBriefing: true);

            if (notificationsSuppressed())
                return;
            await notificationLog.EnqueueAsync(candidates, cancellationToken).ConfigureAwait(false);
            NotificationClaim claim = await notificationLog.ClaimAsync(now, cancellationToken).ConfigureAwait(false);
            if (claim.Items.Count == 0) return;
            try
            {
                // Re-read after durable claiming: an edit/completion may have raced the initial scan.
                items = await workItems.ListAsync(null, cancellationToken).ConfigureAwait(false);
                now = utcNow().ToUniversalTime();
                var current = claim.Items.Where(x => decisionService.IsCurrent(x, items, now)).ToArray();
                await notificationLog.FinishAsync(claim, claim.Items.Except(current).Select(x => x.Key), false, cancellationToken).ConfigureAwait(false);
                current = current.Select(x => x.Key.Kind == NotificationKind.MorningBriefing
                    ? decisionService.Evaluate(items, now, true).Single(y => y.Key.Kind == NotificationKind.MorningBriefing)
                    : x with { Title = items.Single(y => y.Id == x.Key.ItemId).Title }).ToArray();
                var silent = current.Where(x => !x.ShouldDisplay).ToArray();
                await notificationLog.FinishAsync(claim, silent.Select(x => x.Key), true, cancellationToken).ConfigureAwait(false);
                var visible = current.Where(x => x.ShouldDisplay).ToArray();
                if (visible.Length == 0 || notificationsSuppressed()) return;
                if (await presenter.PresentAsync(new NotificationBatch(now, visible), cancellationToken).ConfigureAwait(false))
                    await notificationLog.FinishAsync(claim, visible.Select(x => x.Key), true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // A failed/suppressed presenter must not consume the receipt, even during orderly shutdown.
                await notificationLog.ReleaseAsync(claim, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            checkGate.Release();
        }
    }

    /// <returns>Null on durable success, otherwise a user-facing reason; the original row remains visible.</returns>
    public async Task<string?> SnoozeAsync(NotificationCandidate candidate)
    {
        await checkGate.WaitAsync().ConfigureAwait(false);
        try
        {
            DateTimeOffset now = utcNow().ToUniversalTime();
            var items = await workItems.ListAsync().ConfigureAwait(false);
            if (candidate.Key.Kind != NotificationKind.StartReminder || !decisionService.IsCurrent(candidate, items, now))
                return "일정이 변경되었거나 알림 대상이 아니에요. 원본 항목을 확인해 주세요.";
            DateTimeOffset nextAt = now.AddMinutes(10);
            if (candidate.ExpiresAtUtc is DateTimeOffset end && nextAt >= end)
                return "10분 뒤에는 일정이 끝나므로 다시 알림을 예약할 수 없어요.";
            var next = candidate with { Key = candidate.Key with { ScheduledForUtc = nextAt },
                OriginalScheduledForUtc = candidate.OriginalScheduledForUtc ?? candidate.Key.ScheduledForUtc };
            bool saved = await notificationLog.SnoozeAsync(candidate, next).ConfigureAwait(false);
            return saved ? null : "이미 다시 알림을 예약했거나 전달 기록이 없어요. 잠시 후 확인해 주세요.";
        }
        catch (Exception error)
        {
            Trace.TraceError("Could not save local snooze: {0}", error.GetType().Name);
            return "다시 알림을 저장하지 못했어요. 이 항목에서 다시 시도해 주세요.";
        }
        finally { checkGate.Release(); }
    }
}
