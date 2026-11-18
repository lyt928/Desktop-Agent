using System;

namespace DesktopAgent.Character;

public enum DuckActivity { Idle, Walking, Resting, Pressed, Dragging, Landing, Greeting, Reacting }

/// <summary>
/// Temporary code-made pose for a moment whose tag is not drawn yet (keeps today's greeting, dance,
/// watch-together and storage cues alive). Disappears per tag as the art arrives.
/// </summary>
public enum StandIn { None, Greet, Pop, Dance, Sit }

/// <summary>
/// Decides what the duck is doing and which tag plays (docs/features/duck-motion.md §5).
/// Priority: user input (press · drag · land · greet) &gt; reaction &gt; mode &gt; life (idle · walk · rest).
/// A higher layer cuts a lower one at once; when it ends the duck returns to the mode, or to idle.
/// Hidden / menu open / file dragged over (<see cref="Quiet"/>) and focus mode stop life and reactions.
/// Pure: the caller passes elapsed time, and random numbers come from the constructor.
/// </summary>
public sealed class DuckDirector
{
    public const double WalkSpeed = 28;      // DIP per second
    public const double DanceSeconds = 10;
    private const double GreetSeconds = .65, PopSeconds = .65, LandSeconds = .45;

    private readonly Func<double> random;
    private SpriteSheetData? sheet;
    private string requested = "";
    private double remaining = 2;            // life timer, or a reaction's length when it has no tag
    private double activitySeconds;
    private double modeSeconds;

    public Animator? Animator { get; private set; }
    public DuckActivity Activity { get; private set; } = DuckActivity.Idle;
    public CompanionMode Mode { get; private set; }
    public bool Quiet { get; private set; }
    public bool ManualMoving { get; private set; }
    /// <summary>-1 faces left (as drawn), 1 faces right (mirrored).</summary>
    public int Direction { get; private set; } = -1;

    public DuckDirector(Func<double> random) => this.random = random;

    public bool IsUserInput => Activity is DuckActivity.Pressed or DuckActivity.Dragging or DuckActivity.Landing or DuckActivity.Greeting;
    private bool LifeActive => !Quiet && Mode == CompanionMode.Normal;
    public bool ModeExpired => Mode == CompanionMode.Dance && modeSeconds >= DanceSeconds;
    public bool IsMoving => LifeActive && Activity == DuckActivity.Walking || Mode == CompanionMode.Manual && ManualMoving;

    public StandIn StandIn => Quiet ? StandIn.None : Activity switch
    {
        DuckActivity.Greeting when !Drawn("greet") => StandIn.Greet,
        DuckActivity.Reacting => StandIn.Pop,
        DuckActivity.Idle or DuckActivity.Resting when Mode == CompanionMode.Dance && !Drawn("dance") => StandIn.Dance,
        DuckActivity.Idle or DuckActivity.Resting when Mode == CompanionMode.WatchTogether && !Drawn("sit") => StandIn.Sit,
        _ => StandIn.None
    };
    public double StandInSeconds => StandIn == StandIn.Dance ? modeSeconds : activitySeconds;

    /// <summary>Nothing changes on screen until the next input or life step (a timer may slow down).</summary>
    public bool IsStill => StandIn == StandIn.None && !IsMoving && (Animator?.IsStill ?? true) &&
                           Activity is not (DuckActivity.Landing or DuckActivity.Greeting or DuckActivity.Reacting);
    /// <summary>Whether anything is scheduled at all (life timer, dance clock, a reaction finishing).</summary>
    public bool NeedsTime => !IsStill || LifeActive || Mode == CompanionMode.Dance;

    public void UseSheet(SpriteSheetData? data)
    {
        sheet = data;
        Animator = data is null ? null : new Animator(data);
        requested = "";
        Apply();
    }

