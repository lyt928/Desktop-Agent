using System.IO;
using System.Windows.Threading;
using DesktopAgent.Features.PcDiagnostics;
using Xunit;

namespace DesktopAgent.Tests;

public sealed class PcDiagnosticsTests
{
    [Fact]
    public void Ai_payload_excludes_paths_and_original_event_details()
    {
        var incident = new Incident("key", "title", "Application", "Application Error", 1000, DateTime.UtcNow, @"C:\Users\private-user\demo.exe");
        string payload = PcDiagnosticAi.Payload(incident, 2);
        Assert.Contains("demo.exe", payload);
        Assert.DoesNotContain("private-user", payload);
        Assert.DoesNotContain("C:\\", payload);
        Assert.DoesNotContain("title", payload);
    }

    [Fact]
    public void Ai_payload_discards_non_executable_event_detail()
    {
        var incident = new Incident("key", "title", "System", "disk", 7, DateTime.UtcNow, "private event content");
        using var json = System.Text.Json.JsonDocument.Parse(PcDiagnosticAi.Payload(incident, 1));
        Assert.Equal("", json.RootElement.GetProperty("target").GetString());
        Assert.DoesNotContain("private event content", json.RootElement.ToString());
    }

    [Theory]
    [InlineData("Application", "Application Error", 1000, true)]
    [InlineData("System", "disk", 7, true)]
    [InlineData("System", "disk", 11, true)]
    [InlineData("System", "disk", 51, true)]
    [InlineData("System", "disk", 153, true)]
    [InlineData("System", "EventLog", 6008, true)]
    [InlineData("System", "other", 7, false)]
    [InlineData("Application", "disk", 7, false)]
    [InlineData("System", "disk", 1000, false)]
    public void Only_supported_log_provider_and_event_combinations_are_classified(string log, string provider, int id, bool expected)
    {
        Assert.Equal(expected, PcDiagnostics.Classify(log, provider, id, DateTime.UtcNow, "sample") is not null);
    }

    [Fact]
    public void FailFast_and_application_crash_share_a_key_without_retaining_stack_trace()
    {
        var time = DateTime.UtcNow;
        var runtime = PcDiagnostics.Classify("Application", ".NET Runtime", 1025, time,
            "Application: demo.exe\nDescription: System.Environment.FailFast\nStack: private details");
        var application = PcDiagnostics.Classify("Application", "Application Error", 1000, time, "demo.exe");
        Assert.NotNull(runtime); Assert.Equal(application!.Key, runtime!.Key);
        Assert.Equal("demo.exe", runtime.Detail);
        Assert.Null(PcDiagnostics.Classify("Application", ".NET Runtime", 1025, time, "Application: demo.exe\nOther runtime event"));
        Assert.Null(PcDiagnostics.Classify("Application", ".NET Runtime", 1025, time, "System.Environment.FailFast without app name"));
    }

