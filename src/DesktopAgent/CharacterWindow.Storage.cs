using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using DesktopAgent.Features.FileOrganization;

namespace DesktopAgent;

public partial class CharacterWindow
{
    private StorageFeedback? storageFeedback;
    private StorageNotice? pendingStorageNotice;
    private bool storageDispatchPending;
    private bool storageBubble;
    private bool storageReactionActive;
    private readonly Stopwatch storageReactionClock = new();
    public bool StorageEffectsEnabled { get; private set; } = true;
    public bool IsStorageBubbleVisible => storageBubble && IsDotBubbleVisible;
    public string StorageCueText => IsStorageBubbleVisible ? StorageCue.Text : "";
    public int StoragePresentationErrors { get; private set; }
    public int StoragePresentationCount { get; private set; }
    private bool CanShowStorageReaction => StorageEffectsEnabled && IsVisible && Mode is Character.CompanionMode.Normal or Character.CompanionMode.WatchTogether && !menuOpen && !storageDragOver && !NotificationBubble.IsOpen;

    public void SetStorageEffectsEnabled(bool enabled)
    {
        StorageEffectsEnabled = enabled;
        if (!enabled) ClearStorageReaction();
    }
    public void ConnectStorageFeedback(StorageFeedback feedback)
    {
        DisconnectStorageFeedback();
        storageFeedback = feedback;
        feedback.Changed += QueueStorageNotice;
    }
    private void DisconnectStorageFeedback()
    {
        if (storageFeedback is not null) storageFeedback.Changed -= QueueStorageNotice;
        storageFeedback = null;
        ClearStorageReaction();
    }
    private void QueueStorageNotice(StorageNotice notice)
    {
        // Publishers run on the UI dispatcher; rendering is a separate, coalesced, non-awaited turn.
        // Hidden/quiet events are dropped, never replayed when the character returns.
        if (!CanShowStorageReaction || Dispatcher.HasShutdownStarted) return;
        pendingStorageNotice = notice;
        if (storageDispatchPending) return;
        storageDispatchPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            storageDispatchPending = false;
            var latest = pendingStorageNotice;
            pendingStorageNotice = null;
            if (latest is null || storageFeedback is null || !CanShowStorageReaction) return;
            try { PresentStorageNotice(latest); }
            catch (Exception) { StoragePresentationErrors++; ClearStorageReaction(); }
        }));
    }
    private void PresentStorageNotice(StorageNotice notice)
    {
        if (notice.Cue.Length == 0) { ClearStorageReaction(); return; }
        bool sameCue = storageBubble && StorageCue.Text == notice.Cue;
        ToolTip = notice.Message;
        StorageCue.Text = notice.Cue;
        if (sameCue) return; // Repeated progress does not keep the bubble alive or restart the reaction.
        storageBubble = true;
        bubblePending = false;
        BubbleDots.Visibility = Visibility.Collapsed;
        StorageCue.Visibility = Visibility.Visible;
        DotBubble.Visibility = Visibility.Visible;
        bubbleTimer.Stop(); bubbleTimer.Interval = TimeSpan.FromSeconds(2); bubbleTimer.Start();
        StoragePresentationCount++;
        if (!storageReactionClock.IsRunning || storageReactionClock.Elapsed >= TimeSpan.FromSeconds(2))
        {
            if (Behavior.State is Character.BehaviorState.Idle or Character.BehaviorState.Walking or Character.BehaviorState.Resting)
            {
                Behavior.React(); storageReactionActive = true; UpdatePose();
            }
            storageReactionClock.Restart();
        }
    }
    private void ClearStorageReaction()
    {
        pendingStorageNotice = null;
        if (storageBubble) HideBubble();
        if (storageReactionActive && Behavior.State == Character.BehaviorState.Reacting) { Behavior.Cancel(); UpdatePose(); }
        storageReactionActive = false;
    }
}
