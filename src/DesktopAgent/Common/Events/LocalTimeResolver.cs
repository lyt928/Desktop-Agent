using System;

namespace DesktopAgent.Common.Events;

internal enum LocalTimeResolution { Success, Invalid, Ambiguous, OutOfRange }

internal static class LocalTimeResolver
{
    internal static LocalTimeResolution Resolve(DateTime value, TimeZoneInfo zone, out DateTimeOffset instant)
    {
        instant = default;
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) return LocalTimeResolution.Invalid;
        if (zone.IsAmbiguousTime(local)) return LocalTimeResolution.Ambiguous;
        try { instant = new DateTimeOffset(local, zone.GetUtcOffset(local)); return LocalTimeResolution.Success; }
        catch (ArgumentException) { return LocalTimeResolution.OutOfRange; }
    }
}
