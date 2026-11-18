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
        director.Tick(.1); for (int i = 0; i < 25; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Walking, director.Activity);
        Assert.NotEqual(0, director.Tick(.05));

        // A reaction cuts the walk; it does not move the window (rule 3).
        Assert.True(director.React());
        Assert.Equal(0, director.Tick(.05));

        // Press cuts the reaction; a reaction cannot cut a press.
        director.Press();
        Assert.False(director.React());
        director.Drag();
        Assert.Equal(DuckActivity.Dragging, director.Activity);
        Assert.Equal("idle", director.Animator!.Tag.Name); // no drag tag in this sheet → idle (rule 8)
        director.Release();
        Assert.Equal("land", director.Animator.Tag.Name);
        for (int i = 0; i < 3; i++) director.Tick(.1);
        Assert.Equal(DuckActivity.Idle, director.Activity);

        // Focus: no life, no reactions; a click still greets and then returns to the mode.
        director.SetMode(CompanionMode.Focus);
        Assert.False(director.React());
        for (int i = 0; i < 100; i++) Assert.Equal(0, director.Tick(.1));
        director.Press(); director.Release();
        Assert.Equal("greet", director.Animator.Tag.Name);
        for (int i = 0; i < 6; i++) director.Tick(.1);
        Assert.Equal((DuckActivity.Idle, CompanionMode.Focus), (director.Activity, director.Mode));

        // Quiet (menu open / hidden) stops a reaction at once.
        director.SetMode(CompanionMode.Normal);
        director.React();
        director.SetQuiet(true);
        Assert.Equal(DuckActivity.Idle, director.Activity);
    }

    [Fact]
    public void Missing_mode_tags_use_stand_in_poses_until_drawn()
    {
        var director = new DuckDirector(() => 0.5);
        director.UseSheet(SpriteSheetData.Parse(Sheet()));
        director.SetMode(CompanionMode.Dance);
        Assert.Equal(StandIn.Dance, director.StandIn);
        for (int i = 0; i < 101; i++) director.Tick(.1);
        Assert.True(director.ModeExpired);
        director.SetMode(CompanionMode.WatchTogether);
        Assert.Equal(StandIn.Sit, director.StandIn);
        Assert.Equal("idle", director.Animator!.Tag.Name);
    }
}
