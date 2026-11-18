using System;

namespace DesktopAgent.Character;

/// <summary>
/// Moments a feature can report. Feature code sends only the name; which tag plays is decided by
/// <see cref="DuckReactions"/> (docs/features/duck-motion.md §7).
/// </summary>
public enum DuckReaction
{
    /// <summary>A file is being dragged over the duck (held until it leaves or drops).</summary>
    Catch,
    /// <summary>The file was dropped on the duck.</summary>
    Eat,
    /// <summary>Pet storage is checking (held until the next storage cue).</summary>
    Think,
    /// <summary>Registered, or a to-do was completed.</summary>
    Success,
    /// <summary>Something needs the user's attention.</summary>
    Alert,
    /// <summary>A timer phase ended (with a short sound).</summary>
    TimerDone,
    /// <summary>A calendar reminder appeared (with a short sound).</summary>
    Reminder,
}

/// <summary>§7 table in one place, plus the channel features use to report a moment.</summary>
public static class DuckReactions
{
    public static string Tag(DuckReaction reaction) => reaction switch
    {
        DuckReaction.Catch => "catch",
        DuckReaction.Eat => "eat",
        DuckReaction.Think => "think",
        DuckReaction.Success => "hop",
        DuckReaction.Alert => "alert",
        DuckReaction.TimerDone => "flap",
        DuckReaction.Reminder => "alert",
        _ => SpriteSheetData.Idle
    };

    /// <summary>Held reactions loop until the feature ends them; the rest play once.</summary>
    public static bool Held(DuckReaction reaction) => reaction is DuckReaction.Catch or DuckReaction.Think;

    /// <summary>Answers to what the user is doing with the pointer right now: allowed in every mode.</summary>
    public static bool FromUser(DuckReaction reaction) => reaction is DuckReaction.Catch or DuckReaction.Eat;

    /// <summary>Big moves (rule 5: once while a notice bubble is up).</summary>
    public static bool Big(DuckReaction reaction) => reaction is DuckReaction.Success or DuckReaction.TimerDone;

    /// <summary>§8: only the moments the user must not miss make a sound.</summary>
    public static bool HasSound(DuckReaction reaction) => reaction is DuckReaction.TimerDone or DuckReaction.Reminder;

    /// <summary>Raised on any thread; the duck window moves it to its own dispatcher.</summary>
    public static event Action<DuckReaction>? Sent;

    public static void Send(DuckReaction reaction) => Sent?.Invoke(reaction);
}
