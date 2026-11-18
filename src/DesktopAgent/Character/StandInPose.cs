using System;

namespace DesktopAgent.Character;

public readonly record struct PlayPose(double ScaleX = 1, double ScaleY = 1, double Angle = 0, double Lift = 0);

/// <summary>
/// The previous code-made poses, kept only for moments whose tag is not drawn yet (<see cref="StandIn"/>).
/// Each one goes away when its tag (greet · dance · sit · reaction tags) exists in duck.json.
/// </summary>
public static class StandInPose
{
    public static PlayPose For(StandIn standIn, double seconds, bool reduced) => standIn switch
    {
        StandIn.Greet => Greeting(seconds, reduced),
        StandIn.Dance => Dance(seconds, reduced),
        StandIn.Sit => new(1.05, .85),
        StandIn.Pop => new(1.08, 1.08),
        _ => new(1, 1)
    };

    private static PlayPose Dance(double seconds, bool reduced)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= DuckDirector.DanceSeconds) return new(1, 1);
        double envelope = Math.Min(1, seconds / .25) * Math.Min(1, (DuckDirector.DanceSeconds - seconds) / .5);
        double beat = seconds / .56;
        double phase = beat - Math.Floor(beat);
        double spring = Math.Sin(phase * Math.PI * 2) * Math.Exp(-phase * 2.2) * envelope;
        if (reduced) return new(1 + spring * .015, 1 - spring * .015);
        return new(1 - spring * .13, 1 + spring * .17, Math.Sin(beat * Math.PI) * 11 * envelope, -Math.Max(0, spring) * 12);
    }

    private static PlayPose Greeting(double seconds, bool reduced)
    {
        const double length = .65;
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= length) return new(1, 1);
        double nod = Math.Sin(seconds / length * Math.PI);
        return reduced ? new(1, 1 - nod * .025) : new(1 + nod * .035, 1 - nod * .09, nod * -8, nod * 2);
    }
}
