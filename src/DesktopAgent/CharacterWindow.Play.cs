using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopAgent.Character;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class CharacterWindow
{
    private MoveButtons moveButtons;
    private IntPtr previousForeground;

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
            ManualBar.Visibility = IsMouseOver ? Visibility.Visible : Visibility.Collapsed;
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
        locomotion.Reset();
        ManualBar.Visibility = Visibility.Collapsed;
        var handle = new WindowInteropHelper(this).Handle;
        if (wasManual && handle != IntPtr.Zero)
        {
            NativeWindow.SetKeyboardInput(handle, false);
            Focusable = false;
            NativeWindow.RestoreForeground(previousForeground, handle);
        }
    }

    private void OnPlayKeyDown(object sender, KeyEventArgs e)
    {
        if (Mode != CompanionMode.Manual || !IsActive || menuOpen) return;
        if (e.Key == Key.Escape) { e.Handled = true; SetMode(CompanionMode.Normal); return; }
        MoveButtons button = ButtonFor(e.Key);
        if (button == MoveButtons.None) return;
        moveButtons |= button;
        Director.SetManualMoving(true, button == MoveButtons.Left ? -1 : button == MoveButtons.Right ? 1 : 0);
        Render();
        e.Handled = true;
    }

    private void OnPlayKeyUp(object sender, KeyEventArgs e)
    {
        if (Mode != CompanionMode.Manual) return;
        MoveButtons button = ButtonFor(e.Key);
        if (button == MoveButtons.None) return;
        moveButtons &= ~button;
        if (moveButtons == MoveButtons.None) locomotion.Reset();
        Director.SetManualMoving(moveButtons != MoveButtons.None);
        Render(); e.Handled = true;
    }

    private static MoveButtons ButtonFor(Key key) => key switch
    {
        Key.Left => MoveButtons.Left, Key.Right => MoveButtons.Right,
        Key.Up => MoveButtons.Up, Key.Down => MoveButtons.Down, _ => MoveButtons.None
    };
}
