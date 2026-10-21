using System;
using System.IO;
using System.Text.Json;
using DesktopAgent.Common.Events;
using DesktopAgent.Common.Navigation;
using DesktopAgent.Common.Services;
using DesktopAgent.Features.FileOrganization;

internal static class SharedBoundaryTests
{
    internal static void Run()
    {
        Check(LocalWebSurface.IsTrusted("https://menu.local/news.html?x=1", "menu.local", "/news.html"), "trusted news page keeps query support");
        foreach (string uri in new[] { "http://menu.local/news.html", "https://menu.local:444/news.html", "https://other.local/news.html", "https://menu.local/index.html", "not a URI" })
            Check(!LocalWebSurface.IsTrusted(uri, "menu.local", "/news.html"), "news page rejects wrong scheme/port/host/path");
        Check(LocalWebSurface.IsTrusted("https://menu.local/index.html", "menu.local"), "menu retains its origin-wide policy");
        Check(!LocalWebSurface.IsTrusted("https://menu.local/storage.html", "storage.local", "/storage.html"), "storage does not inherit menu authority");
        foreach (string json in new[] { "{", "[]", "null", "{}", "{\"type\":3}", "{\"type\":\"\"}" })
            Check(!StorageWebCommand.TryParse(json, out _), "malformed storage command is rejected without dispatch");
        Check(StorageWebCommand.TryParse("{\"type\":\"select\",\"id\":\"fixture\",\"value\":\"x\"}", out var command) && command == new StorageWebCommand("select", "fixture", "x"), "typed storage command preserves fields");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        Check(LocalTimeResolver.Resolve(new DateTime(2026, 3, 8, 2, 30, 0), zone, out _) == LocalTimeResolution.Invalid, "DST gap is distinguished");
        Check(LocalTimeResolver.Resolve(new DateTime(2026, 11, 1, 1, 30, 0), zone, out _) == LocalTimeResolution.Ambiguous, "DST overlap is distinguished");
        Check(LocalTimeResolver.Resolve(new DateTime(2026, 1, 10, 12, 0, 0), zone, out var instant) == LocalTimeResolution.Success && instant.UtcDateTime.Hour == 17, "ordinary local instant retains offset semantics");
        var failure = LocalDiagnostics.Record(FailureArea.StorageInitialize, new IOException("SECRET_PATH_AND_KEY"));
        Check(failure.Kind == "io" && !JsonSerializer.Serialize(failure).Contains("SECRET"), "diagnostics omit exception content");
        Check(LocalDiagnostics.Record(FailureArea.NewsInitialize, new TimeoutException()).Kind == "timeout", "timeout stage is observable");
        Check(LocalDiagnostics.Record(FailureArea.StorageCommand, new OperationCanceledException()).Kind == "cancelled", "cancellation is distinguished from failure");
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS RF07: " + message);
    }
}
