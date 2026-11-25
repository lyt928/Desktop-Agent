using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Notifications;

public enum NotificationKind
{
    StartReminder,
    MorningBriefing
}

/// <summary>
/// Persistent deduplication identity. Guid.Empty is reserved for the app-wide daily briefing.
/// </summary>
public sealed record NotificationKey(
    Guid ItemId,
    NotificationKind Kind,
    DateTimeOffset ScheduledForUtc)
{
    public NotificationKey Normalize()
    {
        if (!Enum.IsDefined(Kind))
            throw new ArgumentOutOfRangeException(nameof(Kind));

        return this with { ScheduledForUtc = ScheduledForUtc.ToUniversalTime() };
    }
}

public sealed record NotificationCandidate(
    NotificationKey Key,
    string Title,
    string Details,
    bool ShouldDisplay = true,
    string? SourceVersion = null,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? OriginalScheduledForUtc = null,
    // 7-7a display only (never part of the key or the saved receipts): the event start or to-do due time,
    // the place, and whether it is a to-do deadline.
    DateTimeOffset? AtUtc = null,
    string? Location = null,
    bool IsDue = false);

public sealed record NotificationBatch(
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<NotificationCandidate> Items);

/// <summary>Storage boundary for persistent alarm deduplication keys.</summary>
public interface INotificationLogStore
{
    Task<IReadOnlyList<NotificationKey>> RecordNotificationsAsync(
        IEnumerable<NotificationKey> keys,
        CancellationToken cancellationToken = default);
}

/// <summary>UI boundary for displaying an already-decided local notification batch.</summary>
public interface INotificationPresenter
{
    Task<bool> PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default);
}

public sealed record NotificationClaim(string Token, IReadOnlyList<NotificationCandidate> Items);

/// <summary>Durable pending delivery; a lease prevents concurrent scanners presenting the same batch.</summary>
public interface INotificationDeliveryStore : INotificationLogStore
{
    Task EnqueueAsync(IEnumerable<NotificationCandidate> items, CancellationToken cancellationToken = default);
    Task<NotificationClaim> ClaimAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
    Task FinishAsync(NotificationClaim claim, IEnumerable<NotificationKey> keys, bool delivered, CancellationToken cancellationToken = default);
    Task ReleaseAsync(NotificationClaim claim, CancellationToken cancellationToken = default);
    Task<bool> SnoozeAsync(NotificationCandidate original, NotificationCandidate next, CancellationToken cancellationToken = default);
}
