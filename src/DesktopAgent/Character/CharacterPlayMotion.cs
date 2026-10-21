using System;

namespace DesktopAgent.Character;

[Flags]
public enum MoveButtons { None = 0, Left = 1, Right = 2, Up = 4, Down = 8 }

public readonly record struct PlayPose(double ScaleX = 1, double ScaleY = 1, double Angle = 0, double Lift = 0);

public static class CharacterPlayMotion
{
    public const double DanceSeconds = 10;
    public const double GreetingSeconds = .65;

    public static (double X, double Y) Movement(MoveButtons buttons, double seconds)
    {
        double x = (buttons.HasFlag(MoveButtons.Right) ? 1 : 0) - (buttons.HasFlag(MoveButtons.Left) ? 1 : 0);
        double y = (buttons.HasFlag(MoveButtons.Down) ? 1 : 0) - (buttons.HasFlag(MoveButtons.Up) ? 1 : 0);
        double length = Math.Sqrt(x * x + y * y);
        double distance = double.IsFinite(seconds) ? 150 * Math.Clamp(seconds, 0, .1) : 0;
        return length == 0 ? (0, 0) : (x / length * distance, y / length * distance);
    }

    public static PlayPose Dance(double seconds, bool reduced)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= DanceSeconds) return new(1, 1);
        double envelope = Math.Min(1, seconds / .25) * Math.Min(1, (DanceSeconds - seconds) / .5);
        double beat = seconds / .56;
        double phase = beat - Math.Floor(beat);
        double spring = Math.Sin(phase * Math.PI * 2) * Math.Exp(-phase * 2.2) * envelope;
        if (reduced) return new(1 + spring * .015, 1 - spring * .015);
        return new(1 - spring * .13, 1 + spring * .17,
            Math.Sin(beat * Math.PI) * 11 * envelope, -Math.Max(0, spring) * 12);
    }

    public static PlayPose Greeting(double seconds, bool reduced)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= GreetingSeconds) return new(1, 1);
        double nod = Math.Sin(seconds / GreetingSeconds * Math.PI);
        return reduced ? new(1, 1 - nod * .025) : new(1 + nod * .035, 1 - nod * .09, nod * -8, nod * 2);
    }
}
