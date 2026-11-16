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
    public string StorageCueText => IsStorageBubbleVisible ? storageCueWord : "";
    private string storageCueWord = "";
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
        bool sameCue = storageBubble && storageCueWord == notice.Cue;
        ToolTip = notice.Message;
        storageCueWord = notice.Cue;
        ShowStorageIcon(notice.Cue);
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
    // 7-7a: the cue words become icons; the word stays as the screen-reader name and the message as the tooltip.
    // 접수 download · 확인 loader-circle (turning) · 저장 save · 등록 check (success; with exclusions a small warning)
    // · 변경 refresh-cw · 확인 필요 triangle (warning) · 취소 x.
    private void ShowStorageIcon(string cue)
    {
        (string icon, string color, string name) = cue switch
        {
            "접수" => ("download", "accent-text", "접수"),
            "확인" => ("loader-circle", "accent-text", "확인 중"),
            "저장" => ("save", "accent-text", "저장 중"),
            "등록" => ("check", "success", "등록됨"),
            "등록!" => ("check", "success", "등록됨 · 제외 있음"),
            "변경" => ("refresh-cw", "accent-text", "변경됨"),
            "확인!" => ("triangle-exclamation-point", "warning", "확인 필요"),
            "취소" => ("x", "muted", "취소됨"),
            _ => ("info", "muted", cue)
        };
        StorageIcon.Kind = icon;
        StorageIcon.SetResourceReference(Appearance.LucideIcon.ForegroundProperty, "Theme." + color);
        StorageBadge.Visibility = cue == "등록!" ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(DotBubble, name);
        StopStorageSpin();
        if (cue == "확인" && !Appearance.AppTheme.ReducedMotion)
            StorageSpin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
    }
    private void StopStorageSpin() { StorageSpin.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, null); StorageSpin.Angle = 0; }
    private void ClearStorageReaction()
    {
        pendingStorageNotice = null;
        if (storageBubble) HideBubble();
        if (storageReactionActive && Behavior.State == Character.BehaviorState.Reacting) { Behavior.Cancel(); UpdatePose(); }
        storageReactionActive = false;
    }
}
