using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using DesktopAgent.Common.Notifications;

namespace DesktopAgent.Features.Notifications;

/// <summary>WPF adapter that displays notification batches in a separate character-side bubble.</summary>
public sealed class CharacterNotificationPresenter : INotificationPresenter
{
    private readonly CharacterWindow character;
    private CharacterNotificationBubbleWindow? bubble;
    private readonly List<NotificationCandidate> visibleItems = new();

    public CharacterNotificationPresenter(CharacterWindow character) =>
        this.character = character ?? throw new ArgumentNullException(nameof(character));

    public async Task PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        DispatcherOperation operation = character.Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!character.IsVisible || character.IsNotificationSuppressed)
                return;

            if (bubble is null)
            {
                bubble = new CharacterNotificationBubbleWindow(character);
                bubble.Closed += (_, _) =>
                {
                    bubble = null;
                    visibleItems.Clear();
                };
            }

            var existingKeys = new HashSet<NotificationKey>(visibleItems.Select(item => item.Key));
            foreach (NotificationCandidate item in batch.Items)
            {
                if (existingKeys.Add(item.Key))
                    visibleItems.Add(item);
            }

            bubble.SetItems(visibleItems);
            if (!bubble.IsVisible)
                bubble.Show();
            bubble.PositionBesideCharacter();
        }, DispatcherPriority.Normal, cancellationToken);

        await operation.Task.ConfigureAwait(false);
    }
}
