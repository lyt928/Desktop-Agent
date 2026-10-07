using System;
using System.Collections.Generic;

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

public sealed record FeatureGroup(string Id, string Label, IReadOnlyList<FeatureEntry> Entries);

// Register feature entry points here when their implementation is ready.
// Displaying a category must never start collection or execute a task.
public static class FeatureCatalog
{
    public static IReadOnlyList<FeatureGroup> Groups { get; } = Array.AsReadOnly(new[]
    {
        new FeatureGroup("Recording", "녹음·같이보기", Array.AsReadOnly(new[] {
            new FeatureEntry("RecordingSummary", "회의록 녹음·요약"),
            new FeatureEntry("WatchTogether", "같이보기"),
            new FeatureEntry("Translation", "실시간 음성 번역") })),
        new FeatureGroup("Schedule", "일정·메모", Array.AsReadOnly(new[] {
            new FeatureEntry("Calendar", "캘린더"), new FeatureEntry("Todos", "Todo list"),
            new FeatureEntry("StickyNotes", "스티커 메모"),
            new FeatureEntry("ScheduleAutomation", "일정 등록 자동화") })),
        new FeatureGroup("Files", "펫 창고", Array.AsReadOnly(new[] {
            new FeatureEntry("StorageOpen", "창고 열기 · 파일/폴더 추가", FeatureAvailability.Available,
                () => ((App)System.Windows.Application.Current).Storage.Show()) })),
        new FeatureGroup("Chat", "채팅", Array.AsReadOnly(new[] { new FeatureEntry("Chat", "채팅 열기") })),
        new FeatureGroup("Automation", "자동화", Array.AsReadOnly(new[] {
            new FeatureEntry("News", "데일리 관심사·뉴스"), new FeatureEntry("Weather", "날씨 안내") })),
        new FeatureGroup("Tools", "도구", Array.AsReadOnly(new[] {
            new FeatureEntry("Timer", "타이머"), new FeatureEntry("Resources", "리소스 모니터링") }))
    });

    public static FeatureEntry CharacterInteraction { get; } = new("CharacterInteraction", "캐릭터 상호작용 추가");
}
