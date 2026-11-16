using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DesktopAgent.Appearance;

namespace DesktopAgent.Platform;

/// <summary>
/// Tray menu drawn with the app theme (docs/features/menu-redesign.md 7-7d): --solid background, --ink text, --muted
/// for disabled items, --selected under the pointer, --rule separators, accent check marks, a 1px --edge border.
/// Colours are read at paint time, so a theme change only needs a repaint. High contrast uses the system renderer.
/// The B2 gradient border is not drawn here (WinForms menus are drawn by the system frame; a plain edge is used).
/// </summary>
internal sealed class TrayMenuRenderer : ToolStripProfessionalRenderer
{
    public TrayMenuRenderer() : base(new ProfessionalColorTable { UseSystemColors = false }) { RoundedEdges = false; }

    private static System.Windows.Media.Color Token(string role) => AppTheme.Brush(role).Color;

    // Theme roles can be translucent (rule, edge, selected); WinForms paints opaque colours, so blend over --solid.
    internal static Color Solid(string role)
    {
        var top = Token(role);
        var back = Token("solid");
        double a = top.A / 255d;
        return Color.FromArgb(255,
            (int)Math.Round(top.R * a + back.R * (1 - a)),
            (int)Math.Round(top.G * a + back.G * (1 - a)),
            (int)Math.Round(top.B * a + back.B * (1 - a)));
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill = new SolidBrush(Solid("solid"));
        e.Graphics.FillRectangle(fill, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var fill = new SolidBrush(Solid("solid"));
        e.Graphics.FillRectangle(fill, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Solid("edge"));
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var bounds = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
        using var fill = new SolidBrush(e.Item.Selected && e.Item.Enabled ? Solid("selected") : Solid("solid"));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillRectangle(fill, bounds);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Solid("ink") : Solid("muted");
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Solid("rule"));
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == false ? Solid("muted") : Solid("ink");
        base.OnRenderArrow(e);
    }

    // Check mark: an accent tick (no box), same shape idea as the 2-1 checkbox.
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var pen = new Pen(Solid("accent"), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float x = r.Left + r.Width * .2f, y = r.Top + r.Height * .5f;
        e.Graphics.DrawLines(pen, new[] { new PointF(x, y), new PointF(r.Left + r.Width * .42f, r.Top + r.Height * .72f), new PointF(r.Left + r.Width * .8f, r.Top + r.Height * .3f) });
    }
}

/// <summary>Hada Sans for the tray menu, loaded from the app's embedded font (GDI and GDI+); null when unavailable.</summary>
internal static class TrayMenuFont
{
    private static PrivateFontCollection? fonts;
    private static IntPtr memory;

    [DllImport("gdi32.dll")]
    private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint length, IntPtr reserved, ref uint fonts);

    internal static Font? Create()
    {
        try
        {
            if (fonts is null)
            {
                var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/DesktopAgent;component/Assets/Fonts/HadaSans-Regular.ttf"));
                if (resource is null) return null;
                using var stream = resource.Stream;
                using var copy = new System.IO.MemoryStream();
                stream.CopyTo(copy);
                byte[] data = copy.ToArray();
                // The font data must outlive the menu: kept for the process lifetime.
                memory = Marshal.AllocCoTaskMem(data.Length);
                Marshal.Copy(data, 0, memory, data.Length);
                var collection = new PrivateFontCollection();
                collection.AddMemoryFont(memory, data.Length);
                uint count = 0;
                AddFontMemResourceEx(memory, (uint)data.Length, IntPtr.Zero, ref count); // GDI (TextRenderer) sees it too
                fonts = collection;
            }
            return fonts.Families.Length == 0 ? null : new Font(fonts.Families[0], 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch (Exception e) when (e is System.IO.IOException or ArgumentException or ExternalException or InvalidOperationException)
        {
            System.Diagnostics.Trace.WriteLine("Tray font failed: " + e.Message);
            return null;
        }
    }
}