    [Fact]
    public void Related_runtime_and_application_events_only_alert_once()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try {
            int alerts = 0; var now = DateTime.UtcNow;
            using var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { alerts++; return true; }, Path.Combine(dir, "settings.json"));
            service.Handle(PcDiagnostics.Classify("Application", ".NET Runtime", 1025, now, "Application: demo.exe\nSystem.Environment.FailFast")!);
            service.Handle(PcDiagnostics.Classify("Application", "Application Error", 1000, now.AddSeconds(1), "demo.exe")!);
            Assert.Equal(1, alerts);
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_new_notification_supersedes_an_older_queued_occurrence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try {
            bool available = false; int shown = 0;
            using var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { if (!available) return false; shown++; return true; }, Path.Combine(dir, "settings.json"));
            var item = PcDiagnostics.Classify("System", "disk", 7, DateTime.UtcNow.AddHours(-25), "test")!;
            service.Handle(item); available = true; service.Handle(item with { Time = item.Time.AddHours(25) });
            service.RetryPending(); Assert.Equal(1, shown);
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Unavailable_notification_is_retried_once_and_persisted_across_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json"); int shown = 0;
            var item = PcDiagnostics.Classify("Application", "Application Error", 1000, DateTime.UtcNow, "test.exe")!;
            using (var first = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => false, path)) { first.Handle(item); first.Handle(item with { Time = item.Time.AddSeconds(1) }); }
            using (var second = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { shown++; return true; }, path)) {
                second.RetryPending(); second.RetryPending();
                Assert.Equal(1, shown);
            }
            using (var third = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { shown++; return true; }, path)) { third.RetryPending(); Assert.Equal(1, shown); }
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Turning_off_alerts_clears_waiting_notifications()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json"); int shown = 0;
            using (var first = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => false, path)) {
                first.Handle(PcDiagnostics.Classify("System", "disk", 7, DateTime.UtcNow, "test")!);
                first.SetOptions(true, false);
            }
            using (var second = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { shown++; return true; }, path)) { second.SetOptions(true, true); second.RetryPending(); Assert.Equal(0, shown); }
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Corrupt_settings_are_preserved_and_detection_does_not_start()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{invalid"); bool subscribed = false;
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => true, path, _ => subscribed = true)) {
                service.Start();
                Assert.False(service.Detection);
                Assert.False(subscribed);
                Assert.Contains("읽지 못", service.Status);
                service.SetOptions(true, true);
                Assert.False(service.Detection);
            }
            Assert.Equal("{invalid", File.ReadAllText(path));
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Subscription_failure_is_reported_as_unavailable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json");
            var lastRun = DateTime.UtcNow.AddHours(-2);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new DiagnosticState { LastRunUtc = lastRun }));
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => true, path, _ => throw new UnauthorizedAccessException())) {
                service.Start();
                Assert.Contains("접근할 수 없어", service.Status);
            }
            var saved = System.Text.Json.JsonSerializer.Deserialize<DiagnosticState>(File.ReadAllText(path));
            Assert.Equal(lastRun, saved!.LastRunUtc);
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Save_failure_is_reported_to_user()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var blocked = Path.Combine(dir, "not-a-directory"); File.WriteAllText(blocked, "test");
            using var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => true, Path.Combine(blocked, "settings.json"));
            service.SetOptions(true, false);
            Assert.Contains("저장하지 못", service.Status);
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Startup_recovers_missed_shutdown_and_live_callback_handles_new_and_repeated_events()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json");
            var lastRun = DateTime.UtcNow.AddHours(-2);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new DiagnosticState { LastRunUtc = lastRun }));
            var shutdown = PcDiagnostics.Classify("System", "EventLog", 6008, lastRun.AddMinutes(20), "")!;
            var live = PcDiagnostics.Classify("Application", "Application Error", 1000, DateTime.UtcNow, "test.exe")!;
            var messages = new List<string>(); Action<Incident>? deliver = null; DateTime? requestedSince = null;
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, text => { messages.Add(text); return true; }, path,
                callback => deliver = callback, since => { requestedSince = since; return new() { shutdown }; })) {
                service.Start();
                Assert.Equal(lastRun, requestedSince);
                Assert.Single(messages);
                Assert.NotNull(deliver);
                deliver!(live); deliver(live);
                Assert.Equal(2, messages.Count);
                service.SetOptions(false, true);
                deliver(live with { Time = live.Time.AddDays(2) });
                Assert.Equal(2, messages.Count);
            }
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, text => { messages.Add(text); return true; }, path,
                callback => deliver = callback, _ => new() { shutdown })) {
                Assert.False(service.Detection);
                service.Start();
                Assert.Equal(2, messages.Count);
            }
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Repeated_events_are_suppressed_until_24_hours_after_the_last_occurrence_and_survive_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json");
            int alerts = 0;
            var start = DateTime.UtcNow.AddHours(-50);
            Incident Item(DateTime time) => new("app|1000|test", "종료", "Application", "Application Error", 1000, time, "test");
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { alerts++; return true; }, path)) {
                service.Handle(Item(start));
                service.Handle(Item(start.AddHours(12)));
                service.Handle(Item(start.AddHours(12)));
                Assert.Equal(1, alerts);
            }
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { alerts++; return true; }, path)) {
                service.Handle(Item(start.AddHours(35)));
                Assert.Equal(1, alerts);
                service.Handle(Item(start.AddHours(59)));
                Assert.Equal(2, alerts);
            }
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Alert_setting_is_persisted_and_suppresses_notifications()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pcdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var path = Path.Combine(dir, "settings.json"); int alerts = 0;
            using (var service = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { alerts++; return true; }, path)) {
                service.SetOptions(true, false);
                service.Handle(new("test", "오류", "System", "disk", 7, DateTime.UtcNow, ""));
            }
            using var reopened = new PcDiagnostics(Dispatcher.CurrentDispatcher, _ => { alerts++; return true; }, path);
            Assert.False(reopened.Alerts);
            Assert.Equal(0, alerts);
        } finally { Directory.Delete(dir, true); }
    }
}
