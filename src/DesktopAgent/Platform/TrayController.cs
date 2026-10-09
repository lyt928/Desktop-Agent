using System;
using System.Drawing;
using System.Runtime.InteropServices;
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
    private RadialMenuWindow? radial;
    private LinearMenuWindow? linear;
    private SettingsWindow? settings;
    private bool preferLinear;

    public TrayController(CharacterWindow character, Action exit)
    {
        this.character = character;
        this.exit = exit;
        menu.BackColor = Color.FromArgb(245, 249, 252);
        menu.ForeColor = Color.FromArgb(36, 66, 87);
        menu.Font = new Font("Malgun Gothic", 9f);
        character.PreviewMouseDown += OnCharacterPointerDown;
        // Only an explicitly opened menu takes foreground. The character stays non-activating.
        // Without foreground ownership, clicking another app may not dismiss a popup
        // opened from the WS_EX_NOACTIVATE character window.
        menu.Opened += (_, _) => SetForegroundWindow(menu.Handle);
        var assetStatus = menu.Items.Add(character.AssetStatus);
        assetStatus.Enabled = false;
        menu.Opening += (_, _) => { radial?.Close(); linear?.Close(); assetStatus.Text = character.AssetStatus; character.SetMenuOpen(true); };
        menu.Closed += (_, _) => character.SetMenuOpen(settings?.IsVisible == true);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("캐릭터 표시(&S)", null, (_, _) => character.Show());
        menu.Items.Add("캐릭터 숨김(&H)", null, (_, _) => character.Hide());
        menu.Items.Add("주 화면으로 가져오기(&R)", null, (_, _) =>
        {
            character.Show();
            character.ReturnToPrimaryScreen();
        });
        menu.Items.Add(new ToolStripSeparator());
        var quiet = new ToolStripMenuItem("방해 금지 · 배회/반응 멈춤(&D)", null, (_, _) => character.ToggleDoNotDisturb());
        menu.Items.Add(quiet);
        var modes = new ToolStripMenuItem("캐릭터 · 동반 모드(&M)");
        foreach (var (label, mode) in new[] {
            ("같이 보기 (기존)", CompanionMode.WatchTogether),
            ("집중", CompanionMode.Focus) })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => character.ToggleMode(mode));
            modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);
        var layout = new ToolStripMenuItem("우클릭에 선형 메뉴 사용(&L)", null, (_, _) => preferLinear = !preferLinear);
        menu.Items.Add(layout);
        menu.Items.Add("설정(&G)", null, (_, _) => ShowSettings());
        menu.Opening += (_, _) =>
        {
            quiet.Checked = character.DoNotDisturb;
            layout.Checked = preferLinear;
            for (int i = 0; i < 2; i++)
                ((ToolStripMenuItem)modes.DropDownItems[i]).Checked = (int)character.Mode == i + 1;
        };
        modes.DropDownItems.Add(new ToolStripSeparator());
        modes.DropDownItems.Add(new ToolStripMenuItem(FeatureCatalog.CharacterInteraction.Label + " · " + FeatureCatalog.CharacterInteraction.Status)
            { Enabled = false, Name = "Feature_CharacterInteraction" });
        foreach (var group in FeatureCatalog.Groups)
        {
            var category = new ToolStripMenuItem(group.Label) { Name = "Category_" + group.Id };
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
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("앱 종료(&X)", null, (_, _) => exit());
        icon = new NotifyIcon
        {
            Icon = CreateDuckIcon(),
            Text = "Desktop Agent",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.DoubleClick += (_, _) => character.Show();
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

    public void ShowMenu()
    {
        radial?.Close();
        linear?.Close();
        var point = Cursor.Position;
        // A readable linear fallback is safer than shrinking text on a small work area.
        var work = Screen.FromPoint(point).WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(character);
        if (work.Width < 280 * dpi.DpiScaleX || work.Height < 280 * dpi.DpiScaleY)
        { menu.Show(point); return; }
        if (preferLinear || work.Width < 520 * dpi.DpiScaleX || work.Height < 416 * dpi.DpiScaleY)
        { ShowLinear(point); return; }
        ShowRadial(point);
    }

    public void ShowToolsMenu()
    {
        ShowLinear(Cursor.Position);
        ((System.Windows.Controls.Button)linear!.FindName("Category_Tools"))
            .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }

    private void ShowRadial(Point point)
    {
        linear?.Close();
        radial = new RadialMenuWindow(character, () =>
        {
            preferLinear = true;
            ShowLinear(point);
        }, ShowSettings, point);
        radial.Closed += (_, _) => radial = null;
        radial.Open();
    }

    private void ShowLinear(Point point)
    {
        radial?.Close();
        linear = new LinearMenuWindow(character, () =>
        {
            preferLinear = false;
            ShowRadial(point);
        }, ShowSettings, point);
        linear.Closed += (_, _) => linear = null;
        linear.Open();
    }

    private void ShowSettings()
    {
        radial?.Close();
        linear?.Close();
        if (settings?.IsVisible == true) { settings.Activate(); return; }
        settings = new SettingsWindow(character, exit);
        settings.Closed += (_, _) => settings = null;
        settings.Open();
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
        radial?.Close();
        linear?.Close();
    }

    public void Dispose()
    {
        character.PreviewMouseDown -= OnCharacterPointerDown;
        radial?.Close();
        linear?.Close();
        settings?.Close();
        icon.Visible = false;
        icon.Icon?.Dispose();
        icon.Dispose();
        menu.Dispose();
    }
}
