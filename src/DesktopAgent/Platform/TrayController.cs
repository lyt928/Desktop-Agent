using System;
using System.Linq;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using DesktopAgent.Character;
using DesktopAgent.Common.Navigation;

namespace DesktopAgent.Platform;

internal sealed class TrayController : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly CharacterWindow character;
    private readonly Action exit;
    private GlassMenuWindow? radial;

    private SettingsWindow? settings;


    public TrayController(CharacterWindow character, Action exit)
    {
        this.character = character;
        this.exit = exit;
        // 7-7d: themed renderer and Hada Sans 13px (system default font when it cannot be loaded).
        if (TrayMenuFont.Create() is { } font) menu.Font = font;
        ApplyRenderer();
        DesktopAgent.Appearance.AppTheme.Changed += ApplyRenderer;
        character.PreviewMouseDown += OnCharacterPointerDown;
        // Only an explicitly opened menu takes foreground. The character stays non-activating.
        // Without foreground ownership, clicking another app may not dismiss a popup
        // opened from the WS_EX_NOACTIVATE character window.
        menu.Opened += (_, _) => SetForegroundWindow(menu.Handle);
        var assetStatus = menu.Items.Add(character.AssetStatus);
        assetStatus.Enabled = false;
        menu.Opening += (_, _) => { radial?.Dismiss(false); assetStatus.Text = character.AssetStatus; character.SetMenuOpen(true); };
        menu.Closed += (_, _) => character.SetMenuOpen(settings?.IsVisible == true);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("오리 보이기(&S)", null, (_, _) => character.Show());
        menu.Items.Add("오리 숨기기(&H)", null, (_, _) => character.Hide());
        menu.Items.Add("주 화면으로 가져오기(&R)", null, (_, _) =>
        {
            character.Show();
            character.ReturnToPrimaryScreen();
        });
        menu.Items.Add(new ToolStripSeparator());
        var modes = new ToolStripMenuItem("오리(&M)");
        foreach (var (label, mode) in new[] {
            ("같이 보기", CompanionMode.WatchTogether),
            ("집중 모드", CompanionMode.Focus) })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => character.ToggleMode(mode));
            modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);
        menu.Items.Add("메뉴 열기", null, (_, _) => ShowMenu());
        menu.Items.Add("설정(&G)", null, (_, _) => ShowSettings());
        menu.Opening += (_, _) =>
        {
            for (int i = 0; i < 2; i++)
                ((ToolStripMenuItem)modes.DropDownItems[i]).Checked = (int)character.Mode == i + 1;
        };
        modes.DropDownItems.Add(new ToolStripSeparator());
        modes.DropDownItems.Add(new ToolStripMenuItem("직접 조작", null,
            (_, _) => { menu.Close(); character.ToggleManualControl(); }) { Name = "Character_Manual", ToolTipText = "방향키로 이동 · Esc로 끝" });
        modes.DropDownItems.Add(new ToolStripMenuItem("춤추기", null,
            (_, _) => { menu.Close(); character.StartDance(); }) { Name = "Character_Dance", ToolTipText = "10초 동안" });
        modes.DropDown.ShowItemToolTips = true;
        foreach (var group in FeatureCatalog.Groups)
        {
            var category = new ToolStripMenuItem(group.Label) { Name = "Category_" + group.Id };
            if (group.DirectEntry is { } direct)
            {
                category.Click += (_, _) => { menu.Close(); direct.Open!(); };
                menu.Items.Add(category);
                continue;
            }
            foreach (var feature in group.Entries)
            {
                var item = new ToolStripMenuItem(feature.CanOpen ? feature.Label : feature.Label + " · " + feature.Status)
                    { Name = "Feature_" + feature.Id, Enabled = feature.CanOpen };
                item.Click += (_, _) =>
                {
                    if (!feature.CanOpen) return;
                    menu.Close();
                    feature.Open!();
                };
                category.DropDownItems.Add(item);
            }
            menu.Items.Add(category);
        }
        menu.Opening+=(_,_)=> {
            foreach(var group in FeatureCatalog.Groups) {
                if(menu.Items["Category_"+group.Id] is not ToolStripMenuItem category)continue;
                category.Visible=group.Entries.Any(f=>MenuVisibility.IsVisible(f.Id));
                foreach(var feature in group.Entries)
                    if(category.DropDownItems["Feature_"+feature.Id] is ToolStripMenuItem item)item.Visible=MenuVisibility.IsVisible(feature.Id);
            }
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("앱 종료(&X)", null, (_, _) => exit());
        icon = new NotifyIcon
        {
            Icon = CreateDuckIcon(),
            Text = "Desktop Agent",

            Visible = true
        };
        icon.DoubleClick += (_, _) => character.Show();
        icon.MouseUp += (_, e) => { if(e.Button == MouseButtons.Right) ShowMenu(); };
    }

    // Theme renderer, or the system one in high contrast; repainted when the theme changes.
    private void ApplyRenderer()
    {
        menu.Renderer = System.Windows.SystemParameters.HighContrast ? new ToolStripProfessionalRenderer() : new TrayMenuRenderer();
        foreach (ToolStripItem item in menu.Items) Pad(item);
        menu.Invalidate();
        static void Pad(ToolStripItem item)
        {
            if (item is ToolStripMenuItem menuItem)
            {
                menuItem.Padding = new Padding(4, 7, 4, 7); // about 32px rows
                foreach (ToolStripItem child in menuItem.DropDownItems) Pad(child);
            }
        }
    }

    private static Icon CreateDuckIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            using var outline = new SolidBrush(Color.FromArgb(52, 61, 70));
            using var feather = new SolidBrush(Color.FromArgb(248, 247, 242));
            using var beak = new SolidBrush(Color.FromArgb(240, 163, 78));
            using var foot = new SolidBrush(Color.FromArgb(219, 121, 49));
            graphics.FillRectangle(outline, 10, 20, 20, 9);
            graphics.FillRectangle(feather, 11, 20, 18, 8);
            graphics.FillRectangle(outline, 12, 5, 14, 20);
            graphics.FillRectangle(feather, 13, 6, 12, 18);
            graphics.FillRectangle(outline, 3, 14, 11, 7);
            graphics.FillRectangle(beak, 4, 15, 10, 5);
            graphics.FillRectangle(outline, 21, 12, 2, 2);
            graphics.FillRectangle(foot, 16, 28, 4, 3);
            graphics.FillRectangle(foot, 24, 28, 4, 3);
        }
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    private bool suspended;
    internal void SetSuspended(bool value)
    {
        suspended = value;
        menu.Enabled = !value;
        if (value) { menu.Close(); radial?.Dismiss(false); }
    }
    public void ShowMenu() { if (!suspended) ShowGlass(Cursor.Position); }

    public void ShowToolsMenu() { if (!suspended) ShowGlass(Cursor.Position, "Tools"); }

    public Task PrepareMenuAsync()
    {
        if(radial==null)
        {
            radial=new GlassMenuWindow(character,ShowSettings,exit,Cursor.Position,profile:
                ((App)System.Windows.Application.Current).MenuProfilePath);
            radial.Unavailable+=()=>{if(!suspended)menu.Show(Cursor.Position);};
        }
        return radial.PrepareAsync();
    }

    private void ShowGlass(Point point, string? group = null)
    {
        if (suspended) return;
        menu.Close();
        _=PrepareMenuAsync();
        if(radial!.Open(point,group))return;
        // The first click is serviced immediately; completion of prewarming never swaps this menu.
        menu.Show(point);
        if(group!=null&&menu.Items["Category_"+group] is ToolStripMenuItem category)category.ShowDropDown();
    }
    private void ShowSettings() => ShowSettings(null);
    /// <summary>Opens 설정, optionally on a page (e.g. "Subtitles" from the subtitle band, 7-7c).</summary>
    internal void ShowSettings(string? page)
    {
        if (suspended) return;
        radial?.Dismiss(false);

        if (settings?.IsVisible != true)
        {
            settings = new SettingsWindow(character, exit);
            settings.Closed += (_, _) => settings = null;
            settings.Open();
        }
        else settings.Activate();
        if (page is not null) settings.OpenPage(page);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    private void OnCharacterPointerDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // The character is non-activating, so clicking it does not raise Deactivated.
        radial?.Dismiss(false);

    }

    public void Dispose()
    {
        character.PreviewMouseDown -= OnCharacterPointerDown;
        DesktopAgent.Appearance.AppTheme.Changed -= ApplyRenderer;
        radial?.Close();

        settings?.Close();
        icon.Visible = false;
        icon.Icon?.Dispose();
        icon.Dispose();
        menu.Dispose();
    }
}
