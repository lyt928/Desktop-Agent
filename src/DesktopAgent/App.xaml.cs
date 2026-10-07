using System.Windows;
using Microsoft.Win32;
using System.Windows.Forms.Integration;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Notifications;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Notifications;
using DesktopAgent.Platform;

namespace DesktopAgent;

public partial class App : Application
{
    private TrayController? tray;
    private LocalProvider? workItems;
    private CalendarWindow? calendar;
    private CharacterWindow? character;
    private LocalNotificationService? notifications;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // ContextMenuStrip relies on WinForms message filters for Esc and dismissal.
        // WPF owns the dispatcher, so explicitly bridge it before creating the tray.
        WindowsFormsHost.EnableWindowsFormsInterop();
        var mainCharacter = new CharacterWindow();
        character = mainCharacter;
        MainWindow = mainCharacter;
        workItems = new LocalProvider();
        FeatureCatalog.ConfigureCalendar(() => OpenCalendar(mainCharacter));
        tray = new TrayController(mainCharacter, Shutdown);
        notifications = new LocalNotificationService(
            workItems,
            new CharacterNotificationPresenter(mainCharacter),
            () => mainCharacter.IsNotificationSuppressed);
        mainCharacter.NotificationSuppressionChanged += OnNotificationSuppressionChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        mainCharacter.MouseRightButtonUp += (_, args) =>
        {
            tray.ShowMenu();
            args.Handled = true;
        };
        mainCharacter.Show();
        notifications.Start();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (character is not null)
            character.NotificationSuppressionChanged -= OnNotificationSuppressionChanged;
        calendar?.Close();
        tray?.Dispose();
        if (notifications is not null)
            await notifications.DisposeAsync();
        base.OnExit(e);
    }

    private void OnNotificationSuppressionChanged(object? sender, EventArgs e)
    {
        if (character is { IsNotificationSuppressed: false })
            notifications?.RequestImmediateCheck();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            notifications?.RequestImmediateCheck();
    }

    private void OpenCalendar(CharacterWindow character)
    {
        if (calendar?.IsVisible == true)
        {
            calendar.Activate();
            return;
        }

        calendar = new CalendarWindow(workItems!, character);
        calendar.Closed += (_, _) => calendar = null;
        calendar.Open();
    }
}
