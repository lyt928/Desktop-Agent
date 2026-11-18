using System;
using DesktopAgent.Platform;

namespace DesktopAgent.Character;

[Flags]
public enum MoveButtons { None = 0, Left = 1, Right = 2, Up = 4, Down = 8 }

/// <summary>
/// Moves the duck window for walking and manual control, keeping it inside the work area.
/// Sub-pixel remainders are carried so slow walks stay smooth in physical pixels.
/// </summary>
public sealed class Locomotion
{
    public const double ManualSpeed = 150; // DIP per second
    private double fractionX, fractionY;

    public void Reset() => fractionX = fractionY = 0;

    /// <summary>Arrow-key movement in DIP for this step (diagonals are not faster).</summary>
    public static (double X, double Y) Manual(MoveButtons buttons, double seconds)
    {
        double x = (buttons.HasFlag(MoveButtons.Right) ? 1 : 0) - (buttons.HasFlag(MoveButtons.Left) ? 1 : 0);
        double y = (buttons.HasFlag(MoveButtons.Down) ? 1 : 0) - (buttons.HasFlag(MoveButtons.Up) ? 1 : 0);
        double length = Math.Sqrt(x * x + y * y);
        double distance = double.IsFinite(seconds) ? ManualSpeed * Math.Clamp(seconds, 0, .1) : 0;
        return length == 0 ? (0, 0) : (x / length * distance, y / length * distance);
    }

    /// <summary>
    /// Start entrance: moves left by -dipX (scaled) without the work-area clamp, stopping exactly at
    /// <paramref name="targetX"/>. Returns true on arrival.
    /// </summary>
    public bool Enter(IntPtr handle, double dipX, double dpiScale, int targetX)
    {
        if (handle == IntPtr.Zero) return true;
        fractionX += dipX * dpiScale;
        int dx = (int)fractionX;
        fractionX -= dx;
        var bounds = NativeWindow.Bounds(handle);
        int x = Math.Max(targetX, bounds.X + dx);
        if (x != bounds.X) NativeWindow.MoveTo(handle, x, bounds.Y);
        if (x > targetX) return false;
        Reset();
        return true;
    }

    /// <summary>
    /// Moves by (dipX, dipY) scaled to physical pixels. Also pulls the window back if the work area changed.
    /// Returns true when the work-area edge stopped the move; <paramref name="movedX"/> is the whole pixels applied.
    /// </summary>
    public bool Step(IntPtr handle, double dipX, double dipY, double dpiScale, out int movedX)
    {
        movedX = 0;
        if (handle == IntPtr.Zero) return false;
        fractionX += dipX * dpiScale;
        fractionY += dipY * dpiScale;
        int dx = (int)fractionX, dy = (int)fractionY;
        fractionX -= dx; fractionY -= dy;
        var bounds = NativeWindow.Bounds(handle);
        bool clamped = NativeWindow.MoveWithinWorkArea(handle, bounds.X + dx, bounds.Y + dy);
        if (clamped) Reset();
        movedX = dx;
        return clamped;
    }
}
