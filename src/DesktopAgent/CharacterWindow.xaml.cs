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
    public bool DoNotDisturb { get; private set; }
    public CompanionMode Mode { get; private set; }
    public bool IsNotificationSuppressed => DoNotDisturb || Mode == CompanionMode.Focus;
    public bool IsDotBubbleVisible => DotBubble.Visibility == Visibility.Visible;
    private bool bubblePending;

    public event EventHandler? NotificationSuppressionChanged;

    public void SetMode(CompanionMode mode)
    {
        if (Mode == mode) return;
        bool wasSuppressed = IsNotificationSuppressed;
        Mode = mode;
        bubblePending = mode == CompanionMode.WatchTogether;
        UpdateActivity();
        RaiseNotificationSuppressionChanged(wasSuppressed);
    }

    public void ToggleMode(CompanionMode mode) =>
        SetMode(mode != CompanionMode.Normal && Mode == mode ? CompanionMode.Normal : mode);

    public void ToggleDoNotDisturb()
    {
        bool wasSuppressed = IsNotificationSuppressed;
        DoNotDisturb = !DoNotDisturb;
        UpdateActivity();
        RaiseNotificationSuppressionChanged(wasSuppressed);
    }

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
            storageDragOver = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = storageDragOver ? DragDropEffects.Link : DragDropEffects.None;
            CharacterVisual.Opacity = storageDragOver ? 0.65 : 1;
            ToolTip = storageDragOver ? "펫 창고에 등록 범위 확인 · 원본 유지" : null;
            UpdateActivity();
            e.Handled = true;
        };
        DragLeave += (_, _) => EndStorageDrag();
        Drop += async (_, e) =>
        {
            e.Handled = true;
            EndStorageDrag();
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                await ((App)Application.Current).Storage.Show().PreviewAsync(paths);
        };
        SourceInitialized += (_, _) =>
            NativeWindow.Configure(new WindowInteropHelper(this).Handle);
        ContentRendered += (_, _) => ReturnToPrimaryScreen();
        timer.Tick += (_, _) => Tick();
        motionTimer.Tick += (_, _) =>
        {
            double seconds = Math.Min(motionClock.Elapsed.TotalSeconds, 0.1);
            motionClock.Restart();
            if (!timer.IsEnabled) Behavior.Tick(seconds);
            poseMilliseconds += seconds * 1000;
            UpdatePose();
        };
        bubbleTimer.Tick += (_, _) => HideBubble();
        IsVisibleChanged += (_, _) => UpdateActivity();
        Closed += (_, _) => { DisconnectStorageFeedback(); timer.Stop(); motionTimer.Stop(); motionClock.Reset(); HideBubble(); };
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
        if (open) CancelInteraction();
        UpdateActivity();
    }

    private void CancelInteraction()
    {
        Behavior.Cancel();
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
        if (!CanShowStorageReaction) ClearStorageReaction();
        Behavior.Suspended = !IsVisible || menuOpen || storageDragOver || DoNotDisturb || Mode != CompanionMode.Normal;
        if (Behavior.Suspended) { CancelInteraction(); timer.Stop(); clock.Reset(); }
        else { clock.Restart(); timer.Interval = TimeSpan.FromMilliseconds(100); timer.Start(); }
        if (!storageBubble && (!IsVisible || menuOpen || DoNotDisturb || Mode != CompanionMode.WatchTogether))
        {
            HideBubble();
            if (DoNotDisturb || Mode != CompanionMode.WatchTogether) bubblePending = false;
        }
        else if (!storageBubble && bubblePending)
        {
            bubblePending = false;
            DotBubble.Visibility = Visibility.Visible;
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
        BubbleDots.Visibility = Visibility.Visible;
        if (!storageDragOver) ToolTip = null;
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
        if (DoNotDisturb) Behavior.Cancel();
        else Behavior.Release();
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
        string clip = Behavior.State switch
        {
            BehaviorState.Walking => "walk",
            BehaviorState.Dragging => "drag",
            BehaviorState.Landing => "land",
            _ => "idle"
        };
        bool effects = IsVisible && !menuOpen && !DoNotDisturb;
        bool animated = effects && motion?.Has(clip) == true && clip != "idle";
        if (motion is not null) Sprite.Source = motion.Frame(animated ? clip : "idle", poseMilliseconds, clip == "walk");
        if (animated) Facing.ScaleX = Behavior.Direction > 0 ? -1 : 1;
        // Held poses stop ticking after the final frame; user input can still replace them immediately.
        bool ticking = effects && ((animated && (clip == "walk" || poseMilliseconds < motion!.Duration(clip))) ||
            (Behavior.Suspended && Behavior.State is BehaviorState.Reacting or BehaviorState.Landing));
        if (ticking && !motionTimer.IsEnabled) { motionClock.Restart(); motionTimer.Start(); }
        else if (!ticking) { motionTimer.Stop(); motionClock.Reset(); }
        if (Mode == CompanionMode.WatchTogether &&
            Behavior.State is not (BehaviorState.Pressed or BehaviorState.Dragging or BehaviorState.Landing))
        {
            (Pose.ScaleX, Pose.ScaleY) = (1.05, 0.85);
            CharacterVisual.Opacity = 1;
            return;
        }
        CharacterVisual.Opacity = storageDragOver ? 0.65 : Mode == CompanionMode.Focus ? 0.75 : 1;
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
