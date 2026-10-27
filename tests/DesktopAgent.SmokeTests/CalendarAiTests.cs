using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopAgent.Common.Events;
using DesktopAgent.Features.Chat;
using DesktopAgent.Features.ScheduleAutomation;

internal static class CalendarAiTests
{
    private const string FakeKey = "sk-synthetic-calendar-fixture-not-a-real-key";
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 10, 0, 0, TimeSpan.FromHours(9));
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static int checks;
    private static CalendarAiPlan Create => new("create", "합성 팀 회의", "2026-10-23", "15:00", "16:00", false, "합성 회의실", null, null, null, false, "일정 내용을 확인해 주세요.");
    private static CalendarAiPlan Change => new("update", null, null, "17:00", null, null, null, "팀 회의", "2026-10-23", null, false, "시작 시각을 오후 5시로 바꿉니다.");
    private static CalendarAiPlan Delete => new("delete", null, null, null, null, null, null, "팀 회의", "2026-10-23", null, false, "삭제 대상을 확인해 주세요.");

    internal static int RunStandalone()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int result = 1;
        app.Startup += async (_, _) =>
        {
            string root = Path.Combine(Path.GetTempPath(), "DesktopAgent-CalendarAi-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                DesktopAgent.Appearance.AppTheme.MotionOverride = true;
                await DesktopAgent.Appearance.AppTheme.LoadAsync(Path.Combine(root, "theme.json"));
                ChatWindow? menuChat = null;
                DesktopAgent.Common.Navigation.FeatureCatalog.ConfigureChat(() =>
                {
                    if (menuChat is null)
                    {
                        menuChat = new ChatWindow(() => ChatSession.CreateAsync(Path.Combine(root, "menu-chat")));
                        menuChat.Closed += (_, _) => menuChat = null;
                        menuChat.Show();
                    }
                    else { menuChat.Show(); menuChat.Activate(); }
                });
                await TransportAsync(root);
                await CommandsAsync(root);
                await UiAsync(root);
                // Existing local chat and task AI regressions run without App startup or real API use.
                await ChatTests.RunAsync();
                await ChatAiTests.RunAsync();
                Console.WriteLine($"Calendar AI: {checks} PASS; existing chat suites completed; real API calls 0.");
                result = 0;
            }
            catch (Exception e) { Console.Error.WriteLine("Calendar AI checks failed: " + e); }
            finally
            {
                foreach (var window in app.Windows.OfType<Window>().ToArray()) window.Close();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                string full = Path.GetFullPath(root);
                string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
                if (Path.GetDirectoryName(full) == temp && Path.GetFileName(full).StartsWith("DesktopAgent-CalendarAi-", StringComparison.Ordinal) &&
                    (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0 &&
                    !Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories).Any(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
                    Directory.Delete(full, recursive: true);
                app.Shutdown(result);
            }
        };
        app.Run(); return result;
    }

    private static async Task TransportAsync(string root)
    {
        string? backendKey = FakeKey;
        var requests = new List<string>();
        using var http = new HttpClient(new Handler(async (request, stop) =>
        {
            Check(request.RequestUri!.AbsoluteUri == "https://api.openai.com/v1/responses", "provider endpoint pinned");
            Check(request.Headers.Authorization?.Parameter == FakeKey, "key used only in authorization");
            string body = await request.Content!.ReadAsStringAsync(stop); requests.Add(body);
            return Reply(Create);
        }));
        using var client = new CalendarAiClient(() => backendKey, http);
        Check((await client.InterpretAsync("내일 오후 3시 합성 팀 회의 등록", Now)).Action == "create", "strict plan parsed");
        using (var json = JsonDocument.Parse(requests.Single()))
        {
            var body = json.RootElement;
            Check(body.GetProperty("input").GetString() == "내일 오후 3시 합성 팀 회의 등록", "only selected current text is user input");
            Check(body.GetProperty("instructions").GetString()!.Contains("2026-10-22", StringComparison.Ordinal), "injected relative date reference");
            Check(!body.GetProperty("store").GetBoolean() && body.GetProperty("tools").GetArrayLength() == 0, "provider storage disabled and no execution tools");
            Check(body.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean(), "strict schema requested");
            Check(!requests[0].Contains(FakeKey, StringComparison.Ordinal), "key absent from request body");
        }
        int before = requests.Count;
        await RejectAsync(() => client.InterpretAsync(FakeKey, Now));
        Check(requests.Count == before, "credential-looking chat not transmitted");
        backendKey = null;
        await RejectAsync(() => client.InterpretAsync("합성 일정", Now));
        Check(requests.Count == before, "missing backend key makes no request");
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests })
        {
            int calls = 0;
            using var failedHttp = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(status)); }));
            using var failedClient = new CalendarAiClient(() => FakeKey, failedHttp);
            await RejectAsync(() => failedClient.InterpretAsync("합성 일정", Now));
            Check(calls == 1, "provider error has no automatic retry");
        }
        Check(!(Create with { Date = "2026-02-30" }).Valid(), "impossible date rejected");
        Check(!(Delete with { TargetTitle = null, TargetDate = null }).Valid(), "unfiltered deletion rejected");
        Check(!(Delete with { Title = "교체 제목" }).Valid(), "delete cannot contain replacement fields");
        Check(!(Change with { Action = "shell" }).Valid(), "unsupported operation rejected");
        string text = JsonSerializer.Serialize(Create, JsonOptions);
        foreach (string invalid in new[] { text[..^1] + ",\"sql\":\"DROP TABLE work_items\"}", text[..^1] + ",\"action\":\"delete\"}" })
        {
            bool rejected = false;
            try { CalendarAiClient.ParseResponse(ResponseBytes(invalid)); }
            catch (Exception e) when (e is JsonException or CalendarAiException) { rejected = true; }
            Check(rejected, "extra or duplicate model fields rejected");
        }
    }

    private static async Task CommandsAsync(string root)
    {
        var provider = new LocalProvider(Path.Combine(root, "commands.db"));
        var service = new CalendarAiCommandService(provider);
        var draft = (await service.PrepareAsync(Create, Now)).Action!;
        Check((await provider.ListAsync()).Count == 0, "create waits for confirmation");
        Check((await service.ApplyAsync(draft)).Success, "confirmed create persists");
        Check((await service.ApplyAsync(draft)).Success && (await provider.ListAsync()).Count == 1, "create double click idempotent");
        WorkItem original = (await provider.ListAsync()).Single();
        await provider.UpdateAsync(original with { Body = "보존할 합성 본문", RemindAt = original.StartAt!.Value.AddMinutes(-15) });
        var patch = (await service.PrepareAsync(Change, Now)).Action!;
        Check((await provider.GetAsync(original.Id))!.StartAt == original.StartAt, "update waits for confirmation");
        Check((await service.ApplyAsync(patch)).Success, "confirmed update persists");
        WorkItem changed = (await provider.GetAsync(original.Id))!;
        Check(changed.StartAt!.Value.ToOffset(TimeSpan.FromHours(9)).Hour == 17 && changed.EndAt - changed.StartAt == TimeSpan.FromHours(1), "time patch preserves duration");
        Check(changed.Body == "보존할 합성 본문" && changed.StartAt - changed.RemindAt == TimeSpan.FromMinutes(15), "update preserves body and reminder offset");
        var staleDelete = (await service.PrepareAsync(Delete, Now)).Action!;
        await provider.UpdateAsync(changed with { Location = "다른 창에서 바뀐 장소" });
        Check(!(await service.ApplyAsync(staleDelete)).Success && await provider.GetAsync(changed.Id) is not null, "stale delete refused");
        var staleUpdate = (await service.PrepareAsync(Change with { Time = "18:00" }, Now)).Action!;
        var newest = (await provider.GetAsync(changed.Id))!;
        await provider.UpdateAsync(newest with { Title = "외부에서 수정한 제목" });
        Check(!(await service.ApplyAsync(staleUpdate)).Success && (await provider.GetAsync(changed.Id))!.Title == "외부에서 수정한 제목", "stale update cannot overwrite edits");
        var last = Delete with { TargetTitle = null, TargetDate = null, UseLast = true };
        Check((await service.ApplyAsync((await service.PrepareAsync(last, Now)).Action!)).Success, "local last reference deletes correct ID");
        Check((await provider.ListAsync()).Count == 0, "confirmed delete persisted");
        foreach (int i in Enumerable.Range(0, 2))
            await service.ApplyAsync((await service.PrepareAsync(Create, Now.AddMinutes(i))).Action!);
        Check((await service.PrepareAsync(Delete, Now)).Candidates.Count == 2, "ambiguous match requires choice");
        WorkItem expected = (await provider.ListAsync()).First();
        var other = new LocalProvider(provider.DatabasePath);
        bool[] outcomes = await Task.WhenAll(provider.UpdateIfUnchangedAsync(expected, expected with { Title = "경합 A" }),
            other.UpdateIfUnchangedAsync(expected, expected with { Title = "경합 B" }));
        Check(outcomes.Count(value => value) == 1, "atomic compare permits only one concurrent writer");
        WorkItem recurrent = (await provider.ListAsync()).First();
        await provider.UpdateAsync(recurrent with { RecurrenceRule = "FREQ=DAILY" });
        recurrent = (await provider.GetAsync(recurrent.Id))!;
        Check(service.PrepareTarget(Delete with { TargetTitle = recurrent.Title, TargetDate = null }, recurrent).Action is null, "recurring scope not guessed");
        var allDay = (await service.PrepareAsync(Create with { Title = "종일 합성", Time = null, EndTime = null, AllDay = true }, Now)).Action!;
        Check(allDay.Proposed!.AllDay && allDay.Proposed.EndDateExclusive == new DateOnly(2026, 10, 24), "all day uses exclusive date end");
        Check(service.PrepareTarget(Change with { TargetTitle = "종일 합성", Time = null, EndTime = "18:00" }, allDay.Proposed).Action is null,
            "end-only patch cannot silently change an all-day item");
    }

    private static async Task UiAsync(string root)
    {
        var provider = new LocalProvider(Path.Combine(root, "ui.db"));
        string backendKey = FakeKey;
        CalendarAiPlan response = Create;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Reply(response))));
        var client = new CalendarAiClient(() => backendKey, http);
        var window = new ChatWindow(() => ChatSession.CreateAsync(Path.Combine(root, "chat")), workItems: provider, calendarAi: client);
        await window.Ready; window.Show();
        Check(!Find<Button>(window).Any(b => Equals(b.Content, "일정 AI 설정")), "no frontend credential settings");
        Check(Find<TextBlock>(window).Any(t => t.Text == "기본 로컬 · AI는 전송 전 별도 확인"), "original header preserved");
        window.Input.Text = "내일 오후 3시 합성 팀 회의 등록"; await window.SendMessageAsync();
        var create = window.CurrentCalendarAiAction!;
        Check(create.Kind == "create" && (await provider.ListAsync()).Count == 0, "existing send routes AI to confirmation card");
        Click(window, "등록 확인"); await WaitAsync(() => window.CurrentCalendarAiAction is null && window.Input.IsEnabled);
        Check((await provider.ListAsync()).Count == 1, "chat confirmation saves actual SQLite event");
        response = Change; window.Input.Text = "내일 팀 회의를 오후 5시로 바꿔줘"; await window.SendMessageAsync();
        var edit = window.CurrentCalendarAiAction!;
        Check(edit.Kind == "update", "chat renders before and after update draft");
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32); image.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        string screenshot = Path.Combine(Environment.CurrentDirectory, ".tools", "t14-calendar-ai-ui.png");
        Directory.CreateDirectory(Path.GetDirectoryName(screenshot)!); using (var file = File.Create(screenshot)) encoder.Save(file);
        Click(window, "수정 확인"); await WaitAsync(() => window.CurrentCalendarAiAction is null && window.Input.IsEnabled);
        response = Delete; window.Input.Text = "내일 팀 회의 삭제"; await window.SendMessageAsync();
        var delete = window.CurrentCalendarAiAction!;
        await window.ClearAsync(); await window.ConfirmCalendarAiAsync(delete, new StackPanel());
        Check((await provider.ListAsync()).Count == 1, "cleared confirmation cannot delete");
        window.Input.Text = "내일 팀 회의 삭제"; await window.SendMessageAsync();
        Click(window, "영구 삭제 확인"); await WaitAsync(() => window.CurrentCalendarAiAction is null && window.Input.IsEnabled);
        Check((await provider.ListAsync()).Count == 0, "chat confirmed deletion completes");
        window.Close();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var delayedHttp = new HttpClient(new Handler(async (_, _) => { started.SetResult(); await release.Task; return Reply(Create); }));
        var delayedClient = new CalendarAiClient(() => FakeKey, delayedHttp);
        var delayedWindow = new ChatWindow(() => ChatSession.CreateAsync(Path.Combine(root, "delayed-chat")), workItems: provider, calendarAi: delayedClient);
        await delayedWindow.Ready;
        delayedWindow.Input.Text = "늦은 합성 요청"; Task pending = delayedWindow.SendMessageAsync();
        await started.Task; await delayedWindow.ClearAsync(); release.SetResult(); await pending;
        Check(delayedWindow.CurrentCalendarAiAction is null && (await provider.ListAsync()).Count == 0, "cancelled late reply cannot revive a draft");
        delayedWindow.Close();
    }

    private static HttpResponseMessage Reply(CalendarAiPlan plan) => new(HttpStatusCode.OK)
    { Content = new ByteArrayContent(ResponseBytes(JsonSerializer.Serialize(plan, JsonOptions)).ToArray()) };
    private static ReadOnlyMemory<byte> ResponseBytes(string output) => JsonSerializer.SerializeToUtf8Bytes(new
    { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = output } } } } });
    private static async Task RejectAsync(Func<Task<CalendarAiPlan>> action)
    {
        bool rejected = false; try { await action(); } catch (CalendarAiException) { rejected = true; }
        Check(rejected, "invalid request fails without action");
    }
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); checks++; Console.WriteLine("PASS CalendarAI: " + message); }
    private static void Click(Window window, string label) => Find<Button>(window).Last(b => Equals(b.Content, label) && b.IsEnabled).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T value) yield return value;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static async Task WaitAsync(Func<bool> ready)
    {
        for (int i = 0; i < 100 && !ready(); i++) await Task.Delay(20);
        Check(ready(), "WPF confirmation operation finished");
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) => send(request, stop); }
}
