using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Features.ScheduleAutomation;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Recording;

public sealed partial class RecordingWindow : DesktopAgent.Appearance.ProductWindow
{
    private readonly RecordingStore store;
    private readonly Func<RecordingDevice[]> enumerateDevices;
    public RecordingSession Session { get; }
    private readonly ComboBox devices = new() { DisplayMemberPath = "Name", Margin = new Thickness(0, 8, 0, 8) };
    private readonly ListBox recordings = new() { DisplayMemberPath = "Label" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel results = new();
    private Button start = null!;
    private Button stop = null!;
    private Button fixture = null!;
    private Button transcribe = null!;
    private Button summarize = null!;
    private Button refresh = null!;
    private readonly CheckBox trashView = new() { Content = "휴지통 보기 · 원본 보존, 자동 비움 없음", Margin = new Thickness(0, 8, 0, 8) };
    private Button export = null!;
    private Button trash = null!;
    private Button restore = null!;
    private readonly TextBlock managementStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock history = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Func<RecordingInfo, string?> chooseExport;
    private readonly Func<RecordingChange, bool> confirmChange;
    private CancellationTokenSource? operationCancellation;
    private Task<RecordingOperation>? managementTask;
    private readonly MediaPlayer player;
    private readonly Window badge;
    private readonly TextBlock badgeText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private RecordingResult? transcript;
    private RecordingResult? persistedTranscript;
    private double pendingSeek;
    private bool playbackRequested;
    private string previousStatus = "";
    private bool busy;
    private bool shuttingDown;
    public Func<ScheduleInput, Task>? ScheduleRequested { get; set; }
    private readonly RecordingProcessor? processor;
    private readonly StackPanel aiPanel = new();
    private readonly TextBlock aiStatus = new() { TextWrapping=TextWrapping.Wrap };
    private readonly TextBlock aiPreview = new() { TextWrapping=TextWrapping.Wrap };
    private Button? aiConfirm;
    private RecordingInfo? approvedRecording;
    private bool approvedSummary;
    private CancellationTokenSource? aiCancellation;
    private Task aiTask = Task.CompletedTask;
    private sealed record Row(RecordingInfo Info)
    {
        public string Label => $"{Info.Created.ToLocalTime():MM월 dd일  HH:mm}\n{Clock(Info.DurationSeconds)} · {(Info.Synthetic ? "합성 시험" : StateLabel)}" +
            (Info.Device.StartsWith(RecordingStore.ImportedPrefix, StringComparison.Ordinal) ? "\n" + Info.Device : "");
        private string StateLabel => Info.DeletedAt != null ? "휴지통 · 복원 가능" : Info.State switch { "Saved" => "저장됨", "Interrupted" => "중단 · 원본 보존", "Recording" => "녹음 중", _ => "복구 확인 필요" };
    }
    public RecordingWindow(RecordingStore store, Func<RecordingDevice, IRecordingInput>? createInput = null, Func<RecordingDevice[]>? enumerateDevices = null,
        Func<RecordingInfo, string?>? chooseExport = null, Func<RecordingChange, bool>? confirmChange = null, MediaPlayer? playback = null,
        RecordingProcessor? processor = null)
    {
        this.store = store; Session = new(store); this.processor=processor;
        player = playback ?? new MediaPlayer();
        this.enumerateDevices = enumerateDevices ?? WasapiRecordingInput.Devices;
        this.chooseExport = chooseExport ?? ChooseExport;
        this.confirmChange = confirmChange ?? ConfirmChange;
        createInput ??= device => new WasapiRecordingInput(device.Id);
        BuildWorkspace(createInput);
        var badgePanel = new StackPanel { Margin = new Thickness(10) };
        badgePanel.Children.Add(badgeText);
        Add(badgePanel, "녹음 창 열기", () => { Show(); Activate(); return Task.CompletedTask; });
        Add(badgePanel, "중지·저장", async () => { await Session.StopAsync(); await LoadRowsAsync(Session.CurrentId); });
        badge = new DesktopAgent.Appearance.ProductWindow { Title = "녹음 상태", Width = 280, Height = 185, Topmost = true, ShowInTaskbar = true, Content = badgePanel, ResizeMode = ResizeMode.NoResize };
        badge.Closing += (_, e) => { if (!shuttingDown && Session.Active) { e.Cancel = true; Show(); } else if (!shuttingDown) { e.Cancel = true; badge.Hide(); } };
        Closing += (_, e) => { if (!shuttingDown) { e.Cancel = true; Hide(); StopPlayback(); } };
        ticker.Tick += (_, _) => UpdateState(); ticker.Start();
        player.MediaOpened += (_, _) => { if (playbackRequested && !shuttingDown) { player.Position = TimeSpan.FromSeconds(pendingSeek); player.Play(); } };
        player.MediaFailed += (_, _) => { StopPlayback(); status.Text = "원본 재생 실패 · 파일/출력 장치를 확인해 주세요."; UpdateWorkspaceState(); };
        player.MediaEnded += (_, _) => { StopPlayback(); UpdateWorkspaceState(); };
        UpdateState();
    }
    public async Task InitializeAsync()
    {
        busy = true; UpdateState();
        try { await Task.Run(()=>{store.Recover();store.PruneProcessing(DateTimeOffset.UtcNow);}); await ReloadAsync(); }
        catch { status.Text = "녹음 저장소 확인 실패 · 기존 원본은 보존됩니다."; }
        finally { busy = false; UpdateState(); }
    }
    // Shows a recording imported from a dropped file. Selecting it sends nothing; the user still presses
    // 전사/요약 and confirms the transfer preview.
    public async Task ShowRecordingAsync(string id)
    {
        Show(); Activate();
        if (busy || Session.Active || aiCancellation is not null)
        {
            status.Text = "가져온 음성을 목록에 추가했어요. 지금 작업이 끝나면 목록에서 선택해 주세요.";
            return;
        }
        busy = true; UpdateState();
        try
        {
            trashView.IsChecked = false;
            await LoadRowsAsync(id);
            status.Text = "가져온 음성을 선택했어요. ‘전사 만들기’를 누르면 보낼 내용과 예상 비용을 먼저 보여 드려요. 아직 아무것도 보내지 않았어요.";
        }
        catch { status.Text = "녹음 목록을 읽지 못했습니다. 다시 새로고침해 주세요."; }
        finally { busy = false; UpdateState(); }
    }

    private Button Add(Panel panel, string title, Func<Task> action, string? successNotice = null)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(6) };
        button.Click += async (_, _) => {
            if (busy || aiCancellation is not null) return;
            busy = true; UpdateState();
            try { await action(); status.Text = successNotice ?? (Session.Status == "대기" ? "" : Session.Status); }
            catch (OperationCanceledException) { managementStatus.Text = "작업을 취소했습니다. 원본은 보존됩니다."; }
            catch (Exception e) { status.Text = e is InvalidOperationException ? e.Message : "작업 실패 · 원본은 보존됩니다. 장치와 저장 공간을 확인해 주세요."; }
            finally { busy = false; UpdateState(); }
        };
        panel.Children.Add(button); return button;
    }
    private async Task ReloadAsync()
    {
        await Task.Run(store.RecoverOperations);
        string? selectedDevice = (devices.SelectedItem as RecordingDevice)?.Id;
        devices.ItemsSource = await Task.Run(enumerateDevices);
        devices.SelectedItem = devices.Items.OfType<RecordingDevice>().FirstOrDefault(d => d.Id == selectedDevice) ?? devices.Items.OfType<RecordingDevice>().FirstOrDefault();
        await LoadRowsAsync();
    }
    private async Task LoadRowsAsync(string? preferredId = null)
    {
        bool deleted = trashView.IsChecked == true;
        string? previous = preferredId ?? (recordings.SelectedItem as Row)?.Info.Id;
        recordings.ItemsSource = (await Task.Run(store.List)).Where(x => (x.DeletedAt != null) == deleted).Select(x => new Row(x)).ToArray();
        recordings.SelectedItem = recordings.Items.OfType<Row>().FirstOrDefault(r => r.Info.Id == previous) ?? recordings.Items.OfType<Row>().FirstOrDefault();
        await selectionLoad;
        var operations = await Task.Run(store.Operations);
        history.Text = string.Join("\n", operations.Take(3).Select(x => $"{x.Change.Created.ToLocalTime():MM-dd HH:mm} · {KindLabel(x.Change.Kind)} · {OperationLabel(x.State)}"
            + (x.Change.Destination == null ? "" : "\n" + x.Change.Destination)
            + (x.State == "ReviewRequired" && x.Change.Kind == "Export" ? "\n확인할 임시 파일: " + x.Change.Destination + "." + x.Change.Id + ".partial" : "")));
        UpdateWorkspaceState();
    }
    private async Task ChangeListAsync()
    {
        if (busy || shuttingDown) return;
        busy = true; UpdateState(); StopPlayback();
        try { await LoadRowsAsync(); }
        catch { status.Text = "녹음 목록을 읽지 못했습니다. 다시 새로고침해 주세요."; }
        finally { busy = false; UpdateState(); }
    }
    private RecordingInfo Selected() => (recordings.SelectedItem as Row)?.Info ?? throw new InvalidOperationException("저장된 녹음을 선택해 주세요.");
    private void UpdateState()
    {
        bool active = Session.Active;
        bool blocked = busy || aiCancellation is not null;
        start.IsEnabled = !blocked && !active; stop.IsEnabled = !blocked && active;
        devices.IsEnabled = refresh.IsEnabled = fixture.IsEnabled = transcribe.IsEnabled = summarize.IsEnabled = !blocked && !active;
        recordings.IsEnabled = !blocked && !active;
        trashView.IsEnabled = !blocked && !active;
        export.IsEnabled = trash.IsEnabled = !busy && !active && trashView.IsChecked != true;
        restore.IsEnabled = !busy && !active && trashView.IsChecked == true;
        if(aiConfirm is not null)aiConfirm.IsEnabled=!busy&&!active&&approvedRecording is not null;
        badgeText.Text = $"{Session.Status} · {Session.Seconds:F1}초\n{Session.DeviceName}";
        if (active || previousStatus != Session.Status) status.Text = active ? badgeText.Text : Session.Status == "대기" ? "" : Session.Status;
        previousStatus = Session.Status;
        UpdateWorkspaceState();
        if (wasRecording && !active && !busy && !shuttingDown) _ = CaptureFinishedAsync();
        wasRecording = active;
        // Keep an interrupted/completed status visible in the badge until explicitly hidden.
    }
    private async Task PlayAsync(string id, double seconds)
    {
        if (Session.Active) throw new InvalidOperationException("녹음을 중지한 뒤 재생해 주세요.");
        var path = await Task.Run(() => store.PlaybackPath(id, seconds));
        StopPlayback(); pendingSeek = seconds; playbackRequested = true; player.Open(new Uri(path));
    }
    private void StopPlayback()
    {
        playbackRequested = false;
        bool muted = player.IsMuted; double volume = player.Volume;
        player.Close(); player.IsMuted = muted; player.Volume = volume;
        if (play is not null) play.Content = "원본 재생";
    }
    private string? ChooseExport(RecordingInfo info)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "WAV 녹음|*.wav", DefaultExt = ".wav", AddExtension = true,
            FileName = $"녹음-{info.Created.ToLocalTime():yyyyMMdd-HHmmss}.wav", OverwritePrompt = false };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private bool ConfirmChange(RecordingChange change)
    {
        string detail = change.Kind == "Export" ? $"저장 위치: {change.Destination}\n크기: {change.Bytes:N0} 바이트\n원본은 그대로 보존하며 기존 파일을 덮어쓰지 않습니다."
            : change.Kind == "Trash" ? "목록에서 휴지통으로 보냅니다. 원본은 보존되고 복원할 수 있습니다.\n자동 비움은 없으며 디스크 용량은 줄어들지 않습니다."
            : "휴지통의 녹음을 원래 목록으로 복원합니다. 원본과 근거 시간은 유지됩니다.";
        detail = $"녹음: {change.RecordingCreated.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {change.DurationSeconds:F1}초\n\n" + detail;
        return DesktopAgent.Appearance.ProductDialog.Show(this, detail, KindLabel(change.Kind) + " 확인", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
    }
    private async Task ManageAsync(string kind)
    {
        if (Session.Active) throw new InvalidOperationException("녹음을 중지한 뒤 관리해 주세요.");
        var info = Selected();
        string? destination = kind == "Export" ? chooseExport(info) : null;
        if (kind == "Export" && destination == null) { managementStatus.Text = "내보내기를 취소했습니다."; return; }
        var preview = await Task.Run(() => store.PreviewChange(info.Id, kind, destination));
        if (!confirmChange(preview)) { managementStatus.Text = "변경하지 않았습니다."; return; }
        StopPlayback();
        operationCancellation = new CancellationTokenSource();
        try
        {
            managementStatus.Text = KindLabel(kind) + " 진행 중…";
            var token = operationCancellation.Token;
            managementTask = Task.Run(() => store.ApplyChange(preview, token));
            await managementTask;
            managementStatus.Text = KindLabel(kind) + " 완료";
            await LoadRowsAsync();
        }
        catch
        {
            managementStatus.Text = "작업이 완료되지 않았거나 결과 확인이 필요합니다. 새로고침 후 기록을 확인해 주세요.";
            throw;
        }
        finally { operationCancellation.Dispose(); operationCancellation = null; managementTask = null; }
    }
    private static string KindLabel(string kind) => kind switch { "Export" => "내보내기", "Trash" => "휴지통 이동", "Restore" => "복원", _ => "녹음 관리" };
    private static string OperationLabel(string state) => state switch { "Completed" => "완료", "NotApplied" => "적용 안 됨", _ => "결과 확인 필요" };
    internal async Task PrepareAiAsync(bool summary)
    {
        await selectionLoad;
        if(processor is null||Session.Active||shuttingDown)throw new InvalidOperationException("녹음을 중지한 뒤 사용해 주세요.");
        var info=Selected();await Task.Run(()=>store.CheckProcessingSource(info));
        var state=await processor.ReopenAsync(info.Id);
        if((summary?state.SummaryId:state.TranscriptionId) is not null)
        {ShowProcessing(state);approvedRecording=null;aiPreview.Text="";aiConfirm!.Visibility=Visibility.Collapsed;return;}
        if(summary&&state.Result is null)throw new InvalidOperationException("먼저 실제 전사 결과를 저장해 주세요.");
        var now=DateTimeOffset.UtcNow;
        var estimateRequest=new RecordingAiRequest(AiRequestIds.Create(now),summary?"recording.summary":"recording.transcribe",info.Id,info.Sha256!,info.DurationSeconds,now.AddSeconds(110),Segments:summary?state.Result!.Segments:null);
        long reserve=RecordingAiPolicy.Reserve(estimateRequest);
        approvedRecording=info;approvedSummary=summary;
        aiPreview.Text=$"{info.Created.ToLocalTime():yyyy-MM-dd HH:mm} · {info.DurationSeconds:F1}초\n"+
            (summary?"이 녹음의 저장된 전사문만 OpenAI로 보냅니다. 녹음·대화·파일 목록은 보내지 않습니다.\n모델: gpt-4.1-mini":"선택한 녹음만 OpenAI로 보냅니다. 다른 녹음·대화·파일 목록은 보내지 않습니다.\n모델: whisper-1")+
            $"\n이번 요청 최대 예약: ${reserve/1_000_000m:F6} · 실제 사용량으로 정산\nT13 총 $0.10 / 10회 · 10월 26일 00:00까지 · 기본 공급자 보관 허용\n결과는 이 PC에 30일 보관합니다. 원본은 그대로 보존합니다.";
        aiConfirm!.Visibility=Visibility.Visible;aiStatus.Text="전송 내용을 확인해 주세요. 아직 보내지 않았습니다.";
        UpdateWorkspaceState();
    }
    internal Task ConfirmAiAsync() => aiTask = ConfirmAiCoreAsync();
    private async Task ConfirmAiCoreAsync()
    {
        var info=approvedRecording??throw new InvalidOperationException("현재 녹음의 전송 내용을 다시 확인해 주세요.");
        if(processor is null||Session.Active||shuttingDown||Selected()!=info)throw new InvalidOperationException("선택한 녹음이 바뀌었습니다.");
        approvedRecording=null;aiConfirm!.Visibility=Visibility.Collapsed;
        using var cancel=new CancellationTokenSource();aiCancellation=cancel;aiStatus.Text="처리 중 · 중단해도 원본은 보존됩니다.";
        aiPreview.Text=""; UpdateWorkspaceState();
        try{var state=await processor.ProcessAsync(info.Id,approvedSummary,cancel.Token,info);if(!shuttingDown&&Selected().Id==info.Id)ShowProcessing(state);}
        catch(Exception){if(!shuttingDown)aiStatus.Text="처리·저장 상태를 확인하지 못했습니다. 다시 열기로 확인해 주세요. 원본은 보존되며 자동 재전송하지 않습니다.";}
        finally{aiCancellation=null;if(!shuttingDown)UpdateWorkspaceState();}
    }
    internal async Task ReopenAiAsync()
    {
        await selectionLoad;
        var id=Selected().Id; int version=selectionVersion; var state=await processor!.ReopenAsync(id);
        if(!shuttingDown&&version==selectionVersion)ShowProcessing(state);
    }
    private void ShowProcessing(RecordingProcessingState state)
    {
        processingState=state;
        transcript=state.Result;persistedTranscript=transcript;resultExpiresAt=state.ResultExpiresAt;
        showingSummary=transcript?.Summary.Length is >0;RenderResult();
        aiStatus.Text=state.State switch
        {
            "transcribed"=>"전사 저장됨",
            "summarized"=>"요약 저장됨",
            "ready"=>state.LastOutcome?.Status==AiStatus.NotSent?"전송되지 않았습니다. 연결 상태를 확인한 뒤 다시 선택해 주세요.":"저장된 AI 결과가 없습니다.",
            "expired"=>"결과의 30일 보관 기간이 끝났습니다. 원본은 보존되며 재전송하지 않습니다.",
            "cancelled"=>"처리를 중단했습니다. 비용·전송 결과 확인이 필요할 수 있습니다. 자동 재시도하지 않습니다.",
            _=>"처리 또는 비용 확인이 필요합니다. 같은 요청을 다시 보내지 않습니다. 원본과 저장된 전사는 보존됩니다."
        };
        if(state.LastOutcome?.SettledMicroUsd is long cost)aiStatus.Text+=$"\n이번 요청 추정 비용: ${cost/1_000_000m:F6}";
        if(state.LastOutcome?.Status==AiStatus.NotSent)aiStatus.Text="이번 요청은 전송되지 않았습니다. 연결을 확인한 뒤 전송 내용을 다시 확인해 주세요. 기존 결과는 보존됩니다.";
        UpdateWorkspaceState();
    }
    private void AddScheduleAction(Panel target, RecordingResult result, string? segmentId, int? summaryIndex, string label)
    {
        if (ScheduleRequested is null) return;
        var button = Add(target, label, () => SendScheduleAsync(result, segmentId, summaryIndex),
            "선택 문장을 일정 확인 화면에 전달했습니다. 아직 등록하지 않았습니다.");
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }
    internal async Task SendScheduleAsync(RecordingResult result, string? segmentId, int? summaryIndex)
    {
        if (ScheduleRequested is null || shuttingDown || !ReferenceEquals(transcript, result) || Selected().Id != result.RecordingId)
            throw new InvalidOperationException("현재 선택한 전사·요약에서 다시 시도해 주세요.");
        var input = segmentId is not null ? await RecordingScheduleAdapter.FromSegmentAsync(store, result, segmentId)
            : await RecordingScheduleAdapter.FromSummaryAsync(store, result, summaryIndex ?? -1);
        var validate = input.RevalidateSource!;
        bool fromSavedResult = ReferenceEquals(persistedTranscript, result);
        input = input with { RevalidateSource = async () => {
            CheckCurrentSelection();
            await validate();
            if (fromSavedResult)
            {
                // Reopen enforces T13's retention and source checks without sending a request.
                // A window snapshot cannot authorize saving an expired or replaced result.
                var latest = await processor!.ReopenAsync(result.RecordingId);
                if (latest.Result is null || !RecordingScheduleAdapter.SameResult(latest.Result, result))
                    throw new InvalidOperationException("저장된 전사·요약이 만료되거나 바뀌었습니다. 현재 결과를 다시 열어 주세요.");
            }
            CheckCurrentSelection();
        } };
        await ScheduleRequested(input);

        void CheckCurrentSelection()
        {
            if (shuttingDown || !ReferenceEquals(transcript, result) || Selected().Id != result.RecordingId)
                throw new InvalidOperationException("선택한 전사·요약이 바뀌었습니다. 현재 항목에서 다시 가져와 주세요.");
        }
    }
    public void Shutdown()
    {
        shuttingDown = true; ticker.Stop();
        operationCancellation?.Cancel();
        aiCancellation?.Cancel();
        try { managementTask?.GetAwaiter().GetResult(); }
        catch (Exception) { /* Durable operation record is reconciled on next open. */ }
        // Capture callbacks run off the dispatcher; finalization completes before process exit.
        Session.StopAsync().GetAwaiter().GetResult(); player.Close(); badge.Close(); Close();
    }
    internal async Task ShutdownAsync()
    {
        shuttingDown = true; IsEnabled = false; ticker.Stop();
        operationCancellation?.Cancel(); aiCancellation?.Cancel();
        try { await Task.WhenAll(managementTask ?? Task.CompletedTask, aiTask, selectionLoad); }
        finally
        {
            while (busy) await Task.Delay(25);
            try { await Session.StopAsync(); }
            finally { player.Close(); badge.Close(); Close(); }
        }
    }
}
