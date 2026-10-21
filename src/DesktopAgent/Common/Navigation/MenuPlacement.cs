using System;
using System.Drawing;
using System.Linq;

namespace DesktopAgent.Common.Navigation;

/// <summary>Physical pixels. The root ring surrounds the real character; details occupy separate free space.</summary>
public static class MenuPlacement
{
    public sealed record Layout(Rectangle Viewport, Rectangle Root, Rectangle Detail, bool Centered, bool Linear);

    public static Layout Arrange(Rectangle work, Rectangle? character, Point anchor, int width, int height, int gap)
    {
        // The ring center is (240,235) in the 480x520 root, above the footer.
        var root=new Rectangle(anchor.X-width/2,anchor.Y-(int)Math.Round(height*235d/520),width,height);
        bool linear=!work.Contains(root)||(character is { } pet&&!ContainsCharacter(root,pet,width/480d));
        bool centered=!linear&&character.HasValue;
        int shadow=linear?Math.Min((int)Math.Round(width*24d/480),Math.Min(work.Width,work.Height)/8):0;
        if(linear)
            root=Calculate(Rectangle.Inflate(work,-shadow,-shadow),character,anchor,(int)Math.Round(width*280d/480),(int)Math.Round(height*440d/520),gap);
        var detail=linear?root:Calculate(work,character,anchor,(int)Math.Round(width*380d/480),(int)Math.Round(height*420d/520),gap);
        var viewport=Rectangle.Union(root,detail);
        if(linear)viewport=Rectangle.Intersect(work,Rectangle.Inflate(viewport,shadow,shadow));
        return new Layout(viewport,new Rectangle(root.X-viewport.X,root.Y-viewport.Y,root.Width,root.Height),
            new Rectangle(detail.X-viewport.X,detail.Y-viewport.Y,detail.Width,detail.Height),centered,linear);
    }

    private static bool ContainsCharacter(Rectangle root,Rectangle pet,double scale)
    {
        if(root.Width<480*scale||root.Height<520*scale)return false;
        double cx=root.Left+240*scale,cy=root.Top+235*scale,r=109*scale;
        return new[]{new Point(pet.Left,pet.Top),new Point(pet.Right,pet.Top),new Point(pet.Left,pet.Bottom),new Point(pet.Right,pet.Bottom)}
            .All(p=>Math.Pow(p.X-cx,2)+Math.Pow(p.Y-cy,2)<=r*r);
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
