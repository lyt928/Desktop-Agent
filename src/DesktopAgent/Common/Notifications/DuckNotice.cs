using System;
using System.Collections.Generic;
using System.Globalization;

namespace DesktopAgent.Common.Notifications;

/// <summary>Which window a duck notice opens when clicked.</summary>
public enum DuckNoticeTarget { None, Timer, News, Weather, PcDiagnostics }

/// <summary>A Galmuri Mono value next to the icon; <paramref name="Color"/> is a theme role (e.g. "accent-2-text"), null = ink.</summary>
public sealed record DuckNoticeValue(string Text, string? Color = null);

/// <summary>
/// One duck bubble (docs/features/menu-redesign.md 7-7a): an icon with its colour role, optional mono values, an
/// optional small badge icon, and the sentence kept only for the tooltip and screen readers. Services decide when
/// to raise one (their rules are unchanged); CharacterWindow.ShowNotification draws it.
/// </summary>
public sealed record DuckNotice(string Kind, string Icon, string IconColor, IReadOnlyList<DuckNoticeValue> Values, string Speech,
    DuckNoticeTarget Opens = DuckNoticeTarget.None, string? Badge = null, string? BadgeColor = null)
{
    /// <summary>'25:00' for minutes (and '1:30:00' from an hour).</summary>
    public static string Clock(int minutes) => minutes >= 60
        ? $"{minutes / 60}:{minutes % 60:D2}:00"
        : $"{minutes:D2}:00";

    public static string Minutes(int minutes) => minutes >= 60
        ? (minutes % 60 == 0 ? $"{minutes / 60}시간" : $"{minutes / 60}시간 {minutes % 60}분")
        : $"{minutes}분";

    public static string Degrees(double value) => Math.Round(value).ToString("0", CultureInfo.InvariantCulture) + "°";
}
