using System;
using System.Drawing;
using DesktopAgent.Character;

internal static class BehaviorTests
{
    public static void Run()
    {
        var behavior = new Behavior(() => 0.25);
        Advance(behavior, 1);
        Check(behavior.State == BehaviorState.Idle, "minimum idle duration");
        Advance(behavior, 1.1);
        Check(behavior.State == BehaviorState.Walking && behavior.Tick(0.05) < 0, "idle to walking and direction");
        Check(Math.Abs(behavior.Tick(60)) <= 2.800001, "resume does not teleport");
        behavior.Press();
        Check(behavior.Tick(0.1) == 0 && behavior.State == BehaviorState.Pressed, "press immediately stops roaming");
        behavior.Release();
        Check(behavior.State == BehaviorState.Reacting, "click reaction");
        Advance(behavior, 0.8);
        Check(behavior.State == BehaviorState.Idle, "reaction returns to idle");
        behavior.Press(); behavior.Drag();
        Advance(behavior, 20);
        Check(behavior.State == BehaviorState.Dragging && behavior.Tick(0.1) == 0, "drag cannot time out or roam");
        behavior.Release();
        Check(behavior.State == BehaviorState.Landing, "drop differs from click");
        Advance(behavior, 0.6);
        Check(behavior.State == BehaviorState.Idle, "landing returns to idle");
        behavior.Suspended = true;
        Advance(behavior, 20);
        Check(behavior.State == BehaviorState.Idle, "menu/hidden suspension freezes state");
        behavior.Suspended = false;
        Advance(behavior, 3);
        behavior.Boundary();
        Check(behavior.State == BehaviorState.Idle && behavior.Direction == 1, "boundary stops and reverses");
        behavior.Press(); behavior.Drag(); behavior.Cancel();
        Check(behavior.State == BehaviorState.Idle, "capture cancellation recovers");
        var resting = new Behavior(() => 0.9);
        Advance(resting, 2.1);
        Check(resting.State == BehaviorState.Resting && resting.Tick(0.1) == 0, "rest choice stays still");
        Advance(resting, 6);
        Check(resting.State == BehaviorState.Idle, "rest returns to idle");
        var negative = new Rectangle(-1920, -200, 1920, 1032);
        Check(WorkArea.Clamp(-3000, 900, 144, 144, negative) == new Point(-1920, 688), "negative monitor and scaled bounds");
        Check(WorkArea.Clamp(5000, -500, 96, 96, new Rectangle(0, 0, 1920, 1032)) == new Point(1824, 0), "offscreen recovery");
        Check(WorkArea.Clamp(100, 100, 200, 200, new Rectangle(0, 0, 80, 80)) == Point.Empty, "oversized window safe clamp");
    }

    private static void Advance(Behavior behavior, double seconds)
    { for (int i = 0; i < (int)Math.Round(seconds * 20); i++) behavior.Tick(0.05); }
    private static void Check(bool value, string name)
    { if (!value) throw new InvalidOperationException(name); Console.WriteLine($"PASS: {name}"); }
}

