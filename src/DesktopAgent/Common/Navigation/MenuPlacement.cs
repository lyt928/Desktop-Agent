using System;
using System.Drawing;
using System.Linq;

namespace DesktopAgent.Common.Navigation;

/// <summary>Physical pixels. Menu shape D: a list beside the character and a submenu on its far side.</summary>
public static class MenuPlacement
{
    /// <param name="Main">List rectangle relative to <paramref name="Viewport"/>.</param>
    /// <param name="MenuLeftOfCharacter">The list sits left of the character, so it slides in from the right.</param>
    /// <param name="SubmenuLeft">Submenus open on the list's left side.</param>
    public sealed record Layout(Rectangle Viewport, Rectangle Main, bool MenuLeftOfCharacter, bool SubmenuLeft);

    /// <summary>
    /// Places the list <paramref name="gap"/> away from the character (or at <paramref name="anchor"/> without one).
    /// The viewport also reserves the submenu column and <paramref name="slide"/> pixels on the character side for the opening motion.
    /// </summary>
    public static Layout Arrange(Rectangle work, Rectangle? character, Point anchor, int mainWidth, int submenuWidth,
        int mainHeight, int height, int gap, int slide)
    {
        int column = mainWidth + gap / 2 + submenuWidth;
        bool menuLeft, submenuLeft;
        int mainX, centerY;
        if (character is { } pet && work.IntersectsWith(pet))
        {
            int right = work.Right - (pet.Right + gap), left = pet.Left - gap - work.Left;
            menuLeft = right < column && (left >= column || left > right);
            mainX = menuLeft ? pet.Left - gap - mainWidth : pet.Right + gap;
            // Prefer the far side; when only the list fits, the submenu opens back over the character.
            int far = menuLeft ? left : right;
            submenuLeft = far >= column ? menuLeft : !menuLeft;
            centerY = pet.Top + pet.Height / 2;
        }
        else
        {
            menuLeft = false; mainX = anchor.X;
            submenuLeft = work.Right - mainX < column;
            centerY = anchor.Y + mainHeight / 2;
        }
        int subX = submenuLeft ? mainX - gap / 2 - submenuWidth : mainX + mainWidth + gap / 2;
        int x0 = Math.Min(mainX, subX), x1 = Math.Max(mainX + mainWidth, subX + submenuWidth);
        if (character.HasValue) { if (menuLeft) x1 += slide; else x0 -= slide; }
        var viewport = Fit(work, x0, centerY - mainHeight / 2, x1 - x0, Math.Max(height, mainHeight));
        // Fit may shift or shrink the viewport; keep the list inside it on its own column.
        int localX = Math.Clamp(mainX - viewport.X, 0, Math.Max(0, viewport.Width - mainWidth));
        return new Layout(viewport, new Rectangle(localX, 0, Math.Min(mainWidth, viewport.Width), Math.Min(mainHeight, viewport.Height)),
            menuLeft, submenuLeft);
    }

    public static Rectangle Calculate(Rectangle work, Rectangle? character, Point anchor, int width, int height, int gap)
    {
        if(character is not { } pet || !work.IntersectsWith(pet))
            return Fit(work, anchor.X-width/2, anchor.Y-height/2, width, height);
        var slots=new[]{
            Rectangle.FromLTRB(work.Left,work.Top,Math.Max(work.Left,pet.Left-gap),work.Bottom),
            Rectangle.FromLTRB(Math.Min(work.Right,pet.Right+gap),work.Top,work.Right,work.Bottom),
            Rectangle.FromLTRB(work.Left,work.Top,work.Right,Math.Max(work.Top,pet.Top-gap)),
            Rectangle.FromLTRB(work.Left,Math.Min(work.Bottom,pet.Bottom+gap),work.Right,work.Bottom)};
        var candidates=slots.Where(s=>s.Width>0&&s.Height>0)
            .Select(s=>Fit(s,anchor.X-width/2,anchor.Y-height/2,width,height)).ToArray();
        if(candidates.Length==0)return Fit(work,anchor.X-width/2,anchor.Y-height/2,width,height);
        return candidates.OrderByDescending(r=>(long)r.Width*r.Height)
            .ThenBy(r=>Math.Pow(r.Left+r.Width/2d-anchor.X,2)+Math.Pow(r.Top+r.Height/2d-anchor.Y,2)).First();
    }
    private static Rectangle Fit(Rectangle slot,int x,int y,int width,int height)
    {
        width=Math.Min(width,slot.Width);height=Math.Min(height,slot.Height);
        return new Rectangle(Math.Clamp(x,slot.Left,slot.Right-width),Math.Clamp(y,slot.Top,slot.Bottom-height),width,height);
    }
}