    /// <summary>Advances time; returns the walk distance (DIP, signed) for this step.</summary>
    public double Tick(double seconds)
    {
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, .1) : 0; // a stalled dispatcher never teleports the duck
        activitySeconds += seconds;
        if (Mode == CompanionMode.Dance) modeSeconds += seconds;
        if (!Quiet) Animator?.Advance(seconds * 1000);
        switch (Activity)
        {
            case DuckActivity.Landing or DuckActivity.Greeting or DuckActivity.Reacting:
                if (TimedByTag()) { if (Animator!.Finished) FinishTag(); }
                else if ((remaining -= seconds) <= 0) End();
                break;
            case DuckActivity.Idle or DuckActivity.Walking or DuckActivity.Resting when LifeActive:
                if ((remaining -= seconds) > 0) break;
                if (Activity == DuckActivity.Idle)
                {
                    Direction = random() < .5 ? -1 : 1;
                    Enter(random() < .7 ? DuckActivity.Walking : DuckActivity.Resting, 3 + random() * 3);
                }
                else Enter(DuckActivity.Idle, 2 + random() * 2);
                break;
        }
        Apply();
        return LifeActive && Activity == DuckActivity.Walking ? Direction * WalkSpeed * seconds : 0;
    }

    // ── user input (top priority) ──
    public void Press() { Enter(DuckActivity.Pressed, 0); Apply(); }
    public void Drag() { if (Activity == DuckActivity.Pressed) { Enter(DuckActivity.Dragging, 0); Apply(); } }
    public void Release()
    {
        if (Activity == DuckActivity.Dragging) Enter(DuckActivity.Landing, LandSeconds);
        else if (Activity == DuckActivity.Pressed) Enter(DuckActivity.Greeting, GreetSeconds);
        else return;
        Apply(restart: true);
    }
    public void Cancel() { Enter(DuckActivity.Idle, 2); Apply(); }

    // ── reactions ──
    /// <summary>Storage feedback cue. Ignored while quiet, in focus/manual/dance, or during user input.</summary>
    public bool React()
    {
        if (Quiet || Mode is not (CompanionMode.Normal or CompanionMode.WatchTogether) || IsUserInput) return false;
        Enter(DuckActivity.Reacting, PopSeconds);
        Apply(restart: true);
        return true;
    }
    public void EndReaction() { if (Activity == DuckActivity.Reacting) Cancel(); }

    // ── mode and surroundings ──
    public void SetMode(CompanionMode mode)
    {
        Mode = mode;
        modeSeconds = 0;
        ManualMoving = false;
        Cancel();
    }
    public void SetQuiet(bool quiet)
    {
        if (Quiet == quiet) return;
        Quiet = quiet;
        if (quiet) Enter(DuckActivity.Idle, 2);
        requested = "";
        Apply();
    }
    public void SetManualMoving(bool moving, int dx = 0)
    {
        ManualMoving = moving && Mode == CompanionMode.Manual;
        if (dx != 0) Direction = Math.Sign(dx);
        Apply();
    }
    /// <summary>The walk hit a work-area edge: turn around and rest.</summary>
    public void Boundary() { Direction = -Direction; Enter(DuckActivity.Idle, 2); Apply(); }

    private string Desired()
    {
        if (Quiet) return SpriteSheetData.Idle;
        return Activity switch
        {
            DuckActivity.Dragging => "drag",
            DuckActivity.Landing => "land",
            DuckActivity.Greeting => "greet",
            DuckActivity.Pressed or DuckActivity.Reacting => SpriteSheetData.Idle,
            _ => Mode switch
            {
                CompanionMode.WatchTogether => "sit",
                CompanionMode.Dance => "dance",
                CompanionMode.Manual => ManualMoving ? "walk" : SpriteSheetData.Idle,
                CompanionMode.Normal when Activity == DuckActivity.Walking => "walk",
                _ => SpriteSheetData.Idle
            }
        };
    }

    private void Apply(bool restart = false)
    {
        string tag = Desired();
        if (!restart && tag == requested) return;
        requested = tag;
        Animator?.Play(tag);
    }

    private bool Drawn(string tag) => sheet?.Has(tag) == true;

    // A one-off moment lasts as long as its drawn tag; without art it keeps its old fixed length.
    private bool TimedByTag() => Animator is not null && Drawn(requested) && Animator.Tag.Play != TagPlay.Loop;

    private void FinishTag()
    {
        var next = Animator!.Tag.Next;
        if (next != SpriteSheetData.Idle && Drawn(next) && sheet!.Tags[next].Play != TagPlay.Loop)
        { requested = next; Animator.Play(next); return; }
        End();
    }

    private void End() => Enter(DuckActivity.Idle, 2 + random() * 2);

    private void Enter(DuckActivity activity, double seconds)
    {
        Activity = activity;
        remaining = seconds;
        activitySeconds = 0;
    }
}
