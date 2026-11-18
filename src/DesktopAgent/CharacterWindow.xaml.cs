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
    public bool IsPlaceholder => sheet is null;
    /// <summary>Decides what the duck does; this window only shows it and passes input on.</summary>
    public DuckDirector Director { get; }
    private readonly Locomotion locomotion = new();
    private SpriteSheet? sheet;
    // One clock drives frames, life timing and walking: 33 ms while something moves, 100 ms while still, off when nothing is scheduled.
    private readonly DispatcherTimer frameTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch frameClock = new();
    private readonly DispatcherTimer bubbleTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private System.Drawing.Point pressPoint;
    private System.Drawing.Rectangle pressBounds;
    private bool menuOpen;
    private bool storageDragOver;
    public CompanionMode Mode => Director.Mode;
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
        if (IsMouseCaptured) ReleaseMouseCapture();
        Director.SetMode(mode);
        EndPlayInput(wasManual);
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
        Director = new DuckDirector(random);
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
        frameTimer.Tick += (_, _) => Step();
        DpiChanged += (_, _) => ApplyPixelSize();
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
        Closed += (_, _) => { EndPlayInput(Mode == CompanionMode.Manual); DisconnectStorageFeedback(); frameTimer.Stop(); frameClock.Reset(); HideBubble();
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
            if (Director.Activity is DuckActivity.Pressed or DuckActivity.Dragging) Director.Cancel();
            Render();
        };
        AssetLoad = LoadCharacterAsync();
    }

    private async Task LoadCharacterAsync()
    {
        var (loaded, status) = await SpriteSheet.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
        sheet = loaded;
        Director.UseSheet(loaded?.Data);
        Placeholder.Visibility = loaded is null ? Visibility.Visible : Visibility.Collapsed;
        Sprite.Visibility = loaded is null ? Visibility.Collapsed : Visibility.Visible;
        AssetStatus = status;
        Title = $"Desktop Agent · {AssetStatus}";
        ApplyPixelSize();
        ReturnToPrimaryScreen();
    }

    /// <summary>
    /// Window = 48 × k physical pixels, k = round(2 × display scale): every art pixel is a whole k×k block,
    /// drawn nearest-neighbour (100% → 96 px, 125%/150% → 144 px, 175%/200% → 192 px).
    /// </summary>
    private void ApplyPixelSize()
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        int k = Math.Max(1, (int)Math.Round(2 * scale, MidpointRounding.AwayFromZero));
        double size = SpriteSheetData.Size * k / scale;
        Width = Height = size;
        Sprite.Width = Sprite.Height = size;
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
        Director.Cancel();
        if (IsMouseCaptured) ReleaseMouseCapture();
        locomotion.Reset();
        Render();
    }

    private void EndStorageDrag()
    {
        storageDragOver = false;
        ToolTip = null;
        UpdateActivity();
    }

    private void UpdateActivity()
    {
        if ((!IsVisible && Mode is CompanionMode.Manual or CompanionMode.Dance) || Director.ModeExpired)
        { SetMode(CompanionMode.Normal); return; }
        UpdateTimerBadgeVisibility();
        if (!CanShowStorageReaction) ClearStorageReaction();
        // Rule 7: hidden, menu open or a file over the duck -> life and reactions stop; a held press is let go.
        bool quiet = !IsVisible || menuOpen || storageDragOver;
        if (quiet && !Director.Quiet && IsMouseCaptured) ReleaseMouseCapture();
        Director.SetQuiet(quiet);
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
        Render();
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

    private void Step()
    {
        double seconds = frameClock.Elapsed.TotalSeconds;
        frameClock.Restart();
        if (Director.ModeExpired) { SetMode(CompanionMode.Normal); return; }
        double walk = Director.Tick(seconds);
        var handle = new WindowInteropHelper(this).Handle;
        if (Mode == CompanionMode.Manual)
        {
            if (IsActive && !menuOpen && moveButtons != MoveButtons.None)
            {
                var (x, y) = Locomotion.Manual(moveButtons, seconds);
                locomotion.Step(handle, x, y, VisualTreeHelperDpi(), out int dx);
                if (dx != 0) Director.SetManualMoving(true, dx);
            }
        }
        // Rule 3: only walking moves the window. The step also pulls the duck back if the work area changed.
        else if (Mode == CompanionMode.Normal && !Director.Quiet &&
                 Director.Activity is not (DuckActivity.Pressed or DuckActivity.Dragging) &&
                 locomotion.Step(handle, walk, 0, VisualTreeHelperDpi(), out _))
            Director.Boundary();
        Render();
    }

    /// <summary>Shows the director's current frame, facing and (until the art exists) stand-in pose.</summary>
    private void Render()
    {
        if (sheet is not null && Director.Animator is { } animator) Sprite.Source = sheet.Frames[animator.Frame];
        Facing.ScaleX = Director.Direction > 0 ? -1 : 1;
        CharacterVisual.Opacity = storageDragOver ? 0.65 : Mode == CompanionMode.Focus ? 0.75 : 1;
        var pose = StandInPose.For(Director.StandIn, Director.StandInSeconds, Appearance.AppTheme.ReducedMotion);
        (Pose.ScaleX, Pose.ScaleY) = (pose.ScaleX, pose.ScaleY);
        InteractionTilt.Angle = pose.Angle;
        InteractionLift.Y = pose.Lift;
        if (!Director.NeedsTime) { frameTimer.Stop(); frameClock.Reset(); return; }
        var interval = TimeSpan.FromMilliseconds(Director.IsStill ? 100 : 33);
        if (frameTimer.Interval != interval) frameTimer.Interval = interval;
        if (!frameTimer.IsEnabled) { frameClock.Restart(); frameTimer.Start(); }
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
        storageReactionActive = false; // Pointer interaction owns subsequent poses.
        pressPoint = Forms.Cursor.Position;
        pressBounds = NativeWindow.Bounds(new WindowInteropHelper(this).Handle);
        Director.Press();
        locomotion.Reset();
        if (!CaptureMouse()) Director.Cancel();
        Render();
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
            Math.Abs(dy) >= SystemParameters.MinimumVerticalDragDistance * VisualTreeHelperDpi()) Director.Drag();
        if (Director.Activity == DuckActivity.Dragging)
            NativeWindow.MoveWithinWorkArea(new WindowInteropHelper(this).Handle,
                pressBounds.X + dx, pressBounds.Y + dy, followPointer: true);
        Render();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        MovePointer();
        Director.Release();
        ReleaseMouseCapture();
        Render();
        e.Handled = true;
    }
}
