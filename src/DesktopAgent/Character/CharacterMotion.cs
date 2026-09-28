using System;
using System.Linq;
using System.Windows.Media.Imaging;

namespace DesktopAgent.Character;

// Presentation only: a missing optional clip falls back to idle, never changes work state.
public sealed class CharacterMotion(CharacterAssetResult assets)
{
    public bool Has(string name) => assets.Animations.ContainsKey(name);
    public int Duration(string name) => assets.Animations.TryGetValue(name, out var frames)
        ? frames.Sum(frame => frame.DurationMs) : 0;

    public BitmapSource? Frame(string name, double milliseconds, bool loop = false)
    {
        if (!assets.Animations.TryGetValue(name, out var frames)) return assets.Idle;
        var duration = Duration(name);
        milliseconds = double.IsFinite(milliseconds) ? Math.Max(0, milliseconds) : 0;
        milliseconds = loop ? milliseconds % duration : Math.Min(milliseconds, duration - 1);
        foreach (var frame in frames)
        {
            if (milliseconds < frame.DurationMs) return frame.Image;
            milliseconds -= frame.DurationMs;
        }
        return assets.Idle;
    }
}
