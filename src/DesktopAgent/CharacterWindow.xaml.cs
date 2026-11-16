using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using System.Diagnostics;
using Forms = System.Windows.Forms;
using DesktopAgent.Character;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class CharacterWindow : Window
{
    public Task AssetLoad { get; private set; } = Task.CompletedTask;
    public string AssetStatus { get; private set; } = "오리 도형";
    public bool IsPlaceholder => Sprite.Source is null;
    public Behavior Behavior { get; }
    private readonly DispatcherTimer timer = new();
    private readonly DispatcherTimer bubbleTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer motionTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch motionClock = new();
    private CharacterMotion? motion;
    private BehaviorState poseState;
    private double poseMilliseconds;
    public bool IsMotionTimerRunning => motionTimer.IsEnabled;
    private System.Drawing.Point pressPoint;
    private System.Drawing.Rectangle pressBounds;
    private double fractionalMove;
    private bool menuOpen;
    private bool storageDragOver;
    public bool IsBehaviorTimerRunning => timer.IsEnabled;
    public CompanionMode Mode { get; private set; }
    public bool IsNotificationSuppressed => Mode == CompanionMode.Focus;
    public bool IsDotBubbleVisible => DotBubble.Visibility == Visibility.Visible;
    public bool IsNotificationVisible => NotificationBubble.IsOpen;
    /// <summary>The shown notice's sentence (tooltip and screen-reader name).</summary>
    public string NotificationMessage => currentNotice?.Speech ?? "";
    private Common.Notifications.DuckNotice? currentNotice;
    /// <summary>Clicking a duck notice opens its window (timer, news, weather — 7-7a).</summary>
    public Action<Common.Notifications.DuckNoticeTarget>? NoticeOpened { get; set; }
    public bool IsTimerBadgeVisible => TimerBadge.IsOpen;
    public string TimerBadgeTime => TimerBadgeText.Text;
    private bool timerBadgeActive;
    private bool positioningBadge;
    private bool bubblePending;

    public event EventHandler? NotificationSuppressionChanged;
    public event EventHandler? DoubleClicked;

    public void SetMode(CompanionMode mode)
    {
        if (Mode == mode) return;
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        bool wasSuppressed = IsNotificationSuppressed;
        bool wasManual = Mode == CompanionMode.Manual;
        Mode = mode;
        EndPlayInput(wasManual);
        Behavior.Cancel();
        if (mode == CompanionMode.Dance) playClock.Restart();
        bubblePending = mode == CompanionMode.WatchTogether;
        UpdateActivity();
        RaiseNotificationSuppressionChanged(wasSuppressed);
    }

    public void ToggleMode(CompanionMode mode) =>
        SetMode(mode != CompanionMode.Normal && Mode == mode ? CompanionMode.Normal : mode);

    private void RaiseNotificationSuppressionChanged(bool wasSuppressed)
    {
        if (wasSuppressed != IsNotificationSuppressed)
            NotificationSuppressionChanged?.Invoke(this, EventArgs.Empty);
    }

    public CharacterWindow() : this(Random.Shared.NextDouble) { }

    public CharacterWindow(Func<double> random)
    {
        Behavior = new Behavior(random);
        InitializeComponent();
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            storageDragOver = Features.QuickActions.QuickDropWindow.CanAccept(e.Data);
            e.Effects = !storageDragOver ? DragDropEffects.None :
                e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.Copy;
            CharacterVisual.Opacity = storageDragOver ? 0.65 : 1;
            ToolTip = storageDragOver ? "놓으면 할 일을 선택할 수 있어요" : null;
            UpdateActivity();
            e.Handled = true;
        };
        DragLeave += (_, _) => EndStorageDrag();
        Drop += (_, e) =>
        {
            e.Handled = true;
            EndStorageDrag();
            Features.QuickActions.QuickDropWindow.Open(this, e.Data);
        };
        SourceInitialized += (_, _) =>
            NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        ContentRendered += (_, _) => ReturnToPrimaryScreen();
        timer.Tick += (_, _) => Tick();
        motionTimer.Tick += (_, _) =>
        {
            double seconds = Math.Min(motionClock.Elapsed.TotalSeconds, 0.1);
            motionClock.Restart();
            if (AdvancePlayFrame(seconds)) return;
            if (!timer.IsEnabled) Behavior.Tick(seconds);
            poseMilliseconds += seconds * 1000;
            UpdatePose();
        };
        bubbleTimer.Tick += (_, _) => { if (NotificationBubble.IsOpen) FadeOutNotification(); else HideBubble(); };
        // 7-7a: the notice can be clicked (opens its window) but never takes activation.
        NotificationBubble.Opened += (_, _) => {
            if (PresentationSource.FromVisual(NotificationCard) is HwndSource source)
                NativeWindow.Configure(source.Handle);
        };
        NotificationCard.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var target = currentNotice?.Opens ?? Common.Notifications.DuckNoticeTarget.None;
            HideBubble();
            if (target != Common.Notifications.DuckNoticeTarget.None) NoticeOpened?.Invoke(target);
        };
        PaintChrome();
        Appearance.AppTheme.Changed += PaintChrome;
        Closed += (_, _) => Appearance.AppTheme.Changed -= PaintChrome;
        TimerBadge.Opened += (_, _) => {
            TimerBadge.HorizontalOffset = (ActualWidth - ((FrameworkElement)TimerBadge.Child).ActualWidth) / 2;
            if (PresentationSource.FromVisual(TimerBadgeText) is HwndSource source)
                NativeWindow.Configure(source.Handle, clickThrough: true);
        };
        LocationChanged += (_, _) => {
            if (TimerBadge.IsOpen) {
                EnsureTimerBadgeSpace();
                TimerBadge.HorizontalOffset += 1;
                TimerBadge.HorizontalOffset -= 1;
            }
            if (NotificationBubble.IsOpen) {
                // A popup is a separate HWND; request placement again as the duck moves.
                NotificationBubble.HorizontalOffset += 1;
                NotificationBubble.HorizontalOffset -= 1;
            }
        };
        IsVisibleChanged += (_, _) => {
            UpdateActivity();
            // The popup's owner HWND is restored after this event; reopen once loaded.
            if (IsVisible) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateTimerBadgeVisibility));
        };
        Closed += (_, _) => { EndPlayInput(Mode == CompanionMode.Manual); DisconnectStorageFeedback(); timer.Stop(); motionTimer.Stop(); motionClock.Reset(); HideBubble();
            timerBadgeActive = false; TimerBadge.IsOpen = false; };
        PreviewKeyDown += OnPlayKeyDown;
        PreviewKeyUp += OnPlayKeyUp;
        EndManualButton.Click += (_, _) => SetMode(CompanionMode.Normal);
        MouseEnter += (_, _) => { if (Mode == CompanionMode.Manual) ManualBar.Visibility = Visibility.Visible; };
        MouseLeave += (_, _) => ManualBar.Visibility = Visibility.Collapsed;
        Deactivated += (_, _) => { if (Mode == CompanionMode.Manual) SetMode(CompanionMode.Normal); };
        MouseLeftButtonDown += OnPress;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnRelease;
        LostMouseCapture += (_, _) =>
        {
            if (Behavior.State is BehaviorState.Pressed or BehaviorState.Dragging) Behavior.Cancel();
            UpdatePose();
        };
        AssetLoad = LoadCharacterAsync();
    }

    private async Task LoadCharacterAsync()
    {
        var result = await CharacterAssets.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
        Width = result.Manifest.BaseWidthDip * result.Manifest.Scale;
        Height = result.Manifest.BaseHeightDip * result.Manifest.Scale;
        Sprite.Source = result.Idle;
        motion = new CharacterMotion(result);
        Behavior.LandingDuration = motion.Has("land") ? motion.Duration("land") / 1000.0 : 0.45;
        Placeholder.Visibility = result.Idle is null ? Visibility.Visible : Visibility.Collapsed;
        Sprite.Visibility = result.Idle is null ? Visibility.Collapsed : Visibility.Visible;
        AssetStatus = result.Status;
        Title = $"Desktop Agent · {AssetStatus}";
        ReturnToPrimaryScreen();
    }

    public void ReturnToPrimaryScreen()
    {
        CancelInteraction();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
            NativeWindow.PlaceOnPrimaryScreen(handle);
    }

    public void SetMenuOpen(bool open)
    {
        menuOpen = open;
        if (open && Mode == CompanionMode.Manual) SetMode(CompanionMode.Normal);
        if (open) CancelInteraction();
        UpdateActivity();
    }

    private void CancelInteraction()
    {
        Behavior.Cancel();
        greetingClock.Reset();
        if (IsMouseCaptured) ReleaseMouseCapture();
        fractionalMove = 0;
        UpdatePose();
    }

    private void EndStorageDrag()
    {
        storageDragOver = false;
        ToolTip = null;
        UpdateActivity();
        UpdatePose();
    }

    private void UpdateActivity()
    {
        if ((!IsVisible && Mode is CompanionMode.Manual or CompanionMode.Dance) ||
            (Mode == CompanionMode.Dance && playClock.Elapsed.TotalSeconds >= CharacterPlayMotion.DanceSeconds))
        { SetMode(CompanionMode.Normal); return; }
        UpdateTimerBadgeVisibility();
        if (!CanShowStorageReaction) ClearStorageReaction();
        Behavior.Suspended = !IsVisible || menuOpen || storageDragOver || Mode != CompanionMode.Normal;
        if (Behavior.Suspended) { CancelInteraction(); timer.Stop(); clock.Reset(); }
        else { clock.Restart(); timer.Interval = TimeSpan.FromMilliseconds(100); timer.Start(); }
        if (!IsVisible || menuOpen || Mode == CompanionMode.Focus)
        {
            HideBubble();
            if (Mode != CompanionMode.WatchTogether) bubblePending = false;
        }
        else if (Mode != CompanionMode.WatchTogether)
        {
            if (!storageBubble) DotBubble.Visibility = Visibility.Collapsed;
            bubblePending = false;
        }
        else if (!storageBubble && bubblePending && !NotificationBubble.IsOpen)
        {
            bubblePending = false;
            DotBubble.Visibility = Visibility.Visible;
            bubbleTimer.Interval = TimeSpan.FromSeconds(2);
            bubbleTimer.Start();
        }
        UpdatePose();
    }

    private void HideBubble()
    {
        bubbleTimer.Stop();
        DotBubble.Visibility = Visibility.Collapsed;
        storageBubble = false;
        StorageCue.Visibility = Visibility.Collapsed;
        StopStorageSpin();
        BubbleDots.Visibility = Visibility.Visible;
        if (!storageDragOver) ToolTip = null;
        NotificationCard.BeginAnimation(OpacityProperty, null); NotificationCard.Opacity = 1;
        NotificationShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null); NotificationShift.Y = 0;
        NotificationBubble.IsOpen = false;
        currentNotice = null;
    }

    // B2 border (accent → accent-2, 1px) on every bubble cell; the plain edge in high contrast. Repainted on theme change.
    private void PaintChrome()
    {
        System.Windows.Media.Brush border = SystemParameters.HighContrast ? Appearance.AppTheme.Brush("edge")
            : new System.Windows.Media.LinearGradientBrush(Appearance.AppTheme.Brush("accent").Color, Appearance.AppTheme.Brush("accent-2").Color,
                new Point(0, 0), new Point(1, 1));
        if (border.CanFreeze) border.Freeze();
        foreach (var cell in new[] { DotBubble, NotificationCard, ManualBar, TimerBadgeCard }) cell.BorderBrush = border;
    }

    public void SetTimerBadge(string? time, bool paused = false)
    {
        timerBadgeActive = !string.IsNullOrEmpty(time);
        if (TimerBadgeText.Text != (time ?? "")) TimerBadgeText.Text = time ?? "";
        TimerBadgeText.Opacity = paused ? 0.6 : 1;
        UpdateTimerBadgeVisibility();
    }

    private void UpdateTimerBadgeVisibility()
    {
        bool visible = timerBadgeActive && IsVisible && !menuOpen;
        if (visible && !TimerBadge.IsOpen) EnsureTimerBadgeSpace();
        TimerBadge.IsOpen = visible;
    }

    private void EnsureTimerBadgeSpace()
    {
        if (positioningBadge) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var bounds = NativeWindow.Bounds(handle);
        var work = Forms.Screen.FromHandle(handle).WorkingArea;
        int gap = (int)Math.Ceiling(26 * VisualTreeHelperDpi());
        if (bounds.Bottom + gap <= work.Bottom) return;
        positioningBadge = true;
        try { NativeWindow.MoveWithinWorkArea(handle, bounds.X, work.Bottom - bounds.Height - gap); }
        finally { positioningBadge = false; }
    }

    /// <summary>
    /// Draws a duck notice (7-7a): icon in its colour, Galmuri Mono values, optional badge; the sentence is the tooltip
    /// and screen-reader name. Same suppression as before (hidden, menu open, focus mode).
    /// </summary>
    public bool ShowNotification(Common.Notifications.DuckNotice notice)
    {
        if (!IsVisible || menuOpen || IsNotificationSuppressed || notice is null) return false;
        HideBubble();
        bubblePending = false;
        currentNotice = notice;
        NotificationContent.Children.Clear();
        var icon = new Appearance.LucideIcon { Kind = notice.Icon, Size = 16, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Appearance.LucideIcon.ForegroundProperty, "Theme." + notice.IconColor);
        NotificationContent.Children.Add(icon);
        if (notice.Badge is not null)
        {
            var badge = new Appearance.LucideIcon { Kind = notice.Badge, Size = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            badge.SetResourceReference(Appearance.LucideIcon.ForegroundProperty, "Theme." + (notice.BadgeColor ?? "muted"));
            NotificationContent.Children.Add(badge);
        }
        foreach (var value in notice.Values)
        {
            var text = new System.Windows.Controls.TextBlock { Text = value.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            text.SetResourceReference(System.Windows.Controls.TextBlock.FontFamilyProperty, "Theme.PixelMonoFont");
            text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Theme." + (value.Color ?? "ink"));
            NotificationContent.Children.Add(text);
        }
        NotificationCard.ToolTip = notice.Speech;
        System.Windows.Automation.AutomationProperties.SetName(NotificationCard, notice.Speech);
        NotificationCard.Cursor = notice.Opens == Common.Notifications.DuckNoticeTarget.None ? null : System.Windows.Input.Cursors.Hand;
        NotificationBubble.IsOpen = true;
        // M2 'sub': 6px rise + fade, 160ms; reduced motion shows it at once.
        if (!Appearance.AppTheme.ReducedMotion)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            NotificationCard.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, Appearance.MotionTokens.Sub) { EasingFunction = ease });
            NotificationShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(Appearance.MotionTokens.SlideSmall, 0, Appearance.MotionTokens.Sub) { EasingFunction = ease });
        }
        bubbleTimer.Interval = TimeSpan.FromSeconds(5);
        bubbleTimer.Start();
        return true;
    }

    // Closing: 120ms fade (ease-in), then the bubble is removed; reduced motion removes it at once.
    private void FadeOutNotification()
    {
        bubbleTimer.Stop();
        if (Appearance.AppTheme.ReducedMotion) { HideBubble(); return; }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, Appearance.MotionTokens.Close)
            { EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn } };
        var shown = currentNotice;
        fade.Completed += (_, _) => { if (ReferenceEquals(shown, currentNotice)) HideBubble(); };
        NotificationCard.BeginAnimation(OpacityProperty, fade);
    }

    private void Tick()
    {
        double elapsed = clock.Elapsed.TotalSeconds;
        clock.Restart();
        fractionalMove += Behavior.Tick(elapsed) * VisualTreeHelperDpi();
        var handle = new WindowInteropHelper(this).Handle;
        var bounds = NativeWindow.Bounds(handle);
        int movement = (int)fractionalMove;
        fractionalMove -= movement;
        // Also repairs disconnected-monitor / work-area changes while stationary.
        if (Behavior.State is not (BehaviorState.Pressed or BehaviorState.Dragging) &&
            NativeWindow.MoveWithinWorkArea(handle, bounds.X + movement, bounds.Y))
        { Behavior.Boundary(); fractionalMove = 0; }
        UpdatePose();
        timer.Interval = TimeSpan.FromMilliseconds(Behavior.State == BehaviorState.Walking ? 33 : 100);
    }

    private double VisualTreeHelperDpi() => System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        if (menuOpen) return;
        // The first click already started the greeting; the second opens the glance board without restarting it.
        if (e.ClickCount == 2 && !IsMouseCaptured)
        {
            e.Handled = true;
            DoubleClicked?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (Mode is CompanionMode.Manual or CompanionMode.Dance) SetMode(CompanionMode.Normal);
        greetingClock.Reset();
        storageReactionActive = false; // Pointer interaction owns subsequent poses.
        pressPoint = Forms.Cursor.Position;
        pressBounds = NativeWindow.Bounds(new WindowInteropHelper(this).Handle);
        Behavior.Press();
        fractionalMove = 0;
        if (!CaptureMouse()) Behavior.Cancel();
        UpdatePose();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        if (e.LeftButton != MouseButtonState.Pressed) { CancelInteraction(); return; }
        MovePointer();
    }

    private void MovePointer()
    {
        var point = Forms.Cursor.Position;
        int dx = point.X - pressPoint.X, dy = point.Y - pressPoint.Y;
        if (Math.Abs(dx) >= SystemParameters.MinimumHorizontalDragDistance * VisualTreeHelperDpi() ||
            Math.Abs(dy) >= SystemParameters.MinimumVerticalDragDistance * VisualTreeHelperDpi()) Behavior.Drag();
        if (Behavior.State == BehaviorState.Dragging)
            NativeWindow.MoveWithinWorkArea(new WindowInteropHelper(this).Handle,
                pressBounds.X + dx, pressBounds.Y + dy, followPointer: true);
        UpdatePose();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        MovePointer();
        bool greet = Behavior.State == BehaviorState.Pressed;
        Behavior.Release();
        if (greet) greetingClock.Restart();
        ReleaseMouseCapture();
        UpdatePose();
        e.Handled = true;
    }

    private void UpdatePose()
    {
        if (poseState != Behavior.State)
        {
            poseState = Behavior.State;
            poseMilliseconds = 0;
            motionClock.Restart();
        }
        string clip = Mode == CompanionMode.Manual && moveButtons != MoveButtons.None ? "walk" : Behavior.State switch
        {
            BehaviorState.Walking => "walk",
            BehaviorState.Dragging => "drag",
            BehaviorState.Landing => "land",
            _ => "idle"
        };
        bool effects = IsVisible && !menuOpen && !storageDragOver &&
            (Mode != CompanionMode.Focus || IsGreeting || Behavior.State is BehaviorState.Pressed or BehaviorState.Dragging or BehaviorState.Landing);
        bool animated = effects && motion?.Has(clip) == true && clip != "idle";
        if (motion is not null) Sprite.Source = motion.Frame(animated ? clip : "idle", poseMilliseconds, clip == "walk");
        if (animated && Mode != CompanionMode.Manual) Facing.ScaleX = Behavior.Direction > 0 ? -1 : 1;
        // Held poses stop ticking after the final frame; user input can still replace them immediately.
        bool ticking = effects && ((animated && (clip == "walk" || poseMilliseconds < motion!.Duration(clip))) ||
            IsGreeting || Mode == CompanionMode.Dance || (Mode == CompanionMode.Manual && moveButtons != MoveButtons.None) ||
            (Behavior.Suspended && Behavior.State is BehaviorState.Reacting or BehaviorState.Landing));
        if (ticking && !motionTimer.IsEnabled) { motionClock.Restart(); motionTimer.Start(); }
        else if (!ticking) { motionTimer.Stop(); motionClock.Reset(); }
        InteractionTilt.Angle = InteractionLift.Y = 0;
        CharacterVisual.Opacity = storageDragOver ? 0.65 : Mode == CompanionMode.Focus ? 0.75 : 1;
        if (effects && Mode == CompanionMode.Dance)
        { ApplyPlayPose(CharacterPlayMotion.Dance(playClock.Elapsed.TotalSeconds, Appearance.AppTheme.ReducedMotion)); return; }
        if (effects && IsGreeting)
        { ApplyPlayPose(CharacterPlayMotion.Greeting(greetingClock.Elapsed.TotalSeconds, Appearance.AppTheme.ReducedMotion)); return; }
        if (Mode == CompanionMode.WatchTogether &&
            Behavior.State is not (BehaviorState.Pressed or BehaviorState.Dragging or BehaviorState.Landing))
        {
            (Pose.ScaleX, Pose.ScaleY) = (1.05, 0.85);
            CharacterVisual.Opacity = 1;
            return;
        }
        if (animated || !effects) { (Pose.ScaleX, Pose.ScaleY) = (1, 1); return; }
        // Existing rest/click cues and fallback packs retain simple transforms.
        (Pose.ScaleX, Pose.ScaleY) = Behavior.State switch
        {
            BehaviorState.Resting => (1.05, 0.85),
            BehaviorState.Dragging => (0.9, 1.1),
            BehaviorState.Reacting => (1.08, 1.08),
            BehaviorState.Landing => (1.1, 0.9),
            BehaviorState.Walking => (1.0, 0.97),
            _ => (1.0, 1.0)
        };
    }
}
