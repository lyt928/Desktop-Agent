using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DesktopAgent.Character;

namespace DesktopAgent.Platform;

internal sealed class TrayController : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly CharacterWindow character;
    private readonly Action exit;
    private RadialMenuWindow? radial;
    private bool preferLinear;

    public TrayController(CharacterWindow character, Action exit)
    {
        this.character = character;
        this.exit = exit;
        character.PreviewMouseDown += OnCharacterPointerDown;
        // Only an explicitly opened menu takes foreground. The character stays non-activating.
        // Without foreground ownership, clicking another app may not dismiss a popup
        // opened from the WS_EX_NOACTIVATE character window.
        menu.Opened += (_, _) => SetForegroundWindow(menu.Handle);
        var assetStatus = menu.Items.Add(character.AssetStatus);
        assetStatus.Enabled = false;
        menu.Opening += (_, _) => { radial?.Close(); assetStatus.Text = character.AssetStatus; character.SetMenuOpen(true); };
        menu.Closed += (_, _) => character.SetMenuOpen(false);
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
        var modes = new ToolStripMenuItem("동반 모드(&M)");
        foreach (var (label, mode) in new[] {
            ("기본", CompanionMode.Normal),
            ("같이 보기", CompanionMode.WatchTogether),
            ("집중", CompanionMode.Focus) })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => character.SetMode(mode));
            modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);
        var layout = new ToolStripMenuItem("우클릭에 선형 메뉴 사용(&L)", null, (_, _) => preferLinear = !preferLinear);
        menu.Items.Add(layout);
        menu.Opening += (_, _) =>
        {
            quiet.Checked = character.DoNotDisturb;
            layout.Checked = preferLinear;
            for (int i = 0; i < modes.DropDownItems.Count; i++)
                ((ToolStripMenuItem)modes.DropDownItems[i]).Checked = (int)character.Mode == i;
        };
        var future = new ToolStripMenuItem("기능 · 준비 중");
        foreach (var label in new[] { "작업", "일정", "채팅", "녹음", "소식", "설정" })
            future.DropDownItems.Add(new ToolStripMenuItem(label + " · 준비 중") { Enabled = false });
        menu.Items.Add(future);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("앱 종료(&X)", null, (_, _) => exit());
        icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Desktop Agent",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.DoubleClick += (_, _) => character.Show();
    }

    public void ShowMenu()
    {
        radial?.Close();
        var point = Cursor.Position;
        // A readable linear fallback is safer than shrinking text on a small work area.
        var work = Screen.FromPoint(point).WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(character);
        if (preferLinear || work.Width < 368 * dpi.DpiScaleX || work.Height < 460 * dpi.DpiScaleY)
        { menu.Show(point); return; }
        radial = new RadialMenuWindow(character, () =>
        {
            preferLinear = true;
            menu.Show(point);
        }, exit, point);
        radial.Closed += (_, _) => radial = null;
        radial.Open();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private void OnCharacterPointerDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // The character is non-activating, so clicking it does not raise Deactivated.
        radial?.Close();
    }

    public void Dispose()
    {
        character.PreviewMouseDown -= OnCharacterPointerDown;
        radial?.Close();
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
    }
}
