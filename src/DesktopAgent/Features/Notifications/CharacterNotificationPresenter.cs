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
    public Func<NotificationCandidate, Task<string?>>? Snooze { get; set; }

    public CharacterNotificationPresenter(CharacterWindow character) =>
        this.character = character ?? throw new ArgumentNullException(nameof(character));

    public async Task<bool> PresentAsync(NotificationBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        DispatcherOperation<bool> operation = character.Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!character.IsVisible || character.IsNotificationSuppressed)
                return false;

            if (bubble is null)
            {
                bubble = new CharacterNotificationBubbleWindow(character);
                bubble.Snooze = async item =>
                {
                    string? error = Snooze is null ? "다시 알림 사용 불가" : await Snooze(item);
                    if (error is null)
                    {
                        visibleItems.RemoveAll(x => x.Key == item.Key);
                        if (bubble is not null)
                        {
                            if (visibleItems.Count == 0) bubble.Close();
                            else { bubble.SetItems(visibleItems); bubble.PositionBesideCharacter(); }
                        }
                    }
                    return error;
                };
                // 7-7a: each card has its own x; the window closes with the last card.
                bubble.Dismiss = item =>
                {
                    visibleItems.RemoveAll(x => x.Key == item.Key);
                    if (bubble is null) return;
                    if (visibleItems.Count == 0) bubble.Close();
                    else { bubble.SetItems(visibleItems); bubble.PositionBesideCharacter(); }
                };
                bubble.Closed += (_, _) =>
                {
                    bubble = null;
                    visibleItems.Clear();
                };
            }

            var existingKeys = new HashSet<NotificationKey>(visibleItems.Select(item => item.Key));
            bool newReminder = false;
            foreach (NotificationCandidate item in batch.Items)
            {
                if (existingKeys.Add(item.Key))
                {
                    visibleItems.Add(item);
                    newReminder |= item.Key.Kind != NotificationKind.MorningBriefing;
                }
            }
            // duck-motion §7·§8: a new calendar reminder gets the alert pose and a short sound (the morning briefing does not).
            if (newReminder) character.Alert(Character.DuckReaction.Reminder);

            bubble.SetItems(visibleItems);
            if (!bubble.IsVisible)
                bubble.Show();
            bubble.PositionBesideCharacter();
            return bubble.IsVisible;
        }, DispatcherPriority.Normal, cancellationToken);

        return await operation.Task.ConfigureAwait(false);
    }
}
