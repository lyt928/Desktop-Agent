using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent;
using DesktopAgent.Character;
using DesktopAgent.Platform;

internal static class CharacterInteractionTests
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData { [FieldOffset(0)] public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr handle, uint flags);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);

    private static async Task ClickCharacterAsync(CharacterWindow pet)
    {
        var previous = System.Windows.Forms.Cursor.Position;
        var point = pet.PointToScreen(new Point(50, 50));
        try
        {
            if (!SetCursorPos((int)point.X, (int)point.Y) ||
                GetAncestor(WindowFromPoint(new NativePoint { X = (int)point.X, Y = (int)point.Y }), 2) != new WindowInteropHelper(pet).Handle)
                throw new InvalidOperationException($"T29 native click target mismatch: target={WindowFromPoint(new NativePoint { X = (int)point.X, Y = (int)point.Y })}, own={new WindowInteropHelper(pet).Handle}, point={point}, bounds={NativeWindow.Bounds(new WindowInteropHelper(pet).Handle)}");
            var down = new Input { Data = new InputData { Mouse = new MouseInput { Flags = 2 } } };
            if (SendInput(1, [down], Marshal.SizeOf<Input>()) != 1) throw new InvalidOperationException("T29 native click unavailable");
            await Task.Delay(80);
            Check(pet.Behavior.State == BehaviorState.Pressed && pet.IsMouseCaptured,
                $"native mouse down begins the greeting gesture (state={pet.Behavior.State}, capture={pet.IsMouseCaptured})");
        }
        finally
        {
            var up = new Input { Data = new InputData { Mouse = new MouseInput { Flags = 4 } } };
            SendInput(1, [up], Marshal.SizeOf<Input>());
            await Task.Delay(30);
            SetCursorPos(previous.X, previous.Y);
        }
    }
    private static void Check(bool pass, string message)
    { if (!pass) throw new InvalidOperationException("T29: " + message); Console.WriteLine("PASS T29: " + message); }

    private static KeyEventArgs SendKey(CharacterWindow pet, Key key, bool down)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(pet), Environment.TickCount, key)
        { RoutedEvent = down ? Keyboard.PreviewKeyDownEvent : Keyboard.PreviewKeyUpEvent };
        pet.RaiseEvent(e); return e;
    }

    public static async Task RunAsync(CharacterWindow pet)
    {
        var diagonal = CharacterPlayMotion.Movement(MoveButtons.Right | MoveButtons.Up, .05);
        Check(Math.Abs(Math.Sqrt(diagonal.X * diagonal.X + diagonal.Y * diagonal.Y) - 7.5) < .001,
            "diagonal movement has the same speed as a single arrow");
        Check(CharacterPlayMotion.Movement(MoveButtons.Left | MoveButtons.Right, .1) == (0, 0), "opposing arrows cancel");
        Check(CharacterPlayMotion.Movement(MoveButtons.Down, 60) == (0, 15), "dispatcher stalls cannot teleport manual character");
        Check(CharacterPlayMotion.Dance(10, false) == new PlayPose(1, 1), "ten-second dance ends at an exact neutral pose");
        Check(CharacterPlayMotion.Dance(.14, false).Lift < 0 && CharacterPlayMotion.Dance(.4, false).ScaleY < 1,
            "dance alternates springy lift and squash");
        var reduced = CharacterPlayMotion.Dance(.14, true);
        Check(reduced.Angle == 0 && reduced.Lift == 0 && Math.Abs(reduced.ScaleY - 1) < .02,
            "reduced motion retains gentle feedback without jumping or tilting");

        await pet.AssetLoad;
        pet.Show(); pet.SetMenuOpen(false); pet.SetMode(CompanionMode.Normal);
        var handle = new WindowInteropHelper(pet).Handle;
        var frames = new List<BitmapSource>();
        var exit = (Button)pet.FindName("EndManualButton");
        var foregroundWindow = new Window { Width = 180, Height = 90, Title = "T29 isolated input target", ShowInTaskbar = false };
        bool? oldMotion = DesktopAgent.Appearance.AppTheme.MotionOverride;
        DesktopAgent.Appearance.AppTheme.MotionOverride = false;
        try
        {
            foregroundWindow.Show(); foregroundWindow.Activate(); await Task.Delay(60);
            pet.ToggleManualControl(); await Task.Delay(80);
            Check(pet.Mode == CompanionMode.Manual && pet.IsActive && pet.IsKeyboardFocusWithin,
                $"explicit manual action activates and focuses the actual character window (mode={pet.Mode}, active={pet.IsActive}, focus={pet.IsKeyboardFocusWithin})");
            Check((GetWindowLongPtr(handle, -20).ToInt64() & 0x08000000) == 0 && !pet.IsBehaviorTimerRunning,
                "manual mode alone enables native keyboard activation and suspends roaming");
            Check(!SendKey(pet, Key.A, true).Handled, "unrelated keys are not intercepted");
            var bounds = NativeWindow.Bounds(handle);
            var work = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            NativeWindow.MoveWithinWorkArea(handle, work.Left + (work.Width - bounds.Width) / 2, work.Top + (work.Height - bounds.Height) / 2);
            bounds = NativeWindow.Bounds(handle);
            Check(SendKey(pet, Key.Left, true).Handled, "focused manual mode handles arrow key down");
            await Task.Delay(180); SendKey(pet, Key.Left, false);
            var moved = NativeWindow.Bounds(handle);
            Check(moved.X < bounds.X && moved.Y == bounds.Y, "held arrow moves the actual native character window");
            await Task.Delay(100);
            Check(NativeWindow.Bounds(handle) == moved && !pet.IsMotionTimerRunning, "key release stops movement and idle input timer");
            NativeWindow.MoveWithinWorkArea(handle, work.Left, moved.Y);
            SendKey(pet, Key.Left, true); await Task.Delay(80); SendKey(pet, Key.Left, false);
            Check(NativeWindow.Bounds(handle).Left == work.Left, "manual input stays inside the current monitor work area");
            NativeWindow.MoveWithinWorkArea(handle, work.Left + work.Width / 2, moved.Y);
            pet.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            pet.UpdateLayout();
            Check(exit.IsVisible && !exit.Focusable, "hover reveals an exit button without taking keyboard focus");
            frames.Add(Render(pet));
            exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(pet.Mode == CompanionMode.Normal && !exit.IsVisible && !pet.Focusable &&
                (GetWindowLongPtr(handle, -20).ToInt64() & 0x08000000) != 0,
                "hover exit restores roaming and the non-activating native style");

            pet.ToggleManualControl(); SendKey(pet, Key.Up, true); await Task.Delay(60);
            SendKey(pet, Key.Escape, true);
            Check(pet.Mode == CompanionMode.Normal && !exit.IsVisible, "Escape exits manual mode even with an arrow held");
            pet.ToggleManualControl(); SendKey(pet, Key.Right, true);
            foregroundWindow.Activate(); await Task.Delay(80);
            Check(pet.Mode == CompanionMode.Normal && !pet.Focusable, "switching to another window releases manual input");
            pet.ToggleManualControl(); pet.SetMenuOpen(true);
            Check(pet.Mode == CompanionMode.Normal && !pet.IsMotionTimerRunning, "opening a menu cancels manual input and held keys");
            pet.SetMenuOpen(false);

            var tilt = (RotateTransform)pet.FindName("InteractionTilt");
            await ClickCharacterAsync(pet); await Task.Delay(160);
            Check(pet.IsGreeting && Math.Abs(tilt.Angle) > 1, $"native light left click renders a brief nod greeting (state={pet.Behavior.State}, captured={pet.IsMouseCaptured}, greeting={pet.IsGreeting}, angle={tilt.Angle:F1})");
            frames.Add(Render(pet));
            await Task.Delay(700);
            Check(!pet.IsGreeting && tilt.Angle == 0, "greeting finishes without moving or accumulating animation");

            pet.SetMode(CompanionMode.Focus); pet.SetTimerBadge("00:00:42");
            Check(pet.IsNotificationSuppressed && !pet.ShowNotification("synthetic") && pet.IsTimerBadgeVisible,
                "focus suppresses notifications but preserves the running timer display");
            pet.StartDance();
            Check(pet.Mode == CompanionMode.Dance && !pet.IsNotificationSuppressed, "dance explicitly leaves focus mode");
            pet.SetTimerBadge(null);
            var position = NativeWindow.Bounds(handle);
            await Task.Delay(140); frames.Add(Render(pet));
            Check(Math.Abs(tilt.Angle) > .1 && pet.IsMotionTimerRunning, "real dispatcher animates the dance pose");
            await Task.Delay(260); frames.Add(Render(pet));
            pet.SetMenuOpen(true);
            Check(!pet.IsMotionTimerRunning && tilt.Angle == 0, "menu temporarily suppresses dance rendering");
            pet.SetMenuOpen(false); await Task.Delay(90); frames.Add(Render(pet));
            Check(pet.Mode == CompanionMode.Dance && NativeWindow.Bounds(handle) == position, "dance resumes without moving the native window");
            await Task.Delay(9750);
            Check(pet.Mode == CompanionMode.Normal && tilt.Angle == 0 && !pet.IsMotionTimerRunning,
                "actual ten-second dance returns to normal without a retained timer");
            pet.StartDance(); pet.StartDance();
            Check(pet.Mode == CompanionMode.Normal, "second dance action stops playback instead of stacking");
            pet.StartDance(); pet.SetMode(CompanionMode.Focus);
            Check(pet.Mode == CompanionMode.Focus && !pet.IsMotionTimerRunning, "focus interrupts dance immediately");
            pet.SetMode(CompanionMode.Normal);
            pet.StartDance(); pet.Hide();
            Check(pet.Mode == CompanionMode.Normal && !pet.IsMotionTimerRunning && !exit.IsVisible, "hide cancels play and hides interaction affordances");
            pet.Show();
            Check(pet.Mode == CompanionMode.Normal, "show never restarts a hidden dance or manual session");
            SaveFrames(frames);
        }
        finally
        {
            pet.SetMode(CompanionMode.Normal); pet.SetMenuOpen(false); pet.SetTimerBadge(null);
            pet.ReleaseMouseCapture(); pet.Show(); foregroundWindow.Close();
            DesktopAgent.Appearance.AppTheme.MotionOverride = oldMotion;
        }
    }

    private static BitmapSource Render(FrameworkElement element)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element); bitmap.Freeze(); return bitmap;
    }

    private static void SaveFrames(List<BitmapSource> frames)
    {
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawRectangle(Brushes.SlateGray, null, new Rect(0, 0, frames.Count * 192, 192));
            for (int i = 0; i < frames.Count; i++) draw.DrawImage(frames[i], new Rect(i * 192, 0, 192, 192));
        }
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        var sheet = new RenderTargetBitmap(frames.Count * 192, 192, 96, 96, PixelFormats.Pbgra32); sheet.Render(visual);
        var output = new PngBitmapEncoder(); output.Frames.Add(BitmapFrame.Create(sheet));
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".tools", "t29-preview.png"));
        using var file = File.Create(path); output.Save(file);
    }
}
