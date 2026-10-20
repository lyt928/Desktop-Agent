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

public sealed class RecordingWindow : DesktopAgent.Appearance.ProductWindow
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
    private readonly CheckBox trashView = new() { Content = "휴지통 보기 · 원본 보존, 자동 비움 없음", Margin = new Thickness(0, 8, 0, 8) };
    private readonly Button export;
    private readonly Button trash;
    private readonly Button restore;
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
    private readonly System.Collections.Generic.List<Button> aiActions = new();
    private RecordingInfo? approvedRecording;
    private bool approvedSummary;
    private CancellationTokenSource? aiCancellation;
    private Task aiTask = Task.CompletedTask;
    private sealed record Row(RecordingInfo Info)
    {
        public string Label => $"{Info.Created.ToLocalTime():MM-dd HH:mm} · {(Info.Synthetic ? "합성 시험" : "마이크")} · {Info.DurationSeconds:F1}초 · {StateLabel}";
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
        Title = "회의록 · 로컬 녹음"; Width = 500; Height = 650;
        Background = Brushes.Transparent;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "회의록 녹음", FontSize = 22 });
        panel.Children.Add(new TextBlock { Text = "시작 전에 참여자에게 녹음을 알려 주세요.\n마이크 하나만 녹음하며 최대 60분 후 저장합니다.\n"+(processor is null?"현재는 로컬 녹음·합성 모형만 사용할 수 있습니다.":"AI 처리는 5분 이내 녹음을 선택하고 전송을 확인한 뒤 시작합니다."), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(devices);
        refresh = Add(panel, "마이크·녹음 목록 새로고침", ReloadAsync);
        start = Add(panel, "녹음 시작", async () => {
            if (devices.SelectedItem is not RecordingDevice device) throw new InvalidOperationException("사용할 마이크를 선택해 주세요.");
            StopPlayback();
            await Task.Run(() => Session.Start(createInput(device), device.Name));
            badge!.Show();
        });
        stop = Add(panel, "중지하고 원본 저장", async () => { await Session.StopAsync(); await LoadRowsAsync(); });
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock { Text = "원본은 이 PC에 보존됩니다. 창 숨김은 녹음을 중지하지 않습니다.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        panel.Children.Add(recordings);
        panel.Children.Add(trashView);
        trashView.Checked += async (_, _) => await ChangeListAsync();
        trashView.Unchecked += async (_, _) => await ChangeListAsync();
        recordings.SelectionChanged += (_, _) => { transcript = null; persistedTranscript = null; results.Children.Clear(); approvedRecording=null; aiPreview.Text=""; if(aiConfirm is not null)aiConfirm.Visibility=Visibility.Collapsed; StopPlayback(); };
        Add(panel, "선택 원본 재생", async () => { var info = Selected(); await PlayAsync(info.Id, 0); });
        Add(panel, "재생 중지", () => { StopPlayback(); return Task.CompletedTask; });
        export = Add(panel, "원본 WAV 내보내기", () => ManageAsync("Export"));
        trash = Add(panel, "휴지통으로 보내기", () => ManageAsync("Trash"));
        restore = Add(panel, "선택 녹음 복원", () => ManageAsync("Restore"));
        var cancel = new Button { Content = "파일 작업 취소", Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(6) };
        cancel.Click += (_, _) => operationCancellation?.Cancel();
        panel.Children.Add(cancel);
        panel.Children.Add(managementStatus);
        panel.Children.Add(new TextBlock { Text = "휴지통에서도 원본은 디스크 용량을 사용합니다. 내보낸 사본은 별도로 남습니다.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(history);
        if(processor is not null)
        {
            panel.Children.Add(aiPanel);
            aiPanel.Children.Add(new TextBlock{Text="전사와 근거 요약",FontSize=18,Margin=new Thickness(0,16,0,6)});
            aiActions.Add(Add(aiPanel,"선택 녹음 AI 전사 · 전송 확인",()=>PrepareAiAsync(false)));
            aiActions.Add(Add(aiPanel,"저장된 전사 AI 요약 · 전송 확인",()=>PrepareAiAsync(true)));
            aiActions.Add(Add(aiPanel,"저장된 전사·요약 다시 열기",ReopenAiAsync));
            aiPanel.Children.Add(aiPreview);
            aiConfirm=Add(aiPanel,"내용·비용 확인 후 전송",ConfirmAiAsync);aiConfirm.Visibility=Visibility.Collapsed;
            var cancelAi=new Button{Content="전송 취소 / 처리 중단",Margin=new Thickness(0,3,0,3),Padding=new Thickness(6)};
            cancelAi.Click+=(_,_)=>{aiCancellation?.Cancel();approvedRecording=null;aiPreview.Text="";aiConfirm.Visibility=Visibility.Collapsed;aiStatus.Text="취소 요청 · 이미 보낸 요청은 비용 확인이 필요할 수 있습니다. 자동 재시도하지 않습니다.";};
            aiPanel.Children.Add(cancelAi);aiPanel.Children.Add(aiStatus);
        }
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
        badge = new DesktopAgent.Appearance.ProductWindow { Title = "녹음 상태", Width = 280, Height = 185, Topmost = true, ShowInTaskbar = true, Content = badgePanel, ResizeMode = ResizeMode.NoResize };
        badge.Closing += (_, e) => { if (!shuttingDown && Session.Active) { e.Cancel = true; Show(); } else if (!shuttingDown) { e.Cancel = true; badge.Hide(); } };
        Closing += (_, e) => { if (!shuttingDown) { e.Cancel = true; Hide(); StopPlayback(); } };
        ticker.Tick += (_, _) => UpdateState(); ticker.Start();
        player.MediaOpened += (_, _) => { if (playbackRequested && !shuttingDown) { player.Position = TimeSpan.FromSeconds(pendingSeek); player.Play(); } };
        player.MediaFailed += (_, _) => status.Text = "원본 재생 실패 · 파일/출력 장치를 확인해 주세요.";
        UpdateState();
    }
    public async Task InitializeAsync()
    {
        busy = true; UpdateState();
        try { await Task.Run(()=>{store.Recover();store.PruneProcessing(DateTimeOffset.UtcNow);}); await ReloadAsync(); }
        catch { status.Text = "녹음 저장소 확인 실패 · 기존 원본은 보존됩니다."; }
        finally { busy = false; UpdateState(); }
    }
    private Button Add(Panel panel, string title, Func<Task> action, string? successNotice = null)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(6) };
        button.Click += async (_, _) => {
            if (busy) return;
            busy = true; UpdateState();
            try { await action(); status.Text = successNotice ?? Session.Status; }
            catch (OperationCanceledException) { managementStatus.Text = "작업을 취소했습니다. 원본은 보존됩니다."; }
            catch (Exception e) { status.Text = e is InvalidOperationException ? e.Message : "작업 실패 · 원본은 보존됩니다. 장치와 저장 공간을 확인해 주세요."; }
            finally { busy = false; UpdateState(); }
        };
        panel.Children.Add(button); return button;
    }
    private async Task ReloadAsync()
    {
        await Task.Run(store.RecoverOperations);
        devices.ItemsSource = await Task.Run(enumerateDevices);
        devices.SelectedIndex = devices.Items.Count > 0 ? 0 : -1;
        await LoadRowsAsync();
    }
    private async Task LoadRowsAsync()
    {
        bool deleted = trashView.IsChecked == true;
        recordings.ItemsSource = (await Task.Run(store.List)).Where(x => (x.DeletedAt != null) == deleted).Select(x => new Row(x)).ToArray();
        var operations = await Task.Run(store.Operations);
        history.Text = string.Join("\n", operations.Take(3).Select(x => $"{x.Change.Created.ToLocalTime():MM-dd HH:mm} · {KindLabel(x.Change.Kind)} · {OperationLabel(x.State)}"
            + (x.Change.Destination == null ? "" : "\n" + x.Change.Destination)
            + (x.State == "ReviewRequired" && x.Change.Kind == "Export" ? "\n확인할 임시 파일: " + x.Change.Destination + "." + x.Change.Id + ".partial" : "")));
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
        start.IsEnabled = !busy && !active; stop.IsEnabled = !busy && active;
        devices.IsEnabled = refresh.IsEnabled = fixture.IsEnabled = transcribe.IsEnabled = summarize.IsEnabled = !busy && !active;
        recordings.IsEnabled = !busy && !active;
        trashView.IsEnabled = !busy && !active;
        export.IsEnabled = trash.IsEnabled = !busy && !active && trashView.IsChecked != true;
        restore.IsEnabled = !busy && !active && trashView.IsChecked == true;
        foreach(var action in aiActions)action.IsEnabled=!busy&&!active&&trashView.IsChecked!=true;
        if(aiConfirm is not null)aiConfirm.IsEnabled=!busy&&!active&&approvedRecording is not null;
        badgeText.Text = $"{Session.Status} · {Session.Seconds:F1}초\n{Session.DeviceName}";
        if (active || previousStatus != Session.Status) status.Text = badgeText.Text;
        previousStatus = Session.Status;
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
    private void RenderResult()
    {
        results.Children.Clear(); var result = transcript!;
        foreach (var segment in result.Segments)
        {
            string segmentLabel=$"{segment.StartSeconds:F1}초 · {segment.Text}";
            var segmentButton=Add(results, segmentLabel, async () => {
                double seconds = await Task.Run(() => store.EvidenceTime(result, segment.Id));
                await PlayAsync(result.RecordingId, seconds);
            });
            segmentButton.Content=new TextBlock{Text=segmentLabel,TextWrapping=TextWrapping.Wrap};
            System.Windows.Automation.AutomationProperties.SetName(segmentButton,segmentLabel);
            AddScheduleAction(result, segment.Id, null, "이 전사 문장으로 일정 초안");
        }
        int summaryIndex = 0;
        foreach (var item in result.Summary)
        {
            int selectedIndex = summaryIndex++;
            results.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap });
            foreach (string reference in item.SegmentIds)
                Add(results, "요약 근거 · " + result.Segments.Single(x => x.Id == reference).StartSeconds + "초", async () => {
                    double seconds = await Task.Run(() => store.EvidenceTime(result, reference));
                    await PlayAsync(result.RecordingId, seconds);
                });
            AddScheduleAction(result, null, selectedIndex, "이 요약으로 일정 초안");
        }
    }
    internal async Task PrepareAiAsync(bool summary)
    {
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
    }
    internal Task ConfirmAiAsync() => aiTask = ConfirmAiCoreAsync();
    private async Task ConfirmAiCoreAsync()
    {
        var info=approvedRecording??throw new InvalidOperationException("현재 녹음의 전송 내용을 다시 확인해 주세요.");
        if(processor is null||Session.Active||shuttingDown||Selected()!=info)throw new InvalidOperationException("선택한 녹음이 바뀌었습니다.");
        approvedRecording=null;aiConfirm!.Visibility=Visibility.Collapsed;
        using var cancel=new CancellationTokenSource();aiCancellation=cancel;aiStatus.Text="처리 중 · 중단해도 원본은 보존됩니다.";
        try{var state=await processor.ProcessAsync(info.Id,approvedSummary,cancel.Token,info);if(!shuttingDown&&Selected().Id==info.Id)ShowProcessing(state);}
        catch(Exception){if(!shuttingDown)aiStatus.Text="처리·저장 상태를 확인하지 못했습니다. 다시 열기로 확인해 주세요. 원본은 보존되며 자동 재전송하지 않습니다.";}
        finally{aiCancellation=null;}
    }
    internal async Task ReopenAiAsync()
    {
        var id=Selected().Id;var state=await processor!.ReopenAsync(id);
        if(!shuttingDown&&Selected().Id==id)ShowProcessing(state);
    }
    private void ShowProcessing(RecordingProcessingState state)
    {
        transcript=state.Result;persistedTranscript=transcript;results.Children.Clear();if(transcript is not null)RenderResult();
        aiStatus.Text=state.State switch
        {
            "transcribed"=>"전사 결과를 저장했습니다. 문장별 시각에서 원본을 확인할 수 있습니다.",
            "summarized"=>"요약 결과를 저장했습니다. 근거 구간에서 내용을 확인해 주세요.",
            "ready"=>state.LastOutcome?.Status==AiStatus.NotSent?"전송되지 않았습니다. 연결 상태를 확인한 뒤 다시 선택해 주세요.":"저장된 AI 결과가 없습니다.",
            "expired"=>"결과의 30일 보관 기간이 끝났습니다. 원본은 보존되며 재전송하지 않습니다.",
            "cancelled"=>"처리를 중단했습니다. 비용·전송 결과 확인이 필요할 수 있습니다. 자동 재시도하지 않습니다.",
            _=>"처리 또는 비용 확인이 필요합니다. 같은 요청을 다시 보내지 않습니다. 원본과 저장된 전사는 보존됩니다."
        };
        if(state.LastOutcome?.SettledMicroUsd is long cost)aiStatus.Text+=$"\n이번 요청 추정 비용: ${cost/1_000_000m:F6}";
        if(state.LastOutcome?.Status==AiStatus.NotSent)aiStatus.Text="이번 요청은 전송되지 않았습니다. 연결을 확인한 뒤 전송 내용을 다시 확인해 주세요. 기존 결과는 보존됩니다.";
    }
    private void AddScheduleAction(RecordingResult result, string? segmentId, int? summaryIndex, string label)
    {
        if (ScheduleRequested is null) return;
        var button = Add(results, label, () => SendScheduleAsync(result, segmentId, summaryIndex),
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
        try { await Task.WhenAll(managementTask ?? Task.CompletedTask, aiTask); }
        finally
        {
            while (busy) await Task.Delay(25);
            try { await Session.StopAsync(); }
            finally { player.Close(); badge.Close(); Close(); }
        }
    }
}
