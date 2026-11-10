using System;
using System.Diagnostics;
using System.IO;

namespace DesktopAgent.Common.Services;

internal enum FailureArea { MenuInitialize, MenuProcess, NewsInitialize, NewsProcess, StorageInitialize, StorageProcess, StorageCommand, DashboardInitialize, DashboardProcess }
internal sealed record LocalFailure(FailureArea Area, string Kind, Guid CorrelationId);
internal static class LocalDiagnostics
{
    // Fixed categories only: never persist exception messages, paths, inputs, or credentials.
    internal static LocalFailure Record(FailureArea area, Exception? error = null)
    {
        string kind = error switch
        {
            OperationCanceledException => "cancelled", TimeoutException => "timeout",
            UnauthorizedAccessException => "access", IOException => "io",
            System.Text.Json.JsonException => "message", _ => "failure"
        };
        var failure = new LocalFailure(area, kind, Guid.NewGuid());
        Trace.TraceError("{0} {1} {2}", failure.Area, failure.Kind, failure.CorrelationId);
        return failure;
    }
}
