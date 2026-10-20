using System;
using System.IO;
using DesktopAgent.Features.ResourceMonitoring;

internal static class ResourceMonitorTests
{
    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-ResourceMonitorPreview-" + Guid.NewGuid().ToString("N"));
        string databasePath = Path.Combine(root, "resource-monitor.db");
        string settingsPath = Path.Combine(root, "resource-monitor-settings.json");
        int notificationCount = 0;
        string? message = null;
        var session = new ResourceMonitorSession(
            new ResourceSampleStore(databasePath),
            new ResourceMonitorSettingsStore(settingsPath),
            text =>
            {
                notificationCount++;
                message = text;
                return true;
            });

        Check(session.PreviewSyntheticWarning() == ResourceMonitorPreviewResult.Displayed,
            "synthetic trend reaches the character notification callback");
        Check(notificationCount == 1, "preview delivers exactly one notification");
        Check(message is not null && message.Contains("시뮬레이션", StringComparison.Ordinal) &&
              message.Contains("예시", StringComparison.Ordinal), "preview message clearly labels simulated data");
        Check(!session.IsEnabled, "preview does not enable background monitoring");
        Check(!File.Exists(databasePath) && !File.Exists(settingsPath) && !Directory.Exists(root),
            "preview does not create database and settings files");

        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS: T27 {name}");
    }
}
