using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopAgent.Features.Recording;

public sealed class RecordingWindow : Window
{
    private readonly RecordingStore store;
    private readonly Func<RecordingDevice[]> enumerateDevices;
    public RecordingSession Session { get; }
    private readonly ComboBox devices = new() { DisplayMemberPath = "Name", Margin = new Thickness(0, 8, 0, 8) };
    private readonly ListBox recordings = new() { Height = 125, DisplayMemberPath = "Label" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel results = new();
    private readonly Button start;
    private readonly Button stop;
    private readonly Button fixture;
    private readonly Button transcribe;
    private readonly Button summarize;
    private readonly Button refresh;
    private readonly MediaPlayer player = new();
    private readonly Window badge;
    private readonly TextBlock badgeText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private RecordingResult? transcript;
    private double pendingSeek;
    private string previousStatus = "";
    private bool busy;
    private bool shuttingDown;
    private sealed record Row(RecordingInfo Info)
    {
        public string Label => $"{Info.Created.ToLocalTime():MM-dd HH:mm} · {(Info.Synthetic ? "합성 시험" : "마이크")} · {Info.DurationSeconds:F1}초 · {StateLabel}";
        private string StateLabel => Info.State switch { "Saved" => "저장됨", "Interrupted" => "중단 · 원본 보존", "Recording" => "녹음 중", _ => "복구 확인 필요" };
    }
    public RecordingWindow(RecordingStore store, Func<RecordingDevice, IRecordingInput>? createInput = null, Func<RecordingDevice[]>? enumerateDevices = null)
    {
        this.store = store; Session = new(store);
        this.enumerateDevices = enumerateDevices ?? WasapiRecordingInput.Devices;
        createInput ??= device => new WasapiRecordingInput(device.Id);
        Title = "회의록 · 로컬 녹음"; Width = 500; Height = 650;
        Background = new SolidColorBrush(Color.FromRgb(237, 244, 250));
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "회의록 녹음", FontSize = 22 });
        panel.Children.Add(new TextBlock { Text = "시작 전에 참여자에게 녹음을 알려 주세요.\n마이크 하나만 녹음하며 최대 60분 후 저장합니다.\n외부 전사·요약은 연결되지 않았습니다. 데이터 전송 없음.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(devices);
        refresh = Add(panel, "마이크·녹음 목록 새로고침", ReloadAsync);
        start = Add(panel, "녹음 시작", async () => {
            if (devices.SelectedItem is not RecordingDevice device) throw new InvalidOperationException("사용할 마이크를 선택해 주세요.");
            player.Stop();
            await Task.Run(() => Session.Start(createInput(device), device.Name));
            badge!.Show();
        });
        stop = Add(panel, "중지하고 원본 저장", async () => { await Session.StopAsync(); await LoadRowsAsync(); });
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "원본은 이 PC에 보존됩니다. 창 숨김은 녹음을 중지하지 않습니다.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        panel.Children.Add(recordings);
        recordings.SelectionChanged += (_, _) => { transcript = null; results.Children.Clear(); player.Stop(); };
        Add(panel, "선택 원본 재생", async () => { var info = Selected(); await PlayAsync(info.Id, 0); });
        Add(panel, "재생 중지", () => { player.Stop(); return Task.CompletedTask; });
        fixture = Add(panel, "합성 시험 자료 만들기", async () => { await Task.Run(store.CreateFixture); await LoadRowsAsync(); });
        transcribe = Add(panel, "합성 자료 전사 (모형)", async () => {
            var info = Selected(); transcript = await Task.Run(() => store.TranscribeFixture(info.Id)); RenderResult();
        });
        summarize = Add(panel, "합성 전사의 요약 (모형)", async () => {
            var current = transcript ?? throw new InvalidOperationException("먼저 합성 자료를 전사해 주세요.");
            transcript = await Task.Run(() => store.SummarizeFixture(current)); RenderResult();
        });
        panel.Children.Add(results);
        var badgePanel = new StackPanel { Margin = new Thickness(10) };
        badgePanel.Children.Add(badgeText);
        Add(badgePanel, "녹음 창 열기", () => { Show(); Activate(); return Task.CompletedTask; });
        Add(badgePanel, "중지·저장", async () => { await Session.StopAsync(); await LoadRowsAsync(); });
        badge = new Window { Title = "녹음 상태", Width = 280, Height = 185, Topmost = true, ShowInTaskbar = true, Content = badgePanel, ResizeMode = ResizeMode.NoResize };
        badge.Closing += (_, e) => { if (!shuttingDown && Session.Active) { e.Cancel = true; Show(); } else if (!shuttingDown) { e.Cancel = true; badge.Hide(); } };
        Closing += (_, e) => { if (!shuttingDown) { e.Cancel = true; Hide(); player.Stop(); } };
        ticker.Tick += (_, _) => UpdateState(); ticker.Start();
        player.MediaOpened += (_, _) => { player.Position = TimeSpan.FromSeconds(pendingSeek); player.Play(); };
        player.MediaFailed += (_, _) => status.Text = "원본 재생 실패 · 파일/출력 장치를 확인해 주세요.";
        UpdateState();
    }
    public async Task InitializeAsync()
    {
        busy = true; UpdateState();
        try { await Task.Run(store.Recover); await ReloadAsync(); }
        catch { status.Text = "녹음 저장소 확인 실패 · 기존 원본은 보존됩니다."; }
        finally { busy = false; UpdateState(); }
    }
    private Button Add(Panel panel, string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(6) };
        button.Click += async (_, _) => {
            if (busy) return;
            busy = true; UpdateState();
            try { await action(); status.Text = Session.Status; }
            catch (Exception e) { status.Text = e is InvalidOperationException ? e.Message : "작업 실패 · 원본은 보존됩니다. 장치와 저장 공간을 확인해 주세요."; }
            finally { busy = false; UpdateState(); }
        };
        panel.Children.Add(button); return button;
    }
    private async Task ReloadAsync()
    {
        devices.ItemsSource = await Task.Run(enumerateDevices);
        devices.SelectedIndex = devices.Items.Count > 0 ? 0 : -1;
        await LoadRowsAsync();
    }
    private async Task LoadRowsAsync() => recordings.ItemsSource = (await Task.Run(store.List)).Select(x => new Row(x)).ToArray();
    private RecordingInfo Selected() => (recordings.SelectedItem as Row)?.Info ?? throw new InvalidOperationException("저장된 녹음을 선택해 주세요.");
    private void UpdateState()
    {
        bool active = Session.Active;
        start.IsEnabled = !busy && !active; stop.IsEnabled = !busy && active;
        devices.IsEnabled = refresh.IsEnabled = fixture.IsEnabled = transcribe.IsEnabled = summarize.IsEnabled = !busy && !active;
        recordings.IsEnabled = !busy && !active;
        badgeText.Text = $"{Session.Status} · {Session.Seconds:F1}초\n{Session.DeviceName}";
        if (active || previousStatus != Session.Status) status.Text = badgeText.Text;
        previousStatus = Session.Status;
        // Keep an interrupted/completed status visible in the badge until explicitly hidden.
    }
    private async Task PlayAsync(string id, double seconds)
    {
        if (Session.Active) throw new InvalidOperationException("녹음을 중지한 뒤 재생해 주세요.");
        var path = await Task.Run(() => store.AudioPath(id));
        player.Stop(); pendingSeek = seconds; player.Open(new Uri(path));
    }
    private void RenderResult()
    {
        results.Children.Clear(); var result = transcript!;
        foreach (var segment in result.Segments)
            Add(results, $"{segment.StartSeconds:F1}초 · {segment.Text}", async () => {
                double seconds = await Task.Run(() => store.EvidenceTime(result, segment.Id));
                await PlayAsync(result.RecordingId, seconds);
            });
        foreach (var item in result.Summary)
        {
            results.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap });
            foreach (string reference in item.SegmentIds)
                Add(results, "요약 근거 · " + result.Segments.Single(x => x.Id == reference).StartSeconds + "초", async () => {
                    double seconds = await Task.Run(() => store.EvidenceTime(result, reference));
                    await PlayAsync(result.RecordingId, seconds);
                });
        }
    }
    public void Shutdown()
    {
        shuttingDown = true; ticker.Stop();
        // Capture callbacks run off the dispatcher; finalization completes before process exit.
        Session.StopAsync().GetAwaiter().GetResult(); player.Close(); badge.Close(); Close();
    }
}
