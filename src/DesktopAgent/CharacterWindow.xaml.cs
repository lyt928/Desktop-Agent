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
    private bool sheetLoaded, rendered, entranceStarted;
    // Start entrance: the window never leaves the screen (a transparent WPF window does not redraw the part that was
    // off-screen, which cut off the tail). It widens to the work-area edge and the duck slides in inside it.
    private readonly System.Windows.Media.TranslateTransform entranceShift = new();
    private double duckSize = 96;
    private static double Now => Environment.TickCount64 / 1000.0;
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
            if (storageDragOver) Director.React(DuckReaction.Catch, Now); else Director.EndHold(DuckReaction.Catch);
            ToolTip = storageDragOver ? "놓으면 할 일을 선택할 수 있어요" : null;
            UpdateActivity();
            e.Handled = true;
        };
        DragLeave += (_, _) => EndStorageDrag();
        Drop += (_, e) =>
        {
            e.Handled = true;
            EndStorageDrag();
            // The drop data is only valid now, so the window opens while the duck eats.
            if (Director.React(DuckReaction.Eat, Now)) Render();
            Features.QuickActions.QuickDropWindow.Open(this, e.Data);
        };
        // Hidden and already at its usual place before the first frame, so nothing flashes at the default position.
        CharacterVisual.Visibility = Visibility.Hidden;
        CharacterVisual.RenderTransform = entranceShift;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            NativeWindow.Configure(handle);
            NativeWindow.PlaceOnPrimaryScreen(handle);
        };
        ContentRendered += (_, _) => { rendered = true; StartWhenReady(); };
        frameTimer.Tick += (_, _) => Step();
        DuckReactions.Sent += OnReactionSent;
        Closed += (_, _) => DuckReactions.Sent -= OnReactionSent;
        _ = DuckSound.LoadAsync();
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
        MouseLeave += (_, _) => { ManualBar.Visibility = Visibility.Collapsed; Director.HoverEnd(); };
        Deactivated += (_, _) => { if (Mode == CompanionMode.Manual) SetMode(CompanionMode.Normal); };
        MouseLeftButtonDown += OnPress;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnRelease;
        LostMouseCapture += (_, _) =>
        {
            if (Director.Activity is DuckActivity.Pressed or DuckActivity.Dragging) Director.Cancel();
            Render();
        };
        SetUpToolBar();
        AssetLoad = LoadCharacterAsync();
    }

    private async Task LoadCharacterAsync()
    {
        var (loaded, status) = await SpriteSheet.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Character"));
        sheet = loaded;
        if (loaded is not null) feetCenterX = loaded.FeetCenterX;
        Director.UseSheet(loaded?.Data);
        Placeholder.Visibility = loaded is null ? Visibility.Visible : Visibility.Collapsed;
        Sprite.Visibility = loaded is null ? Visibility.Collapsed : Visibility.Visible;
        AssetStatus = status;
        Title = $"Desktop Agent · {AssetStatus}";
        ApplyPixelSize();
        sheetLoaded = true;
        StartWhenReady();
    }

    /// <summary>
    /// App start (§7): once the sheet is loaded and the window has rendered, the duck walks in from the right edge of
    /// the primary work area to its usual place, then greets. Reduced motion: placed at once, then greets.
    /// Pinned last time (§12): back at the saved place without the walk, greets, then sits down.
    /// </summary>
    private void StartWhenReady()
    {
        if (!sheetLoaded || !rendered || entranceStarted) return;
        entranceStarted = true;
        // Runs after the pixel-size change has reached the window handle.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(async () =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            ReturnToPrimaryScreen();
            bool pinned = await RestorePinnedAsync(handle);
            if (handle == IntPtr.Zero || !IsVisible || menuOpen || pinned || Appearance.AppTheme.ReducedMotion)
            {
                if (handle != IntPtr.Zero && IsVisible && !menuOpen) Director.Greet();
                CharacterVisual.Visibility = Visibility.Visible;
                Render();
                return;
            }
            // PlaceOnPrimaryScreen leaves 24 physical pixels to the right edge; widen into them and start the duck
            // just past the window's right edge, where the window bounds hide it.
            // Order matters: a transparent window redraws at once when its size changes, so the duck must already be
            // pushed out before the resize, and shown only last — otherwise it flashes at its usual place for a frame.
            double wide = duckSize + 24 / VisualTreeHelperDpi();
            entranceShift.X = wide;
            Director.StartEntrance();
            Width = wide;
            CharacterVisual.Visibility = Visibility.Visible;
            Render();
        }));
    }

    /// <summary>A feature reported a moment (§7). Sound plays even if a higher-priority move keeps the body busy.</summary>
    public void Alert(DuckReaction reaction)
    {
        if (Director.React(reaction, Now)) Render();
        if (DuckReactions.HasSound(reaction) && IsVisible && Mode != CompanionMode.Focus) DuckSound.Play(reaction);
    }

    private void OnReactionSent(DuckReaction reaction)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Alert(reaction)));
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
        Width = Height = duckSize = size;
        Sprite.Width = Sprite.Height = size;
    }

    /// <summary>Back to the duck-sized window (arrived, or the entrance was cut by a press, the menu, ...).</summary>
    private void EndEntrance()
    {
        if (entranceShift.X == 0 && Width == duckSize) return;
        entranceShift.X = 0;
        Width = duckSize;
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
        Director.EndHold(DuckReaction.Catch);
        UpdateActivity();
    }

    private void UpdateActivity()
    {
        if ((!IsVisible && Mode is CompanionMode.Manual or CompanionMode.Dance) || Director.ModeExpired)
        { SetMode(CompanionMode.Normal); return; }
        UpdateTimerBadgeVisibility();
        if (!CanShowStorageReaction) ClearStorageReaction();
        if (!CanShowToolBar) HideToolBar();
        // Rule 7: hidden or menu open -> life and reactions stop; a held press is let go.
        // (A file over the duck is no longer quiet: the duck answers it with `catch`.)
        bool quiet = !IsVisible || menuOpen;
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
        Director.SetBubble(false);
        currentNotice = null;
    }

    // B2 border (accent → accent-2, 1px) on every bubble cell; the plain edge in high contrast. Repainted on theme change.
    private void PaintChrome()
    {
        System.Windows.Media.Brush border = SystemParameters.HighContrast ? Appearance.AppTheme.Brush("edge")
            : new System.Windows.Media.LinearGradientBrush(Appearance.AppTheme.Brush("accent").Color, Appearance.AppTheme.Brush("accent-2").Color,
                new Point(0, 0), new Point(1, 1));
        if (border.CanFreeze) border.Freeze();
        foreach (var cell in new[] { DotBubble, NotificationCard, ManualBar, TimerBadgeCard, ToolBarCard }) cell.BorderBrush = border;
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
        bool visible = timerBadgeActive && IsVisible && !menuOpen && !ToolBarPopup.IsOpen;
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
        Director.SetBubble(true);
        if (notice.Opens == Common.Notifications.DuckNoticeTarget.Timer) Alert(DuckReaction.TimerDone);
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
        Director.SetUserIdle(NativeWindow.InputIdleSeconds());
        double walk = Director.Tick(seconds);
        var handle = new WindowInteropHelper(this).Handle;
        if (Director.Activity == DuckActivity.Entering)
        {
            entranceShift.X = Math.Max(0, entranceShift.X + walk);
            if (entranceShift.X <= 0) { EndEntrance(); Director.Arrived(); }
        }
        else if (Mode == CompanionMode.Manual)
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

    /// <summary>Shows the director's current frame and facing.</summary>
    private void Render()
    {
        if (Director.Activity != DuckActivity.Entering) EndEntrance();
        if (sheet is not null && Director.Animator is { } animator) Sprite.Source = sheet.Frames[animator.Frame];
        Facing.ScaleX = Director.Direction > 0 ? -1 : 1;
        CharacterVisual.Opacity = Mode == CompanionMode.Focus ? 0.75 : 1;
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
            Director.Poke(Now); // keeps counting: more clicks after the dashboard opens → sulk
            DoubleClicked?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (Mode is CompanionMode.Manual or CompanionMode.Dance) SetMode(CompanionMode.Normal);
        storageReactionActive = false; // Pointer interaction owns subsequent poses.
        pressPoint = Forms.Cursor.Position;
        pressBounds = NativeWindow.Bounds(new WindowInteropHelper(this).Handle);
        Director.Press(Now);
        locomotion.Reset();
        if (!CaptureMouse()) Director.Cancel();
        Render();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured)
        {
            // Rubbing left and right over the duck pets it. Screen coordinates, so a walking duck under a still pointer is not a rub.
            if (e.LeftButton == MouseButtonState.Released && Director.Hover(Forms.Cursor.Position.X / VisualTreeHelperDpi(), Now)) Render();
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) { CancelInteraction(); return; }
        MovePointer();
    }

    private void MovePointer()
    {
        var point = Forms.Cursor.Position;
        int dx = point.X - pressPoint.X, dy = point.Y - pressPoint.Y;
        if (Math.Abs(dx) >= SystemParameters.MinimumHorizontalDragDistance * VisualTreeHelperDpi() ||
            Math.Abs(dy) >= SystemParameters.MinimumVerticalDragDistance * VisualTreeHelperDpi()) Director.Drag();
        if (Director.Activity == DuckActivity.Dragging) HideToolBar();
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
        if (IsMouseOver) ShowToolBar(); // back after a drag, if the pointer is still on the duck
        e.Handled = true;
    }
}
