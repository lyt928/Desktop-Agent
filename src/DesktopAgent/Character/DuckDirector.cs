using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Character;

public enum DuckActivity
{
    // life (Attending: the pointer is over the duck — §12; SittingDown/StandingUp: pin on/off)
    Idle, Walking, Resting, Fidget, Sleeping, Waking, Attending, SittingDown, StandingUp,
    // user input
    Entering, Pressed, Dragging, Landing, Greeting, Petting, Sulking,
    // reactions
    Reacting, Holding
}

/// <summary>
/// Decides what the duck is doing and which tag plays (docs/features/duck-motion.md §5–7).
/// Priority: user input (entrance · press · drag · land · greet · pet · sulk) &gt; reaction &gt; mode &gt; life
/// (idle · walk · rest · fidget · sleep). A higher layer cuts a lower one at once; when it ends the duck returns
/// to the mode, or to idle. Hidden / menu open (<see cref="Quiet"/>) and focus mode stop life and reactions.
/// Pure: elapsed time, the current time and random numbers all come from the caller.
/// §12: the pointer over the duck stops it (<c>notice</c> → <c>attend</c>); pinned, it sits and never walks.
/// </summary>
public sealed class DuckDirector
{
    public const double WalkSpeed = 28;          // DIP per second
    public const double EntranceSpeed = 72;      // DIP per second
    public const double DanceSeconds = 10;
    public const double SleepAfter = 180;        // seconds without keyboard/mouse input
    private const double FallbackSeconds = .65;  // a one-off moment whose tag is not drawn
    private const double LandSeconds = .45;
    private const double FidgetMin = 20, FidgetSpan = 20;
    private const double RepeatGap = 2;          // rule 4
    private const double PokeWindow = 2; private const int PokeCount = 6;          // "more than five clicks in 2 s"
    private const double RubWindow = 1.2, RubStep = 2, PetLinger = .7; private const int RubTurns = 3;
    private static readonly string[] Fidgets = ["blink", "look", "preen", "yawn"];

    private readonly Func<double> random;
    private SpriteSheetData? sheet;
    private string requested = "";
    private double remaining = 2;                // life timer, or a one-off's length when it has no tag
    private double modeSeconds, petIdle, userIdle;
    private double fidgetIn;
    private string fidgetTag = SpriteSheetData.Idle;
    private readonly Dictionary<DuckReaction, double> lastReaction = new();
    private readonly List<double> presses = new();
    private readonly List<double> turns = new();
    private double hoverX = double.NaN;
    private int hoverDirection;
    private bool pressedWhileAsleep, pressedDuringSulk, bubbleOpen, bigShown, noticed;

    public Animator? Animator { get; private set; }
    public DuckActivity Activity { get; private set; } = DuckActivity.Idle;
    public DuckReaction? Reaction { get; private set; }
    public CompanionMode Mode { get; private set; }
    public bool Quiet { get; private set; }
    public bool ManualMoving { get; private set; }
    /// <summary>§12 고정: sits (<c>sit-down</c> → <c>sit</c>) and never walks; returns to sitting after any moment.</summary>
    public bool Pinned { get; private set; }
    /// <summary>The pointer is over the duck or its tool bar (§12).</summary>
    public bool Hovered { get; private set; }
    /// <summary>-1 faces left (as drawn), 1 faces right (mirrored).</summary>
    public int Direction { get; private set; } = -1;

    public DuckDirector(Func<double> random)
    {
        this.random = random;
        fidgetIn = FidgetMin + random() * FidgetSpan;
    }

    public bool IsUserInput => Activity is DuckActivity.Entering or DuckActivity.Pressed or DuckActivity.Dragging or
        DuckActivity.Landing or DuckActivity.Greeting or DuckActivity.Petting or DuckActivity.Sulking;
    private bool LifeActive => !Quiet && Mode == CompanionMode.Normal;
    public bool ModeExpired => Mode == CompanionMode.Dance && modeSeconds >= DanceSeconds;
    public bool IsMoving => LifeActive && Activity == DuckActivity.Walking || Activity == DuckActivity.Entering ||
                            Mode == CompanionMode.Manual && ManualMoving;
    public bool HasTag(string tag) => sheet?.Has(tag) == true;

