using System;

namespace DesktopAgent.Character;

public enum BehaviorState { Idle, Walking, Resting, Pressed, Dragging, Reacting, Landing }

// Pure local behavior: the caller supplies elapsed time and random choices.
public sealed class Behavior
{
    private readonly Func<double> random;
    private double remaining = 2;
    public BehaviorState State { get; private set; } = BehaviorState.Idle;
    public int Direction { get; private set; } = -1;
    public bool Suspended { get; set; }
    public double LandingDuration { get; set; } = 0.45;

    public Behavior(Func<double> random) => this.random = random;

    public double Tick(double seconds)
    {
        // Manual modes suspend roaming, but a user-triggered reaction must still finish.
        if ((Suspended && State is not (BehaviorState.Reacting or BehaviorState.Landing)) ||
            State is BehaviorState.Pressed or BehaviorState.Dragging) return 0;
        // A stalled dispatcher / resume must never teleport the character.
        seconds = Math.Clamp(seconds, 0, 0.1);
        remaining -= seconds;
        if (remaining <= 0)
        {
            if (State == BehaviorState.Idle)
            {
                Direction = random() < 0.5 ? -1 : 1;
                Enter(random() < 0.7 ? BehaviorState.Walking : BehaviorState.Resting, 3 + random() * 3);
            }
            else Enter(BehaviorState.Idle, 2 + random() * 2);
        }
        return State == BehaviorState.Walking ? Direction * 28 * seconds : 0;
    }

    public void Press() => Enter(BehaviorState.Pressed, 0);
    public void Drag() { if (State == BehaviorState.Pressed) Enter(BehaviorState.Dragging, 0); }
    public void Release()
    {
        if (State == BehaviorState.Dragging) Enter(BehaviorState.Landing, LandingDuration);
        else if (State == BehaviorState.Pressed) Enter(BehaviorState.Reacting, 0.65);
    }
    public void Cancel() => Enter(BehaviorState.Idle, 2);
    public void React()
    {
        if (State is not (BehaviorState.Pressed or BehaviorState.Dragging or BehaviorState.Landing))
            Enter(BehaviorState.Reacting, 0.65);
    }
    public void Boundary() { Direction = -Direction; Enter(BehaviorState.Idle, 2); }
    private void Enter(BehaviorState state, double duration) { State = state; remaining = duration; }
}
