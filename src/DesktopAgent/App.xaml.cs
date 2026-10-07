using System.Windows;
using System.Windows.Forms.Integration;
using DesktopAgent.Platform;
using DesktopAgent.Features.FileOrganization;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;
    public StorageController Storage { get; }
    public App() : this(new StorageController()) { }
    public App(StorageController storage) => Storage = storage;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var character = new CharacterWindow();
        character.ConnectStorageFeedback(Storage.Feedback);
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
        Storage.Shutdown();
        base.OnExit(e);
    }
}
