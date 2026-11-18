using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Character;

/// <summary>
/// Time → frame for one tag at a time. Pure: the caller advances time.
/// loop repeats; once and hold play (repeat) times and then report <see cref="Finished"/> (hold stays on its last frame;
/// what follows a finished once is the director's call, using <see cref="SpriteTag.Next"/>).
/// Ping-pong plays there and back without doubling the end frames, as Aseprite does.
/// </summary>
public sealed class Animator
{
    private readonly SpriteSheetData sheet;
    private readonly Dictionary<string, int[]> sequences = new(StringComparer.Ordinal);
    private int[] sequence;
    private double length;

    public SpriteTag Tag { get; private set; }
    public double Elapsed { get; private set; }
    public bool Finished { get; private set; }
    public int Frame { get; private set; }
    /// <summary>Nothing will change until another tag is played (a held or single-frame pose).</summary>
    public bool IsStill => Finished || sequence.Length == 1 && Tag.Play == TagPlay.Loop;

    public Animator(SpriteSheetData sheet)
    {
        this.sheet = sheet;
        Tag = sheet.Resolve(SpriteSheetData.Idle);
        sequence = SequenceFor(Tag);
        length = Sum(sequence);
        Frame = sequence[0];
    }

    /// <summary>Starts a tag from its first frame; a missing tag plays idle (rule 8). Same looping tag keeps its phase.</summary>
    public void Play(string name)
    {
        var tag = sheet.Resolve(name);
        if (ReferenceEquals(tag, Tag) && tag.Play == TagPlay.Loop) return;
        Tag = tag;
        sequence = SequenceFor(tag);
        length = Sum(sequence);
        Elapsed = 0;
        Finished = false;
        Frame = sequence[0];
    }

    public void Advance(double milliseconds)
    {
        if (!double.IsFinite(milliseconds) || milliseconds <= 0 || Finished) return;
        Elapsed += milliseconds;
        double t = Elapsed;
        if (Tag.Play == TagPlay.Loop) t %= length;
        else if (t >= length) { Finished = true; Frame = sequence[^1]; return; }
        foreach (int frame in sequence)
        {
            if (t < sheet.Durations[frame]) { Frame = frame; return; }
            t -= sheet.Durations[frame];
        }
        Frame = sequence[^1];
    }

    /// <summary>Milliseconds until a once/hold tag finishes (one cycle for loop).</summary>
    public static double Length(SpriteTag tag, int[] durations) => Sequence(tag).Sum(frame => durations[frame]);

    public static int FirstFrame(SpriteTag tag) => tag.Direction is TagDirection.Reverse or TagDirection.PingPongReverse ? tag.To : tag.From;

    private int[] SequenceFor(SpriteTag tag)
    {
        if (!sequences.TryGetValue(tag.Name, out var found)) sequences[tag.Name] = found = Sequence(tag);
        return found;
    }

    private double Sum(int[] frames) => frames.Sum(frame => sheet.Durations[frame]);

    private static int[] Sequence(SpriteTag tag)
    {
        var forward = Enumerable.Range(tag.From, tag.To - tag.From + 1).ToArray();
        var first = tag.Direction is TagDirection.Reverse or TagDirection.PingPongReverse ? forward.Reverse().ToArray() : forward;
        bool pingPong = tag.Direction is TagDirection.PingPong or TagDirection.PingPongReverse;
        int[] cycle = pingPong && first.Length > 2 ? [.. first, .. first[1..^1].Reverse()] : first;
        if (tag.Play == TagPlay.Loop || first.Length == 1) return cycle;
        var all = Enumerable.Repeat(cycle, tag.Repeat).SelectMany(frames => frames).ToList();
        if (pingPong && first.Length > 1) all.Add(first[0]); // a finite ping-pong ends where it started
        return [.. all];
    }
}