    private bool OneOff => Activity is DuckActivity.Landing or DuckActivity.Greeting or DuckActivity.Reacting or
        DuckActivity.Fidget or DuckActivity.Waking or DuckActivity.Sulking or DuckActivity.SittingDown or DuckActivity.StandingUp;
    private bool Calm => Activity is DuckActivity.Idle or DuckActivity.Walking or DuckActivity.Resting or DuckActivity.Fidget;
    /// <summary>Pinned and resting in the normal mode: the base pose is <c>sit</c>.</summary>
    private bool Seated => Pinned && Mode == CompanionMode.Normal && !Quiet;

    /// <summary>Nothing changes on screen until the next input or life step (the timer may slow down).</summary>
    public bool IsStill => !IsMoving && (Animator?.IsStill ?? true) && !OneOff && Activity != DuckActivity.Petting;
    /// <summary>Whether anything is scheduled at all (life timer, dance clock, a moment finishing).</summary>
    public bool NeedsTime => !IsStill || LifeActive || Mode == CompanionMode.Dance;

    public void UseSheet(SpriteSheetData? data)
    {
        sheet = data;
        Animator = data is null ? null : new Animator(data);
        requested = "";
        Apply();
    }

    /// <summary>Advances time; returns the horizontal move (DIP, signed) for this step: walking or the entrance.</summary>
    public double Tick(double seconds)
    {
        seconds = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, .1) : 0; // a stalled dispatcher never teleports the duck
        if (Mode == CompanionMode.Dance) modeSeconds += seconds;
        if (!Quiet) Animator?.Advance(seconds * 1000);
        switch (Activity)
        {
            case var _ when OneOff:
                if (TimedByTag()) { if (Animator!.Finished) FinishTag(); }
                else if ((remaining -= seconds) <= 0) End();
                break;
            case DuckActivity.Petting:
                if ((petIdle += seconds) > PetLinger) End();
                break;
            case DuckActivity.Attending:
                // notice plays once, then attend loops until the pointer leaves.
                if (!noticed && (!HasTag("notice") || requested == "notice" && Animator?.Finished != false)) noticed = true;
                break;
            case DuckActivity.Sleeping:
                if (!LifeActive) End();
                else if (userIdle < SleepAfter) Enter(DuckActivity.Waking, FallbackSeconds);
                break;
            case DuckActivity.Idle or DuckActivity.Walking or DuckActivity.Resting when LifeActive:
                if (userIdle >= SleepAfter) { Enter(DuckActivity.Sleeping, 0); break; }
                // Pinned: no walking and no fidgets (they are standing poses); sleep still comes.
                if (!Pinned && Activity != DuckActivity.Walking && (fidgetIn -= seconds) <= 0 && StartFidget()) break;
                if ((remaining -= seconds) > 0) break;
                if (Pinned) { remaining = 2 + random() * 2; break; }
                if (Activity == DuckActivity.Idle)
                {
                    Direction = random() < .5 ? -1 : 1;
                    Enter(random() < .7 ? DuckActivity.Walking : DuckActivity.Resting, 3 + random() * 3);
                }
                else Enter(DuckActivity.Idle, 2 + random() * 2);
                break;
        }
        Apply();
        if (Activity == DuckActivity.Entering) return -EntranceSpeed * seconds;
        return LifeActive && Activity == DuckActivity.Walking ? Direction * WalkSpeed * seconds : 0;
    }

    // ── start ──
    /// <summary>App start: walk in from off-screen (the window moves it), then greet on <see cref="Arrived"/>.</summary>
    public void StartEntrance() { Direction = -1; Enter(DuckActivity.Entering, 0); Apply(); }
    public void Arrived() { if (Activity == DuckActivity.Entering) Greet(); }
    /// <summary>Greets in place (start without the walk, e.g. reduced motion or a pinned start).</summary>
    public void Greet() { Enter(DuckActivity.Greeting, FallbackSeconds); Apply(restart: true); }

    // ── user input (top priority) ──
    public void Press(double now)
    {
        Poke(now);
        // A sulk is not cut by more clicks: they only keep counting (and a drag can still start from here).
        if (Activity == DuckActivity.Sulking) { pressedDuringSulk = true; return; }
        pressedWhileAsleep = Activity is DuckActivity.Sleeping;
        Enter(DuckActivity.Pressed, 0);
        Apply();
    }
    /// <summary>
    /// Counts a click toward sulking without pressing the duck. The double click (opens the dashboard) counts too,
    /// so clicking on after the dashboard opened makes the duck sulk ("stop poking me").
    /// </summary>
    public void Poke(double now)
    {
        presses.Add(now);
        presses.RemoveAll(time => now - time > PokeWindow);
    }
    public void Drag()
    {
        if (Activity == DuckActivity.Pressed || Activity == DuckActivity.Sulking && pressedDuringSulk)
        { Enter(DuckActivity.Dragging, 0); Apply(); }
    }
    public void Release()
    {
        if (Activity == DuckActivity.Sulking) { pressedDuringSulk = false; return; }
        if (Activity == DuckActivity.Dragging) Enter(DuckActivity.Landing, LandSeconds);
        else if (Activity == DuckActivity.Pressed)
        {
            // Clicks stay counted for 2 s, so clicking on after a sulk ends sulks again (from the start, not cut).
            if (presses.Count >= PokeCount) Enter(DuckActivity.Sulking, FallbackSeconds);
            else Enter(pressedWhileAsleep ? DuckActivity.Waking : DuckActivity.Greeting, FallbackSeconds);
        }
        else return;
        Apply(restart: true);
    }
    public void Cancel() { Enter(DuckActivity.Idle, 2); Apply(); }

    /// <summary>
    /// Pointer over the duck without a button (screen x in DIP). Three left/right turns within 1.2 s start petting;
    /// petting lasts while the rubbing goes on. Returns true when the activity changed.
    /// </summary>
    public bool Hover(double x, double now)
    {
        if (Quiet || Activity is DuckActivity.Entering or DuckActivity.Pressed or DuckActivity.Dragging) { HoverEnd(); return false; }
        if (double.IsNaN(hoverX)) { hoverX = x; return false; }
        double dx = x - hoverX;
        if (Math.Abs(dx) < RubStep) return false;
        hoverX = x;
        int direction = Math.Sign(dx);
        if (hoverDirection != 0 && direction != hoverDirection) turns.Add(now);
        hoverDirection = direction;
        turns.RemoveAll(time => now - time > RubWindow);
        if (Activity == DuckActivity.Petting) { petIdle = 0; return false; }
        if (turns.Count < RubTurns) return false;
        Enter(DuckActivity.Petting, 0);
        petIdle = 0;
        Apply();
        return true;
    }
    public void HoverEnd() { hoverX = double.NaN; hoverDirection = 0; turns.Clear(); }

    // ── §12 pointer over the duck, pin ──
    /// <summary>
    /// The pointer came over the duck (or its tool bar) / left both for 0.6 s. While calm in the normal mode the duck
    /// stops and looks up (<c>notice</c> → <c>attend</c>). A pinned duck stays seated.
    /// </summary>
    public void SetHover(bool hovered)
    {
        if (Hovered == hovered) return;
        Hovered = hovered;
        if (hovered && !Pinned && LifeActive && Calm) { noticed = false; Enter(DuckActivity.Attending, 0); Apply(restart: true); }
        else if (!hovered && Activity == DuckActivity.Attending) { End(); Apply(); }
    }

    /// <summary>
    /// 고정 on: <c>sit-down</c> → <c>sit</c>; off: <c>stand-up</c> → idle. <paramref name="animate"/> false sets it silently
    /// (restoring a pinned start, which then greets and sits down).
    /// </summary>
    public void SetPinned(bool pinned, bool animate = true)
    {
        if (Pinned == pinned) return;
        Pinned = pinned;
        if (animate && LifeActive)
        {
            if (pinned && (Calm || Activity == DuckActivity.Attending)) Enter(DuckActivity.SittingDown, FallbackSeconds);
            else if (!pinned && Activity is DuckActivity.Idle or DuckActivity.Resting or DuckActivity.SittingDown)
                Enter(DuckActivity.StandingUp, FallbackSeconds);
            Apply(restart: true);
            return;
        }
        Apply();
    }

    // ── reactions ──
    /// <summary>
    /// Plays the reaction if nothing more important is going on. Ignored while quiet, during user input,
    /// in focus/manual/dance (except pointer answers), the same one within 2 s (rule 4), or a second big move
    /// while a notice bubble is up (rule 5).
    /// </summary>
    public bool React(DuckReaction reaction, double now)
    {
        if (Quiet || IsUserInput) return false;
        if (!DuckReactions.FromUser(reaction) && Mode is not (CompanionMode.Normal or CompanionMode.WatchTogether)) return false;
        bool held = DuckReactions.Held(reaction);
        if (held && Activity == DuckActivity.Holding && Reaction == reaction) return true;
        if (!held && lastReaction.TryGetValue(reaction, out double last) && now - last < RepeatGap) return false;
        if (DuckReactions.Big(reaction) && bubbleOpen && bigShown) return false;
        lastReaction[reaction] = now;
        if (DuckReactions.Big(reaction) && bubbleOpen) bigShown = true;
        Reaction = reaction;
        Enter(held ? DuckActivity.Holding : DuckActivity.Reacting, FallbackSeconds);
        Apply(restart: true);
        return true;
    }
    /// <summary>Ends a held reaction (file left, checking finished).</summary>
    public void EndHold(DuckReaction reaction) { if (Activity == DuckActivity.Holding && Reaction == reaction) Cancel(); }
    /// <summary>Ends whatever reaction is showing (storage effects turned off).</summary>
    public void EndReaction() { if (Activity is DuckActivity.Reacting or DuckActivity.Holding) Cancel(); }
    public void SetBubble(bool open) { bubbleOpen = open; if (!open) bigShown = false; }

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
        if (quiet) { Enter(DuckActivity.Idle, 2); HoverEnd(); }
        requested = "";
        Apply();
    }
    /// <summary>Seconds since the last keyboard/mouse input anywhere (sleep after 3 minutes).</summary>
    public void SetUserIdle(double seconds) => userIdle = double.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
    public void SetManualMoving(bool moving, int dx = 0)
    {
        ManualMoving = moving && Mode == CompanionMode.Manual;
        if (dx != 0) Direction = Math.Sign(dx);
        Apply();
    }
    /// <summary>The walk hit a work-area edge: turn around and rest.</summary>
    public void Boundary() { Direction = -Direction; Enter(DuckActivity.Idle, 2); Apply(); }

    private bool StartFidget()
    {
        fidgetIn = FidgetMin + random() * FidgetSpan;
        var drawn = Fidgets.Where(HasTag).ToArray();
        if (drawn.Length == 0) return false;
        fidgetTag = drawn[Math.Min(drawn.Length - 1, (int)(random() * drawn.Length))];
        Enter(DuckActivity.Fidget, FallbackSeconds);
        return true;
    }

    private string Desired()
    {
        if (Quiet) return SpriteSheetData.Idle;
        return Activity switch
        {
            DuckActivity.Entering => "walk",
            DuckActivity.Dragging => "drag",
            DuckActivity.Landing => "land",
            DuckActivity.Greeting => "greet",
            DuckActivity.Petting => "pet",
            DuckActivity.Sulking => "sulk",
            DuckActivity.Waking => "wake",
            DuckActivity.Sleeping => "sleep",
            DuckActivity.Fidget => fidgetTag,
            DuckActivity.Attending => noticed ? "attend" : "notice",
            DuckActivity.SittingDown => "sit-down",
            DuckActivity.StandingUp => "stand-up",
            DuckActivity.Reacting or DuckActivity.Holding when Reaction is { } reaction => DuckReactions.Tag(reaction),
            DuckActivity.Pressed => SpriteSheetData.Idle,
            _ => Mode switch
            {
                CompanionMode.WatchTogether => "sit",
                CompanionMode.Dance => "dance",
                CompanionMode.Manual => ManualMoving ? "walk" : SpriteSheetData.Idle,
                CompanionMode.Normal when Activity == DuckActivity.Walking => "walk",
                CompanionMode.Normal when Seated => "sit",
                CompanionMode.Focus when Pinned => "sit",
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

    // A one-off moment lasts as long as its drawn tag; without art it keeps a short fixed length (rule 8: idle meanwhile).
    private bool TimedByTag() => Animator is not null && HasTag(requested) && Animator.Tag.Play != TagPlay.Loop;

    private void FinishTag()
    {
        var next = Animator!.Tag.Next;
        if (next != SpriteSheetData.Idle && HasTag(next) && sheet!.Tags[next].Play != TagPlay.Loop)
        { requested = next; Animator.Play(next); return; }
        End();
    }

    /// <summary>
    /// A moment ended: pinned → sit down again (unless that was the sit-down); pointer still over the duck → attend;
    /// otherwise idle.
    /// </summary>
    private void End()
    {
        if (Seated && Activity is not (DuckActivity.SittingDown or DuckActivity.Idle or DuckActivity.Resting))
            Enter(DuckActivity.SittingDown, FallbackSeconds);
        else if (Hovered && !Pinned && LifeActive) { noticed = true; Enter(DuckActivity.Attending, 0); }
        else Enter(DuckActivity.Idle, 2 + random() * 2);
    }

    private void Enter(DuckActivity activity, double seconds)
    {
        if (activity is not (DuckActivity.Reacting or DuckActivity.Holding)) Reaction = null;
        pressedDuringSulk = false;
        Activity = activity;
        remaining = seconds;
    }
}
