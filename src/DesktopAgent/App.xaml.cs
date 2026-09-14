using System.Windows;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var character = new CharacterWindow();
        MainWindow = character;
        tray = new TrayController(character, Shutdown);
        character.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        character.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        base.OnExit(e);
    }
}
