using System;
using System.Drawing;

namespace DesktopAgent.Character;

public static class WorkArea
{
    public static Point Clamp(int x, int y, int width, int height, Rectangle work) => new(
        Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width)),
        Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height)));
}
