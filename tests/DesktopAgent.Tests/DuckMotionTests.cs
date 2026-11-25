using System.IO;
using DesktopAgent.Character;
using Xunit;

namespace DesktopAgent.Tests;

// docs/features/duck-motion.md §9: only the core judgement — reading the sheet, and priority changes.
public class DuckMotionTests
{
    // idle(0-1 loop) · walk(2-3 loop) · land(4-5 once) · greet(6-8 pingpong once)
    private static string Sheet(string tags = """
        {"name":"idle","from":0,"to":1,"direction":"forward","data":"loop"},
        {"name":"walk","from":2,"to":3,"direction":"forward","data":"loop"},
        {"name":"land","from":4,"to":5,"direction":"forward"},
        {"name":"greet","from":6,"to":8,"direction":"pingpong","data":"once;next=idle"}
        """, int size = 48)
    {
        var frames = string.Join(",", Enumerable.Range(0, 9).Select(i =>
            $$"""{"frame":{"x":{{i * 48}},"y":0,"w":{{size}},"h":{{size}}},"duration":100}"""));
        return $$$"""{"frames":[{{{frames}}}],"meta":{"size":{"w":432,"h":48},"frameTags":[{{{tags}}}]}}""";
    }

    [Fact]
    public void Sheet_reading_accepts_the_format_and_rejects_unusable_files()
    {
        var data = SpriteSheetData.Parse(Sheet());
        Assert.Equal(TagPlay.Loop, data.Tags["idle"].Play);
        Assert.Equal((TagPlay.Once, "idle"), (data.Tags["land"].Play, data.Tags["land"].Next)); // empty user data
        Assert.Equal("idle", data.Resolve("sweat").Name);                                       // rule 8

        Assert.Throws<InvalidDataException>(() => SpriteSheetData.Parse(Sheet(size: 64)));
        Assert.Throws<InvalidDataException>(() => SpriteSheetData.Parse(Sheet("""{"name":"walk","from":0,"to":1,"data":"loop"}""")));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => SpriteSheetData.Parse("{"));

