using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DesktopAgent.Features.PcDiagnostics;

internal record Incident(string Key, string Title, string Log, string Provider, int Id, DateTime Time, string Detail);
internal sealed record PendingAlert(string Message, DateTime Time);
internal sealed class DiagnosticState
{
    public bool Detection { get; set; } = true;
    public bool Alerts { get; set; } = true;
    public DateTime? LastRunUtc { get; set; }
    public Dictionary<string, DateTime> LastOccurrences { get; set; } = new();
    public Dictionary<string, PendingAlert> PendingAlerts { get; set; } = new();
}

internal sealed class PcDiagnostics : IDisposable
{
    private readonly string path;
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer saveTimer;
    private readonly DispatcherTimer retryTimer;
    private readonly Func<string, bool> notify;
    private readonly List<EventLogWatcher> watchers = new();
    private DiagnosticState state = new();
    private bool settingsReadFailed;
    private bool running;
    private readonly Action<Action<Incident>>? testSubscribe;
    private readonly Func<DateTime, List<Incident>>? testReadShutdown;
    private Action<Incident>? testCallback;
    private PcDiagnosticsWindow? window;
    public string Status { get; private set; } = "";
    public bool Detection => state.Detection;
    public bool Alerts => state.Alerts;
    public PcDiagnostics(Dispatcher dispatcher, Func<string, bool> notify, string? settingsPath = null, Action<Action<Incident>>? testSubscribe = null, Func<DateTime, List<Incident>>? testReadShutdown = null) { this.testSubscribe = testSubscribe; this.testReadShutdown = testReadShutdown; this.path = settingsPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "pc-diagnostics.json"); this.dispatcher = dispatcher; this.notify = notify; saveTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) }; saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); }; retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) }; retryTimer.Tick += (_, _) => RetryPending(); Load(); }
    private void Load() { try { if (File.Exists(path)) state = JsonSerializer.Deserialize<DiagnosticState>(File.ReadAllText(path)) ?? new(); state.LastOccurrences ??= new(); state.PendingAlerts ??= new(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { settingsReadFailed = true; Status = "설정을 읽지 못해 감지를 중지했습니다. 설정 파일을 확인해 주세요."; state.Detection = false; } }
    private void Save() { if (settingsReadFailed) return; try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(state)); File.Move(tmp, path, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = "설정을 저장하지 못했습니다."; } }
    private const string SystemQuery = "*[System[(Provider[@Name='EventLog'] and EventID=6008) or (Provider[@Name='disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=153))]]";
    private const string AppQuery = "*[System[(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='.NET Runtime'] and EventID=1025)]]";
    private static Incident? Convert(EventRecord r)
    {
        if (r.TimeCreated is not DateTime time) return null;
        string detail = r.Properties.Count > 0 ? r.Properties[0].Value?.ToString() ?? "" : "";
        return Classify(r.LogName ?? "", r.ProviderName ?? "", r.Id, time, detail);
    }
    internal static Incident? Classify(string log, string provider, int id, DateTime time, string detail)
    {
        string title;
        if (log.Equals("Application", StringComparison.OrdinalIgnoreCase) && provider.Equals("Application Error", StringComparison.OrdinalIgnoreCase) && id == 1000)
            title = "프로그램이 예기치 않게 종료됐어요";
        else if (log.Equals("Application", StringComparison.OrdinalIgnoreCase) && provider.Equals(".NET Runtime", StringComparison.OrdinalIgnoreCase) && id == 1025) {
            if (!detail.Contains("System.Environment.FailFast", StringComparison.Ordinal)) return null;
            var match = Regex.Match(detail, @"^Application:\s*(?<app>[^\r\n]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return null;
            detail = Path.GetFileName(match.Groups["app"].Value.Trim());
            if (!detail.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            title = "프로그램이 예기치 않게 종료됐어요";
        }
        else if (log.Equals("System", StringComparison.OrdinalIgnoreCase) && provider.Equals("disk", StringComparison.OrdinalIgnoreCase) && id is 7 or 11 or 51 or 153)
            title = "디스크 관련 오류가 기록됐어요";
        else if (log.Equals("System", StringComparison.OrdinalIgnoreCase) && provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase) && id == 6008) {
            title = "이전 시스템 종료가 정상적이지 않았어요";
            detail = "";
        } else return null;
        string key = log.Equals("Application", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(detail)
            ? $"application|crash|{detail}" : $"{log}|{provider}|{id}|{detail}";
        return new Incident(key.ToLowerInvariant(), title, log, provider, id, time.ToUniversalTime(), detail);
    }
    private static List<Incident> Read(string log, string query, DateTime since)
    {
        var list = new List<Incident>();
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
        for (int i = 0; i < 5000; i++) { using var record = reader.ReadEvent(); if (record is null) break; if (record.TimeCreated?.ToUniversalTime() < since) break; var item = Convert(record); if (item is not null && item.Time >= since) list.Add(item); }
        return list;
    }
    public void Start()
    {
        Stop(); if (!Detection) { if (!settingsReadFailed) Status = "오류 감지가 꺼져 있습니다."; return; }
        try {
            if (testSubscribe is not null) { testCallback = item => { if (testCallback is not null && Detection) Handle(item); }; testSubscribe(testCallback); }
            else foreach (var pair in new[] { ("System", SystemQuery), ("Application", AppQuery) }) {
                var watcher = new EventLogWatcher(new EventLogQuery(pair.Item1, PathType.LogName, pair.Item2));
                watcher.EventRecordWritten += (_, e) => { if (e.EventException is not null) { dispatcher.BeginInvoke(() => { Stop(); Status = "이벤트 감지에 실패했습니다. 설정을 확인해 주세요."; }); return; } using var record = e.EventRecord; if (record is null) return; var item = Convert(record); if (item is not null) dispatcher.BeginInvoke(() => Handle(item)); };
                watchers.Add(watcher); watcher.Enabled = true;
            }
            Status = "주요 오류를 감지하고 있습니다.";
            // Only report missed unexpected shutdowns, and only after a previous run.
            if (state.LastRunUtc is DateTime last) foreach (var item in (testReadShutdown?.Invoke(last > DateTime.UtcNow.AddDays(-7) ? last : DateTime.UtcNow.AddDays(-7)) ?? Read("System", SystemQuery, last > DateTime.UtcNow.AddDays(-7) ? last : DateTime.UtcNow.AddDays(-7))).Where(x => x.Id == 6008).OrderBy(x => x.Time)) Handle(item);
            running = true; if (Alerts && state.PendingAlerts.Count > 0) retryTimer.Start(); state.LastRunUtc = DateTime.UtcNow; Save();
        } catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException) { Stop(); Status = "Windows 로그에 접근할 수 없어 감지하지 못했습니다."; }
    }
    internal void Handle(Incident item)
    {
        if (!Detection) return;
        state.LastOccurrences.TryGetValue(item.Key, out var last);
        if (item.Time <= last) return;
        bool newEpisode = last == default || item.Time - last >= TimeSpan.FromHours(24);
        state.LastOccurrences[item.Key] = item.Time;
        foreach (var key in state.LastOccurrences.Where(x => x.Value < DateTime.UtcNow.AddDays(-7)).Select(x => x.Key).ToArray()) state.LastOccurrences.Remove(key);
        if (newEpisode && Alerts) {
            string message = item.Title + " · 눌러서 확인";
            if (!notify(message)) {
                state.PendingAlerts[item.Key] = new PendingAlert(message, item.Time);
                if (state.PendingAlerts.Count > 100) state.PendingAlerts.Remove(state.PendingAlerts.MinBy(x => x.Value.Time).Key);
                retryTimer.Start();
            } else {
                state.PendingAlerts.Remove(item.Key);
                if (state.PendingAlerts.Count == 0) retryTimer.Stop();
            }
        }
        if (!saveTimer.IsEnabled) saveTimer.Start();
    }
    internal void RetryPending()
    {
        if (!Detection || !Alerts) { retryTimer.Stop(); return; }
        foreach (var key in state.PendingAlerts.Where(x => x.Value.Time < DateTime.UtcNow.AddDays(-7)).Select(x => x.Key).ToArray()) state.PendingAlerts.Remove(key);
        if (state.PendingAlerts.Count > 0) {
            var next = state.PendingAlerts.MinBy(x => x.Value.Time);
            if (notify(next.Value.Message)) state.PendingAlerts.Remove(next.Key);
        }
        if (state.PendingAlerts.Count == 0) retryTimer.Stop();
        if (!saveTimer.IsEnabled) saveTimer.Start();
    }
    public void SetOptions(bool detection, bool alerts) { if (settingsReadFailed) { Status = "설정을 읽지 못해 변경할 수 없습니다. 설정 파일을 확인해 주세요."; return; } bool changed = detection != state.Detection; state.Detection = detection; state.Alerts = alerts; if (!alerts) { state.PendingAlerts.Clear(); retryTimer.Stop(); } if (changed) { if (detection) { state.LastRunUtc = DateTime.UtcNow; Start(); } else { Stop(); Status = "오류 감지가 꺼져 있습니다."; } } Save(); }
    private void Stop() { retryTimer.Stop(); running = false; testCallback = null; foreach (var watcher in watchers) { watcher.Enabled = false; watcher.Dispose(); } watchers.Clear(); }
    public void Open() { if (window is null) { window = new PcDiagnosticsWindow(this); window.Closed += (_, _) => window = null; } window.Show(); window.Activate(); window.Refresh(); }
    public Task<List<Incident>> Recent() => Task.Run(() => Read("System", SystemQuery, DateTime.UtcNow.AddDays(-7)).Concat(Read("Application", AppQuery, DateTime.UtcNow.AddDays(-7))).OrderByDescending(x => x.Time).ToList());
    public void Dispose() { retryTimer.Stop(); saveTimer.Stop(); bool wasRunning = running; Stop(); if (wasRunning) state.LastRunUtc = DateTime.UtcNow; Save(); window?.Close(); }
}

internal sealed class PcDiagnosticsWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly PcDiagnostics service; private readonly StackPanel list = new(); private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) }; private readonly CheckBox detection = new() { Content = "주요 오류 감지", Margin = new Thickness(0, 8, 18, 8) }; private readonly CheckBox alerts = new() { Content = "캐릭터 알림", Margin = new Thickness(0, 8, 0, 8) };
    private readonly CancellationTokenSource closing = new();
    public PcDiagnosticsWindow(PcDiagnostics service)
    {
        this.service = service; Closed += (_, _) => { closing.Cancel(); closing.Dispose(); }; Title = "PC 문제 진단"; Width = 720; Height = 600; MinWidth = 480; MinHeight = 400; Background = Appearance.ThemeControls.Surface; Foreground = Appearance.ThemeControls.Foreground;
        var root = new DockPanel { Margin = new Thickness(22) }; Content = root;
        var header = new StackPanel(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "PC 문제 진단", FontSize = 24, FontWeight = FontWeights.Bold });
        header.Children.Add(new TextBlock { Text = "최근 7일 · 프로그램 종료, 디스크 오류, 예기치 않은 종료", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var options = new WrapPanel(); header.Children.Add(options); detection.IsChecked = service.Detection; alerts.IsChecked = service.Alerts; options.Children.Add(detection); options.Children.Add(alerts);
        detection.Click += (_, _) => { service.SetOptions(detection.IsChecked == true, alerts.IsChecked == true); detection.IsChecked = service.Detection; alerts.IsChecked = service.Alerts; Refresh(); }; alerts.Click += (_, _) => { service.SetOptions(detection.IsChecked == true, alerts.IsChecked == true); detection.IsChecked = service.Detection; alerts.IsChecked = service.Alerts; Refresh(); };
        var buttons = new WrapPanel(); header.Children.Add(buttons); var refresh = new Button { Content = "새로 확인", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) }; buttons.Children.Add(refresh); refresh.Click += (_, _) => Refresh();
        var viewer = new Button { Content = "Windows 이벤트 뷰어 열기", Padding = new Thickness(12, 6, 12, 6) }; buttons.Children.Add(viewer); viewer.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("eventvwr.msc") { UseShellExecute = true }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { status.Text = "이벤트 뷰어를 열지 못했습니다."; } };
        var keySetup = new Button { Content = "OpenAI API 키 설정", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) }; buttons.Children.Add(keySetup);
        keySetup.Click += (_, _) => { try { PcDiagnosticAi.ConfigureKey(); } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { status.Text = "API 키 설정 창을 열지 못했습니다. AI 중계 프로그램을 확인해 주세요."; } };
        header.Children.Add(status); root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
    }
    public async void Refresh()
    {
        status.Text = "최근 기록 확인 중…"; list.Children.Clear();
        try { var items = await service.Recent(); status.Text = service.Status + "  이벤트 뷰어에서 로그 종류·출처·ID·시간으로 찾을 수 있습니다.";
            foreach (var group in items.GroupBy(x => x.Key)) { var first = group.First(); var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 12) }; panel.Children.Add(new TextBlock { Text = first.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }); panel.Children.Add(new TextBlock { Text = $"최근 {first.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss} · 관련 기록 {group.Count()}건\n로그: {first.Log} · 출처: {first.Provider} · ID: {first.Id}" + (string.IsNullOrWhiteSpace(first.Detail) ? "" : $"\n대상: {first.Detail}"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }); var analyze = new Button { Content = "AI로 원인·해결 방법 알아보기", Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
                var result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
                int count = group.Count(); analyze.Click += async (_, _) => await Analyze(first, count, analyze, result);
                panel.Children.Add(analyze); panel.Children.Add(result); list.Children.Add(panel); }
            if (items.Count == 0) list.Children.Add(new TextBlock { Text = "최근 7일에 해당하는 주요 오류가 없습니다." });
        } catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException) { status.Text = "Windows 로그를 읽지 못했습니다. 접근 권한과 이벤트 로그 서비스를 확인해 주세요."; }
    }
    private async Task Analyze(Incident item, int count, Button button, TextBlock result)
    {
        string payload = PcDiagnosticAi.Payload(item, count);
        using var data = JsonDocument.Parse(payload);
        var target = data.RootElement.GetProperty("target").GetString();
        string shown = $"로그: {item.Log}\n출처: {item.Provider}\n이벤트 ID: {item.Id}\n대상: {(string.IsNullOrEmpty(target) ? "없음" : target)}\n최근 7일 관련 기록: {count}건";
        var consent = Appearance.ProductDialog.Show(this, "선택한 오류 정보를 OpenAI에 보내 분석할까요?\n\n" + shown +
            "\n\n전송 대상: OpenAI · gpt-4.1-mini. API 사용 요금이 발생할 수 있습니다. 원본 로그와 파일 경로는 보내지 않습니다. 결과는 참고용이며 자동으로 수정하지 않습니다.",
            "AI 오류 분석", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
        if (consent != MessageBoxResult.Yes) return;
        button.IsEnabled = false; result.Text = "AI가 오류 정보를 분석하고 있어요…";
        try { var answer = await PcDiagnosticAi.AnalyzeAsync(payload, closing.Token); if (!closing.IsCancellationRequested) result.Text = "AI 참고 답변 · 원인은 확정된 것이 아닙니다\n\n" + answer; }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { if (!closing.IsCancellationRequested) result.Text = "AI 분석을 완료하지 못했어요. API 키와 연결 상태를 확인해 주세요. 요청이 전송됐다면 요금이 발생할 수 있습니다."; }
        finally { if (!closing.IsCancellationRequested) button.IsEnabled = true; }
    }

}
