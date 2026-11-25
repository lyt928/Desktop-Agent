using System;
using System.Collections.Generic;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.PcDiagnostics;
using Xunit;

namespace DesktopAgent.Tests;

public sealed class PcDiagnosticChatTests
{
    [Theory]
    [InlineData("이벤트 로그 보여줘", "All")]
    [InlineData("최근 디스크 오류 보여줘", "Disk")]
    [InlineData("프로그램 오류 확인해줘", "Application")]
    [InlineData("컴퓨터 비정상 종료 기록 알려줘", "Shutdown")]
    public void Recognizes_diagnostic_requests(string text, string expected) =>
        Assert.Equal(expected, DiagnosticChatRequest.Parse(text)?.ToString());

    [Theory]
    [InlineData("내일 회의 일정 알려줘")]
    [InlineData("이벤트 로그 분석 방법을 설명해줘")]
    public void Does_not_consume_other_requests(string text) => Assert.Null(DiagnosticChatRequest.Parse(text));

    [Fact]
    public void Filters_groups_and_caps_recent_results()
    {
        var now = DateTime.UtcNow;
        var events = new List<Incident> {
            new("a", "프로그램 종료", "Application", "Application Error", 1000, now, @"C:\Users\private\demo.exe"),
            new("a", "프로그램 종료", "Application", "Application Error", 1000, now.AddHours(-1), "demo.exe"),
            new("b", "디스크 오류", "System", "disk", 7, now.AddHours(-2), "private device path") };
        string result = DiagnosticChatRequest.Format(events, DiagnosticFilter.Application);
        Assert.Contains("관련 기록 2건", result);
        Assert.Contains("demo.exe", result);
        Assert.DoesNotContain("private", result);
        Assert.DoesNotContain("디스크 오류", result);
        Assert.Contains("기록이 없어요", DiagnosticChatRequest.Format(events, DiagnosticFilter.Shutdown));
    }
}
