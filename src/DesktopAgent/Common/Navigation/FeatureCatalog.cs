using System;
using System.Linq;
using System.Collections.Generic;
using DesktopAgent.Features;
using DesktopAgent.Features.StickyNotes;
using DesktopAgent.Features.Campus;
using DesktopAgent.Features.ClipboardShelf;
using DesktopAgent.Features.Calendar;
using DesktopAgent.Features.Planner;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using DesktopAgent.Views;
using DesktopAgent.Services;
using DesktopAgent.Features.Documents;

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
    public static Action? OpenPcDiagnostics { get; set; }
    public static Action? OpenTimer { private get; set; }
    private static Action? calendarOpen;
    private static Action? recordingOpen;
    private static Action? chatOpen;
    private static SubtitleWindow? translation;
    public static Task StopTranslationAsync() => translation?.ShutdownAsync() ?? Task.CompletedTask;
    /// <summary>The open subtitle window, if any (설정 › 음성 자막 changes its model there).</summary>
    internal static SubtitleWindow? Subtitle => translation;
    private static void OpenTranslation()
    {
        if (translation is not null) { translation.Activate(); return; }
        var window = translation = new SubtitleWindow { Owner = Application.Current.MainWindow };
        window.Closed += (_, _) => { if (ReferenceEquals(translation, window)) translation = null; };
        // 7-7c: the band places itself at the bottom centre of the screen.
        window.Show();
    }
    public static void ConfigureChat(Action? open) { chatOpen = open; Groups = BuildGroups(); }
    public static void ConfigureRecording(Action? open) { recordingOpen = open; Groups = BuildGroups(); }

    public static IReadOnlyList<FeatureGroup> Groups { get; private set; } = BuildGroups();
    public static IReadOnlyList<FeatureGroup> MenuGroups => Groups.Select(g => new FeatureGroup(g.Id, g.Label,
        g.Entries.Where(f => MenuVisibility.IsVisible(f.Id)).ToArray())).Where(g => g.Entries.Count > 0).ToArray();

    public static void ConfigureCalendar(Action? open)
    {
        calendarOpen = open;
        Groups = BuildGroups();
    }

    // Menu order and names: docs/features/menu-redesign.md 4장 4단계. Ids never change (menu-visibility.json keys).
    private static IReadOnlyList<FeatureGroup> BuildGroups() => Array.AsReadOnly(new[]
    {
        new FeatureGroup("Chat", "채팅", Array.AsReadOnly(new[] { new FeatureEntry("Chat", "채팅", chatOpen is null ? FeatureAvailability.Planned : FeatureAvailability.Available, chatOpen) })),

        new FeatureGroup("Files", "펫 창고", Array.AsReadOnly(new[] {
            new FeatureEntry("StorageOpen", "펫 창고", FeatureAvailability.Available,
                () => ((App)System.Windows.Application.Current).Storage.Show()) })),

        new FeatureGroup("Schedule", "계획", Array.AsReadOnly(new[] {
            calendarOpen is null
                ? new FeatureEntry("Calendar", "캘린더")
                : new FeatureEntry("Calendar", "캘린더", FeatureAvailability.Available, calendarOpen),
            new FeatureEntry("Todos", "할 일", FeatureAvailability.Available, () => PlannerWindow.Open(PlannerTab.Todo)),
            new FeatureEntry("Gantt", "간트 차트", FeatureAvailability.Available, () => PlannerWindow.Open(PlannerTab.Timeline)),
            new FeatureEntry("CampusAnnouncement", "공지에서 일정 찾기", FeatureAvailability.Available, PlannerWindow.OpenNoticePanel) })),

        new FeatureGroup("Recording", "기록", Array.AsReadOnly(new[] {
            new FeatureEntry("RecordingSummary", "회의록 녹음·요약", recordingOpen == null ? FeatureAvailability.Planned : FeatureAvailability.Available, recordingOpen),
            new FeatureEntry("Translation", "음성 자막", FeatureAvailability.Available, OpenTranslation),
            new FeatureEntry("StickyNotes", "스티커 메모", FeatureAvailability.Available, StickyNoteWindow.OpenNew) })),

        new FeatureGroup("Tools", "도구", Array.AsReadOnly(new[] {
            new FeatureEntry("Timer", "포모도로·타이머", FeatureAvailability.Available, () => OpenTimer?.Invoke()),
            new FeatureEntry("PcDiagnostics", "PC 문제 진단", FeatureAvailability.Available, () => OpenPcDiagnostics?.Invoke()),
            new FeatureEntry("PdfToWord", "문서 변환기", FeatureAvailability.Available,
                DesktopAgent.Features.DocumentConversion.DocumentConversionWindow.Open),
            new FeatureEntry("AiDocumentManagement", "AI 문서 관리", FeatureAvailability.Available, AiDocumentWindow.Open) }))
            // Removed entries: '통합 검색' (7-4c) and '클립보드 서랍' (7-8; the 글 tab opens only inside 펫 창고).
            // Stored hidden ids 'UnifiedSearch' / 'ClipboardShelf' are skipped on load by MenuVisibility (unknown ids
            // are ignored and dropped at the next save), so old settings still load.
    });

}
