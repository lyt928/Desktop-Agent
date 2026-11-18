using System;
using System.Windows.Media.Animation;

namespace DesktopAgent.Appearance;

/// <summary>
/// Motion M2 (design rule chapter 2). Mirrors the web tokens in WebUI/appearance.css :root
/// (--ui-dur-*, --ui-slide*, --ui-ease, --ui-ease-close); change both together.
/// </summary>
internal static class MotionTokens
{
    /// <summary>--ui-dur-open: menus and windows appear.</summary>
    internal static readonly TimeSpan Open = TimeSpan.FromMilliseconds(200);
    /// <summary>--ui-dur-close: menus and windows disappear, no overshoot.</summary>
    internal static readonly TimeSpan Close = TimeSpan.FromMilliseconds(120);
    /// <summary>--ui-dur-sub: side submenus.</summary>
    internal static readonly TimeSpan Sub = TimeSpan.FromMilliseconds(160);
    /// <summary>--ui-dur-hover: hover backgrounds.</summary>
    internal static readonly TimeSpan Hover = TimeSpan.FromMilliseconds(100);
    /// <summary>--ui-stagger: delay between list items.</summary>
    internal static readonly TimeSpan Stagger = TimeSpan.FromMilliseconds(18);
    /// <summary>--ui-slide: opening travel, in DIPs.</summary>
    internal const double Slide = 12;
    /// <summary>--ui-slide-sub: submenu travel; also the short closing drift of windows.</summary>
    internal const double SlideSmall = 6;
    /// <summary>--ui-ease: cubic-bezier(.22,1,.36,1).</summary>
    internal static readonly KeySpline Ease = Frozen(new KeySpline(.22, 1, .36, 1));
    /// <summary>--ui-ease-close: CSS ease-in, cubic-bezier(.42,0,1,1).</summary>
    internal static readonly KeySpline EaseClose = Frozen(new KeySpline(.42, 0, 1, 1));
    private static KeySpline Frozen(KeySpline spline) { spline.Freeze(); return spline; }
}
