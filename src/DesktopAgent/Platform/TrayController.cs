using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DesktopAgent.Platform;

internal sealed class TrayController : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();

    public TrayController(CharacterWindow character, Action exit)
    {
        // Only an explicitly opened menu takes foreground. The character stays non-activating.
        // Without foreground ownership, clicking another app may not dismiss a popup
        // opened from the WS_EX_NOACTIVATE character window.
        menu.Opened += (_, _) => SetForegroundWindow(menu.Handle);
        var assetStatus = menu.Items.Add(character.AssetStatus);
        assetStatus.Enabled = false;
        menu.Opening += (_, _) => { assetStatus.Text = character.AssetStatus; character.SetMenuOpen(true); };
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

    public void ShowMenu() => menu.Show(Cursor.Position);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr handle);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
    }
}
