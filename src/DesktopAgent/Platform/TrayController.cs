using System;
using System.Drawing;
using System.Windows.Forms;

namespace DesktopAgent.Platform;

internal sealed class TrayController : IDisposable
{
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();

    public TrayController(CharacterWindow character, Action exit)
    {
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
            Text = "Desktop Agent · T01 임시 캐릭터",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.DoubleClick += (_, _) => character.Show();
    }

    public void ShowMenu() => menu.Show(Cursor.Position);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
    }
}
