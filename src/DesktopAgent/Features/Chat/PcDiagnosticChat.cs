using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using DesktopAgent.Features.PcDiagnostics;

namespace DesktopAgent.Features.Chat;

internal enum DiagnosticFilter { All, Application, Disk, Shutdown }

internal static class DiagnosticChatRequest
{
    internal static DiagnosticFilter? Parse(string input)
    {
        string text = Regex.Replace(input, @"\s+", "").ToLowerInvariant().TrimEnd('?', '!', '.', '。');
        bool eventLog = text.Contains("이벤트로그") || text.Contains("윈도우로그") || text.Contains("오류로그") || text.Contains("오류기록");
        bool disk = text.Contains("디스크") && (text.Contains("오류") || text.Contains("로그"));
        bool application = (text.Contains("프로그램") || text.Contains("앱")) && (text.Contains("오류") || text.Contains("종료"));
        bool shutdown = (text.Contains("시스템") || text.Contains("컴퓨터") || text.Contains("pc")) && text.Contains("종료");
        bool request = text.Contains("보여") || text.Contains("알려") || text.Contains("확인") || text.Contains("조회") || text.EndsWith("있어") || text.EndsWith("뭐야");
        if (!(eventLog || disk || application || shutdown) || !(request || text is "이벤트로그" or "오류로그" or "오류기록")) return null;
        return disk ? DiagnosticFilter.Disk : application ? DiagnosticFilter.Application : shutdown ? DiagnosticFilter.Shutdown : DiagnosticFilter.All;
    }

    internal static string Format(IReadOnlyList<Incident> incidents, DiagnosticFilter filter)
    {
        var filtered = incidents.Where(x => filter switch {
            DiagnosticFilter.Application => x.Log.Equals("Application", StringComparison.OrdinalIgnoreCase),
            DiagnosticFilter.Disk => x.Provider.Equals("disk", StringComparison.OrdinalIgnoreCase),
            DiagnosticFilter.Shutdown => x.Id == 6008 && x.Provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase),
            _ => true
        }).OrderByDescending(x => x.Time).ToList();
        string category = filter switch { DiagnosticFilter.Application => "프로그램 종료", DiagnosticFilter.Disk => "디스크 오류", DiagnosticFilter.Shutdown => "예기치 않은 시스템 종료", _ => "주요 오류" };
        if (filtered.Count == 0) return $"최근 7일에 확인된 {category} 기록이 없어요. 지원하는 주요 오류 기준이며, 모든 Windows 이벤트를 조회한 것은 아니에요.";
        var groups = filtered.GroupBy(x => x.Key).ToList();
        var text = new StringBuilder($"최근 7일간 {category} 기록 {filtered.Count}건을 찾았어요.\n");
        foreach (var group in groups.Take(5))
        {
            var first = group.First();
            string detail = first.Log.Equals("Application", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(first.Detail)
                ? $" · 대상: {Path.GetFileName(first.Detail.Replace('\\', '/'))}" : "";
            text.Append($"\n• {first.Title}{detail}\n  최근 {first.Time.ToLocalTime():yyyy-MM-dd HH:mm} · 관련 기록 {group.Count()}건\n");
        }
        if (groups.Count > 5) text.Append($"\n외 {groups.Count - 5}개 유형은 PC 문제 진단에서 확인하세요.\n");
        text.Append("\nWindows의 모든 이벤트가 아닌 지원하는 주요 오류만 보여줘요.");
        return text.ToString();
    }
}

internal sealed partial class ChatWindow
{
    internal Func<Task<List<Incident>>>? ReadDiagnostics { get; set; }
    internal Action? OpenDiagnostics { get; set; }

    private async Task ShowDiagnosticsAsync(DiagnosticFilter filter)
    {
        string reply;
        try
        {
            if (ReadDiagnostics is null) reply = "PC 문제 진단이 아직 준비되지 않았어요.";
            else reply = DiagnosticChatRequest.Format(await ReadDiagnostics(), filter);
        }
        catch (InvalidOperationException) { reply = "PC 문제 진단이 아직 준비되지 않았어요."; }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException)
        { reply = "Windows 로그를 읽지 못했어요. 로그 접근 권한과 이벤트 로그 서비스를 확인해 주세요."; }
        if (closed) return;
        AddBotMessage(reply, OpenDiagnostics is null ? null : panel => {
            var button = MakeButton("PC 문제 진단 열기", BotBubble);
            button.Click += (_, _) => OpenDiagnostics?.Invoke();
            panel.Children.Add(button);
        });
        status.Text = "PC에서 조회했어요. 외부로 전송하지 않았습니다.";
    }
}
