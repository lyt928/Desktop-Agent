using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopAgent.Character;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class CharacterWindow
{
    private readonly Stopwatch playClock = new();
    private readonly Stopwatch greetingClock = new();
    private MoveButtons moveButtons;
    private double manualFractionX, manualFractionY;
    private IntPtr previousForeground;
    public bool IsGreeting => greetingClock.IsRunning && greetingClock.Elapsed.TotalSeconds < CharacterPlayMotion.GreetingSeconds;
    public double DanceElapsed => Mode == CompanionMode.Dance ? playClock.Elapsed.TotalSeconds : 0;

    public void ToggleManualControl()
    {
        if (Mode == CompanionMode.Manual) { SetMode(CompanionMode.Normal); return; }
        if (!IsVisible) Show();
        previousForeground = NativeWindow.Foreground;
        SetMode(CompanionMode.Manual);
        Focusable = true;
        NativeWindow.SetKeyboardInput(new WindowInteropHelper(this).Handle, true);
        if (!Activate() && !IsActive) { SetMode(CompanionMode.Normal); return; }
        // WPF completes native activation before it can accept keyboard focus.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (Mode != CompanionMode.Manual || !IsVisible || menuOpen) return;
            if (!IsActive) { SetMode(CompanionMode.Normal); return; }
            Keyboard.Focus(this);
            if (!IsKeyboardFocusWithin) { SetMode(CompanionMode.Normal); return; }
            ManualHint.IsOpen = true;
            EndManualButton.Visibility = IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
        }));
    }

    public void StartDance()
    {
        if (Mode == CompanionMode.Dance) { SetMode(CompanionMode.Normal); return; }
        if (!IsVisible) Show();
        SetMode(CompanionMode.Dance);
    }

    private void EndPlayInput(bool wasManual)
    {
        moveButtons = MoveButtons.None;
        manualFractionX = manualFractionY = 0;
        playClock.Reset(); greetingClock.Reset();
        ManualHint.IsOpen = false;
        EndManualButton.Visibility = Visibility.Collapsed;
        var handle = new WindowInteropHelper(this).Handle;
        if (wasManual && handle != IntPtr.Zero)
        {
            NativeWindow.SetKeyboardInput(handle, false);
            Focusable = false;
            NativeWindow.RestoreForeground(previousForeground, handle);
        }
        InteractionTilt.Angle = InteractionLift.Y = 0;
    }

    private void OnPlayKeyDown(object sender, KeyEventArgs e)
    {
        if (Mode != CompanionMode.Manual || !IsActive || menuOpen) return;
        if (e.Key == Key.Escape) { e.Handled = true; SetMode(CompanionMode.Normal); return; }
        MoveButtons button = ButtonFor(e.Key);
        if (button == MoveButtons.None) return;
        moveButtons |= button;
        UpdatePose();
        e.Handled = true;
    }

    private void OnPlayKeyUp(object sender, KeyEventArgs e)
    {
        if (Mode != CompanionMode.Manual) return;
        MoveButtons button = ButtonFor(e.Key);
        if (button == MoveButtons.None) return;
        moveButtons &= ~button;
        if (moveButtons == MoveButtons.None) manualFractionX = manualFractionY = 0;
        UpdatePose(); e.Handled = true;
    }

    private static MoveButtons ButtonFor(Key key) => key switch
    {
        Key.Left => MoveButtons.Left, Key.Right => MoveButtons.Right,
        Key.Up => MoveButtons.Up, Key.Down => MoveButtons.Down, _ => MoveButtons.None
    };

    private bool AdvancePlayFrame(double seconds)
    {
        if (Mode == CompanionMode.Dance && playClock.Elapsed.TotalSeconds >= CharacterPlayMotion.DanceSeconds)
        { SetMode(CompanionMode.Normal); return true; }
        if (Mode == CompanionMode.Manual && IsActive && !menuOpen)
        {
            var delta = CharacterPlayMotion.Movement(moveButtons, seconds);
            manualFractionX += delta.X * VisualTreeHelperDpi();
            manualFractionY += delta.Y * VisualTreeHelperDpi();
            int dx = (int)manualFractionX, dy = (int)manualFractionY;
            manualFractionX -= dx; manualFractionY -= dy;
            if (dx != 0 || dy != 0)
            {
                var handle = new WindowInteropHelper(this).Handle;
                var bounds = NativeWindow.Bounds(handle);
                NativeWindow.MoveWithinWorkArea(handle, bounds.X + dx, bounds.Y + dy);
                if (dx != 0) Facing.ScaleX = dx > 0 ? -1 : 1;
            }
        }
        return false;
    }

    private void ApplyPlayPose(PlayPose pose)
    {
        (Pose.ScaleX, Pose.ScaleY) = (pose.ScaleX, pose.ScaleY);
        InteractionTilt.Angle = pose.Angle;
        InteractionLift.Y = pose.Lift;
    }
}
