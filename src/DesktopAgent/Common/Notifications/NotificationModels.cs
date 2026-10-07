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
    bool ShouldDisplay = true);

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
    Task PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default);
}
