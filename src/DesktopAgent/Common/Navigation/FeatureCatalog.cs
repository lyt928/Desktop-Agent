using System;
using System.Linq;
using System.Collections.Generic;
using DesktopAgent.Features;
using DesktopAgent.Features.StickyNotes;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.Search;
using DesktopAgent.Features.Calendar;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using DesktopAgent.Views;
using DesktopAgent.Services;

namespace DesktopAgent.Common.Navigation;

public enum FeatureAvailability { Planned, Available, SetupRequired, Unavailable }

public sealed record FeatureEntry(string Id, string Label,
    FeatureAvailability Availability = FeatureAvailability.Planned, Action? Open = null)
{
    public bool CanOpen => Availability == FeatureAvailability.Available && Open is not null;
    public string Status => Availability switch
    {
        FeatureAvailability.Available when Open is not null => "사용 가능",
        FeatureAvailability.SetupRequired => "연결 설정 필요",
        FeatureAvailability.Unavailable => "사용 불가",
        _ => "준비 중"
    };
}

public sealed record FeatureGroup(string Id, string Label, IReadOnlyList<FeatureEntry> Entries)
{
    public FeatureEntry? DirectEntry => Id is "Files" or "Chat" && Entries.Count == 1 && Entries[0].CanOpen
        ? Entries[0] : null;
}

public static class FeatureCatalog
{
    public static Action? OpenTimer { private get; set; }
    private static Action? calendarOpen;
    private static Action? recordingOpen;
    private static Action? chatOpen;
    private static Action? resourcesOpen;
    private static Action? newsOpen;
    private static Action? weatherOpen;
    private static SubtitleWindow? translation;
    public static Task StopTranslationAsync() => translation?.ShutdownAsync() ?? Task.CompletedTask;
    private static void OpenTranslation()
    {
        if (translation is not null) { translation.Activate(); return; }
        var window = translation = new SubtitleWindow { Owner = Application.Current.MainWindow };
        window.Closed += (_, _) => { if (ReferenceEquals(translation, window)) translation = null; };
        window.Loaded += (_, _) => {
            var owner = window.Owner; if (owner is null) return;
            var area = SystemParameters.WorkArea;
            window.Left = Math.Clamp(owner.Left + (owner.Width - window.ActualWidth) / 2, area.Left, Math.Max(area.Left, area.Right - window.ActualWidth));
            window.Top = Math.Clamp(owner.Top + owner.Height + 10, area.Top, Math.Max(area.Top, area.Bottom - window.ActualHeight));
        };
        window.Show();
    }
    public static void ConfigureWeather(Action? open) { weatherOpen = open; Groups = BuildGroups(); }
    public static void ConfigureNews(Action? open) { newsOpen = open; Groups = BuildGroups(); }
    public static void ConfigureChat(Action? open) { chatOpen = open; Groups = BuildGroups(); }
    public static void ConfigureRecording(Action? open) { recordingOpen = open; Groups = BuildGroups(); }
    public static void ConfigureResources(Action? open) { resourcesOpen = open; Groups = BuildGroups(); }

    public static IReadOnlyList<FeatureGroup> Groups { get; private set; } = BuildGroups();
    public static IReadOnlyList<FeatureGroup> MenuGroups => Groups.Select(g => new FeatureGroup(g.Id, g.Label,
        g.Entries.Where(f => MenuVisibility.IsVisible(f.Id)).ToArray())).Where(g => g.Entries.Count > 0).ToArray();

    public static void ConfigureCalendar(Action? open)
    {
        calendarOpen = open;
        Groups = BuildGroups();
    }

    private static IReadOnlyList<FeatureGroup> BuildGroups() => Array.AsReadOnly(new[]
    {
        new FeatureGroup("Recording", "녹음·같이보기", Array.AsReadOnly(new[] {
            new FeatureEntry("RecordingSummary", "회의록 녹음·요약", recordingOpen == null ? FeatureAvailability.Planned : FeatureAvailability.Available, recordingOpen),
            new FeatureEntry("WatchTogether", "같이보기"),
            new FeatureEntry("Translation", "음성 자막 · 번역 준비 중", FeatureAvailability.Available, OpenTranslation)
        })),

        new FeatureGroup("Schedule", "일정·메모", Array.AsReadOnly(new[] {
            calendarOpen is null
                ? new FeatureEntry("Calendar", "캘린더")
                : new FeatureEntry("Calendar", "캘린더", FeatureAvailability.Available, calendarOpen),
            new FeatureEntry("Gantt", "간트 차트", FeatureAvailability.Available, GanttWindow.Open),
            new FeatureEntry("Todos", "Todo list", FeatureAvailability.Available, PersonalOrganizerWindow.OpenTodos),
            new FeatureEntry("StickyNotes", "스티커 메모", FeatureAvailability.Available, StickyNoteWindow.OpenNew),
            new FeatureEntry("CampusAnnouncement", "수업 공지 붙여넣기·등록", FeatureAvailability.Available, AnnouncementWindow.Open),
            new FeatureEntry("ScheduleAutomation", "일정 등록", chatOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, chatOpen) })),

        new FeatureGroup("Files", "펫 창고", Array.AsReadOnly(new[] {
            new FeatureEntry("StorageOpen", "창고 열기 · 파일/폴더 추가", FeatureAvailability.Available,
                () => ((App)System.Windows.Application.Current).Storage.Show()) })),

        new FeatureGroup("Chat", "채팅", Array.AsReadOnly(new[] { new FeatureEntry("Chat", "채팅 열기 · 모형", chatOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, chatOpen) })),

        new FeatureGroup("Automation", "자동화", Array.AsReadOnly(new[] {
            new FeatureEntry("News", "데일리 신문", newsOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, newsOpen),
            new FeatureEntry("Weather", "날씨 안내", weatherOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, weatherOpen)
        })),

        new FeatureGroup("Tools", "도구", Array.AsReadOnly(new[] {
            new FeatureEntry("PdfToWord", "문서 변환기", FeatureAvailability.Available, DesktopAgent.Features.DocumentConversion.DocumentConversionWindow.Open),
            new FeatureEntry("UnifiedSearch", "통합 검색", FeatureAvailability.Available, UnifiedSearchWindow.Open),
            new FeatureEntry("ClipboardShelf", "클립보드 서랍", FeatureAvailability.Available, ClipboardShelfWindow.Open),
            new FeatureEntry("Timer", "포모도로 & 타이머", FeatureAvailability.Available, () => OpenTimer?.Invoke()),
            new FeatureEntry("Resources", "리소스 모니터링",
                resourcesOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, resourcesOpen) }))
    });

}