        // A single bad tag is dropped with a warning; the duck still runs.
        var partly = SpriteSheetData.Parse(Sheet("""
            {"name":"idle","from":0,"to":1,"direction":"forward","data":"loop"},
            {"name":"hop","from":2,"to":3,"direction":"forward","data":"bounce"},
            {"name":"dance","from":3,"to":99,"direction":"forward","data":"loop"}
            """));
        Assert.False(partly.Has("hop"));
        Assert.False(partly.Has("dance"));
        Assert.Equal(2, partly.Warnings.Count);
    }

    [Fact]
    public void Animator_plays_pingpong_once_and_reports_the_end()
    {
        var animator = new Animator(SpriteSheetData.Parse(Sheet()));
        animator.Play("greet");
        var seen = new List<int> { animator.Frame };
        for (int i = 0; i < 6; i++) { animator.Advance(100); seen.Add(animator.Frame); }
        Assert.Equal(new[] { 6, 7, 8, 7, 6, 6, 6 }, seen);
        Assert.True(animator.Finished);
    }

    [Fact]
    public void User_input_outranks_reactions_and_modes_return_afterwards()
    {
        var director = new DuckDirector(() => 0.1);
        director.UseSheet(SpriteSheetData.Parse(Sheet()));

        // Life: idle → walk (random 0.1 < 0.7), and walking moves.
        for (int i = 0; i < 26; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Walking, director.Activity);
        Assert.NotEqual(0, director.Tick(.05));

        // A reaction cuts the walk; it does not move the window (rule 3).
        Assert.True(director.React(DuckReaction.Success, now: 10));
        Assert.Equal(0, director.Tick(.05));

        // Press cuts the reaction; a reaction cannot cut a press.
        director.Press(now: 11);
        Assert.False(director.React(DuckReaction.Alert, now: 11));
        director.Drag();
        Assert.Equal(DuckActivity.Dragging, director.Activity);
        Assert.Equal("idle", director.Animator!.Tag.Name); // no drag tag in this sheet → idle (rule 8)
        director.Release();
        Assert.Equal("land", director.Animator.Tag.Name);
        for (int i = 0; i < 3; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Idle, director.Activity);

        // Focus: no life, no reactions (pointer answers still work); a click greets and returns to the mode.
        director.SetMode(CompanionMode.Focus);
        Assert.False(director.React(DuckReaction.Success, now: 20));
        Assert.True(director.React(DuckReaction.Catch, now: 20));
        director.EndHold(DuckReaction.Catch);
        for (int i = 0; i < 100; i++) Assert.Equal(0, director.Tick(.1));
        director.Press(now: 30); director.Release();
        Assert.Equal("greet", director.Animator.Tag.Name);
        for (int i = 0; i < 6; i++) director.Tick(.1);
        Assert.Equal((DuckActivity.Idle, CompanionMode.Focus), (director.Activity, director.Mode));

        // Quiet (menu open / hidden) stops a held reaction at once.
        director.SetMode(CompanionMode.Normal);
        director.React(DuckReaction.Think, now: 40);
        director.SetQuiet(true);
        Assert.Equal(DuckActivity.Idle, director.Activity);
    }

    [Fact]
    public void Reactions_follow_the_repeat_and_bubble_rules()
    {
        var director = new DuckDirector(() => 0.5);
        Assert.True(director.React(DuckReaction.Alert, now: 0));
        Assert.False(director.React(DuckReaction.Alert, now: 1.5));   // rule 4: same one within 2 s
        Assert.True(director.React(DuckReaction.Alert, now: 2.5));

        director.SetBubble(true);                                       // rule 5: one big move per bubble
        Assert.True(director.React(DuckReaction.Success, now: 10));
        Assert.False(director.React(DuckReaction.TimerDone, now: 10));
        director.SetBubble(false);
        Assert.True(director.React(DuckReaction.TimerDone, now: 11));
    }

    [Fact]
    public void Pointer_gestures_and_sleep()
    {
        var director = new DuckDirector(() => 0.5);
        director.UseSheet(SpriteSheetData.Parse(Sheet()));

        // More than five clicks within 2 s → sulk instead of greet. The double click (dashboard) is only counted.
        director.Press(now: 0); director.Release();
        director.Poke(now: .2);
        for (int i = 2; i < 5; i++) { director.Press(now: i * .2); director.Release(); }
        Assert.Equal(DuckActivity.Greeting, director.Activity);
        director.Press(now: 1.1); director.Release();
        Assert.Equal(DuckActivity.Sulking, director.Activity);
        // Clicking on does not cut the sulk; once it ends, the next click (still within 2 s) sulks again.
        director.Press(now: 1.2); director.Release();
        director.Tick(.1);
        Assert.Equal(DuckActivity.Sulking, director.Activity);
        for (int i = 0; i < 6; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Idle, director.Activity);
        director.Press(now: 2.0); director.Release();
        Assert.Equal(DuckActivity.Sulking, director.Activity);
        for (int i = 0; i < 10; i++) director.Tick(.1);

        // Rubbing left/right: three turns within 1.2 s → petting; stops shortly after the rubbing stops.
        double x = 100, t = 10;
        foreach (int dx in new[] { 6, -6, 6, -6, 6 }) director.Hover(x += dx, t += .1);
        Assert.Equal(DuckActivity.Petting, director.Activity);
        for (int i = 0; i < 8; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Idle, director.Activity);

        // Three minutes without input → sleep; input returns → wake → idle.
        director.SetUserIdle(DuckDirector.SleepAfter);
        director.Tick(.1);
        Assert.Equal(DuckActivity.Sleeping, director.Activity);
        Assert.Equal(0, director.Tick(.1));
        director.SetUserIdle(0);
        director.Tick(.1);
        Assert.Equal(DuckActivity.Waking, director.Activity);
        for (int i = 0; i < 7; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Idle, director.Activity);
    }

    [Fact]
    public void Entrance_walks_in_then_greets_and_modes_use_their_tags()
    {
        var director = new DuckDirector(() => 0.5);
        director.UseSheet(SpriteSheetData.Parse(Sheet()));
        director.StartEntrance();
        Assert.Equal("walk", director.Animator!.Tag.Name);
        Assert.True(director.Tick(.1) < 0);                             // moves left, onto the screen
        Assert.False(director.React(DuckReaction.Success, now: 0));     // the entrance is not interrupted
        director.Arrived();
        Assert.Equal(("greet", DuckActivity.Greeting), (director.Animator.Tag.Name, director.Activity));

        director.SetMode(CompanionMode.Dance);                           // no `dance` in this sheet → idle (rule 8)
        Assert.Equal("idle", director.Animator.Tag.Name);
        for (int i = 0; i < 101; i++) director.Tick(.1);
        Assert.True(director.ModeExpired);                               // dance still ends after 10 s

        var drawn = new DuckDirector(() => 0.5);
        drawn.UseSheet(SpriteSheetData.Parse(Sheet("""
            {"name":"idle","from":0,"to":1,"direction":"forward","data":"loop"},
            {"name":"sit","from":2,"to":3,"direction":"forward","data":"loop"}
            """)));
        drawn.SetMode(CompanionMode.WatchTogether);
        Assert.Equal("sit", drawn.Animator!.Tag.Name);
    }

    // §12: pointer over the duck → it stops and looks up; pinned → it sits, never walks, and sits again after a moment.
    [Fact]
    public void Hover_stops_the_duck_and_pin_keeps_it_seated()
    {
        var director = new DuckDirector(() => 0.1);
        director.UseSheet(SpriteSheetData.Parse(Sheet("""
            {"name":"idle","from":0,"to":1,"direction":"forward","data":"loop"},
            {"name":"notice","from":2,"to":2,"direction":"forward","data":"once;next=attend"},
            {"name":"attend","from":3,"to":3,"direction":"forward","data":"loop"},
            {"name":"sit-down","from":4,"to":4,"direction":"forward","data":"once;next=sit"},
            {"name":"sit","from":5,"to":5,"direction":"forward","data":"loop"},
            {"name":"stand-up","from":6,"to":6,"direction":"forward","data":"once;next=idle"},
            {"name":"walk","from":7,"to":8,"direction":"forward","data":"loop"}
            """)));
        for (int i = 0; i < 26; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Walking, director.Activity);

        // Hover: the walk stops, notice → attend; a reaction plays and the duck looks up again.
        director.SetHover(true);
        Assert.Equal("notice", director.Animator!.Tag.Name);
        Assert.Equal(0, director.Tick(.1));
        director.Tick(.1);
        Assert.Equal("attend", director.Animator.Tag.Name);
        Assert.True(director.React(DuckReaction.Alert, now: 0));
        for (int i = 0; i < 7; i++) director.Tick(.1);
        Assert.Equal(("attend", DuckActivity.Attending), (director.Animator.Tag.Name, director.Activity));
        director.SetHover(false);
        Assert.Equal(DuckActivity.Idle, director.Activity);

        // Pin: sit-down → sit, and no walking however long it waits.
        director.SetPinned(true);
        Assert.Equal("sit-down", director.Animator.Tag.Name);
        for (int i = 0; i < 2; i++) director.Tick(.1);
        Assert.Equal("sit", director.Animator.Tag.Name);
        for (int i = 0; i < 100; i++) Assert.Equal(0, director.Tick(.1));
        Assert.Equal("sit", director.Animator.Tag.Name);

        // A click greets (standing), then the duck sits down again; hovering a seated duck keeps it seated.
        director.Press(now: 10); director.Release();
        for (int i = 0; i < 7; i++) director.Tick(.1);
        Assert.Equal("sit-down", director.Animator.Tag.Name);
        for (int i = 0; i < 2; i++) director.Tick(.1);
        director.SetHover(true);
        Assert.Equal("sit", director.Animator.Tag.Name);

        // Unpin: stand-up, then (pointer still there) attend.
        director.SetPinned(false);
        Assert.Equal("stand-up", director.Animator.Tag.Name);
        for (int i = 0; i < 2; i++) director.Tick(.1);
        Assert.Equal("attend", director.Animator.Tag.Name);
    }
}
