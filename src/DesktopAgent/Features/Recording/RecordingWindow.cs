using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopAgent.Appearance;
using DesktopAgent.Features.ScheduleAutomation;
using DesktopAgent.Common.Services;

namespace DesktopAgent.Features.Recording;

// 회의록 (docs/features/menu-redesign.md 7-3b). Only the screen changed: recording, storage, recovery, playback,
// export, trash and AI processing (RecordingSession, RecordingStore, RecordingManagement, RecordingProcessing,
// RecordingAiPolicy, RecordingUsageLedger) follow the same rules as before.
public sealed partial class RecordingWindow : ProductWindow
{
    private readonly RecordingStore store;
    private readonly Func<RecordingDevice[]> enumerateDevices;
    public RecordingSession Session { get; }
    private readonly ComboBox devices = new() { DisplayMemberPath = "Name" };
    private readonly ListBox recordings = new();
    private readonly StackPanel results = new();
    private Button start = null!, stop = null!, fixture = null!, transcribe = null!, summarize = null!;
    private bool trashView;
    private MenuItem export = null!, trash = null!, restore = null!;
    private readonly TextBlock history = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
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
    private string previousSessionStatus = "";
    private bool busy;
    private bool shuttingDown;
    public Func<ScheduleInput, Task>? ScheduleRequested { get; set; }
    private readonly RecordingProcessor? processor;
    private RecordingInfo? approvedRecording;
    private bool approvedSummary;
    private long approvedReserve;
    private CancellationTokenSource? aiCancellation;
    private Task aiTask = Task.CompletedTask;
    private UsageSnapshot? usage;

    // A list row: two lines (title / Galmuri Mono time · length) and a result mark on the right.
    private sealed record Row(RecordingInfo Info, string Result, bool Live)
    {
        public string Title => Live ? "새 회의 녹음 중" : $"{Info.Created.ToLocalTime():M월 d일} 회의";
        public string Meta => $"{Info.Created.ToLocalTime():HH:mm} · {Clock(Info.DurationSeconds)}" + (Info.Synthetic ? " · 합성" : "");
        public Visibility DotVisibility => Live ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Recording AI usage under the current grant, read from the relay's ledger (null when unreadable).</summary>
    private sealed record UsageSnapshot(int Requests, long MicroUsd);

    private static readonly object NoMicrophone = new { Name = "마이크 없음" };

    public RecordingWindow(RecordingStore store, Func<RecordingDevice, IRecordingInput>? createInput = null, Func<RecordingDevice[]>? enumerateDevices = null,
        Func<RecordingInfo, string?>? chooseExport = null, Func<RecordingChange, bool>? confirmChange = null, MediaPlayer? playback = null,
        RecordingProcessor? processor = null)
    {
        this.store = store; Session = new(store); this.processor = processor;
        player = playback ?? new MediaPlayer();
        this.enumerateDevices = enumerateDevices ?? WasapiRecordingInput.Devices;
        this.chooseExport = chooseExport ?? ChooseExport;
        this.confirmChange = confirmChange ?? ConfirmChange;
        createInput ??= device => new WasapiRecordingInput(device.Id);
        BuildWorkspace(createInput);
        // Small always-on-top badge while recording with the window hidden (unchanged behaviour).
        var badgePanel = new StackPanel { Margin = new Thickness(12) };
        badgePanel.Children.Add(badgeText);
        BadgeButton(badgePanel, "회의록 열기", () => { Show(); Activate(); return Task.CompletedTask; });
        BadgeButton(badgePanel, "중지·저장", async () => { await Session.StopAsync(); await LoadRowsAsync(Session.CurrentId); });
        badge = new ProductWindow { Title = "녹음 중", Width = 280, Height = 190, Topmost = true, ShowInTaskbar = true, Content = badgePanel, ResizeMode = ResizeMode.NoResize };
        badge.Closing += (_, e) => { if (!shuttingDown && Session.Active) { e.Cancel = true; Show(); } else if (!shuttingDown) { e.Cancel = true; badge.Hide(); } };
        Closing += (_, e) => { if (!shuttingDown) { e.Cancel = true; Hide(); StopPlayback(); } };
        Activated += async (_, _) => { if (!busy && !Session.Active && !shuttingDown && IsLoaded) await RefreshListAsync(); };
        ticker.Tick += (_, _) => UpdateState(); ticker.Start();
        player.MediaOpened += (_, _) => { if (playbackRequested && !shuttingDown) { player.Position = TimeSpan.FromSeconds(pendingSeek); player.Play(); } };
        player.MediaFailed += (_, _) => { StopPlayback(); SetStatus(StatusKind.Error, "원본 재생 실패 · 파일·출력 장치 확인"); UpdateWorkspaceState(); };
        player.MediaEnded += (_, _) => { StopPlayback(); UpdateWorkspaceState(); };
        UpdateState();
    }

    public async Task InitializeAsync()
    {
        busy = true; UpdateState();
        try { await Task.Run(() => { store.Recover(); store.PruneProcessing(DateTimeOffset.UtcNow); }); await ReloadAsync(); }
        catch { SetStatus(StatusKind.Error, "녹음 저장소 확인 실패 · 원본 보존", "다시 시도", () => _ = InitializeAsync()); }
        finally { busy = false; UpdateState(); }
        await RefreshUsageAsync();
    }

    // Shows a recording imported from a dropped file. Selecting it sends nothing; the user still presses
    // 전사 만들기 and confirms the transfer card.
    public async Task ShowRecordingAsync(string id)
    {
        Show(); Activate();
        if (busy || Session.Active || aiCancellation is not null)
        {
            SetStatus(StatusKind.Info, "가져온 음성 목록에 추가됨 · 지금 작업이 끝나면 선택");
            return;
        }
        busy = true; UpdateState();
        try
        {
            SetTrashView(false);
            await LoadRowsAsync(id);
            SetStatus(StatusKind.Info, "가져온 음성 선택됨 · 전사 전 보낼 내용 확인");
        }
        catch { SetStatus(StatusKind.Error, "목록 읽기 실패", "다시 시도", () => _ = RefreshListAsync()); }
        finally { busy = false; UpdateState(); }
    }

    // Guarded action: one at a time, and exceptions become one status line (rule 2-2; short texts are shown as is).
    private async Task RunAsync(Func<Task> action, string? success = null)
    {
        if (busy || aiCancellation is not null) return;
        busy = true; UpdateState();
        try { await action(); if (success is not null) SetStatus(StatusKind.Success, success); }
        catch (OperationCanceledException) { SetStatus(StatusKind.Info, "작업 취소됨 · 원본 보존"); }
        catch (Exception e)
        {
            if (e is not InvalidOperationException) System.Diagnostics.Trace.WriteLine("Recording action failed: " + e);
            SetStatus(StatusKind.Error, e is InvalidOperationException ? e.Message : "작업 실패 · 원본 보존 · 장치·저장 공간 확인");
        }
        finally { busy = false; UpdateState(); }
    }

    private void BadgeButton(Panel panel, string title, Func<Task> action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, "Ui.Button");
        button.Click += async (_, _) => await RunAsync(action);
        panel.Children.Add(button);
    }

    private async Task ReloadAsync()
    {
        await Task.Run(store.RecoverOperations);
        string? selectedDevice = (devices.SelectedItem as RecordingDevice)?.Id;
        var found = await Task.Run(enumerateDevices);
        // No microphone: the selector shows '마이크 없음' (disabled) and the status line warns.
        devices.ItemsSource = found.Length == 0 ? new object[] { NoMicrophone } : found;
        devices.SelectedItem = found.FirstOrDefault(d => d.Id == selectedDevice) ?? found.FirstOrDefault() ?? (object)NoMicrophone;
        if (found.Length == 0) SetStatus(StatusKind.Warning, "마이크 없음");
        else if (status.Text == "마이크 없음") SetStatus(null, null);
        await LoadRowsAsync();
    }

    private async Task LoadRowsAsync(string? preferredId = null)
    {
        bool deleted = trashView;
        string? previous = preferredId ?? (recordings.SelectedItem as Row)?.Info.Id;
        bool live = Session.Active; string? liveId = Session.CurrentId;
        var rows = await Task.Run(() => store.List().Where(x => (x.DeletedAt != null) == deleted)
            .Select(x => new Row(x, x.DeletedAt != null ? "복원 가능" : store.ResultLabel(x.Id), live && x.Id == liveId))
            .OrderByDescending(x => x.Live).ToArray());
        recordings.ItemsSource = rows;
        recordings.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == previous && !r.Live) ?? rows.FirstOrDefault(r => !r.Live);
        await selectionLoad;
        var operations = await Task.Run(store.Operations);
        history.Text = operations.Length == 0 ? "최근 파일 작업 없음" : string.Join("\n", operations.Take(3).Select(x => $"{x.Change.Created.ToLocalTime():MM-dd HH:mm} · {KindLabel(x.Change.Kind)} · {OperationLabel(x.State)}"
            + (x.Change.Destination == null ? "" : "\n" + x.Change.Destination)
            + (x.State == "ReviewRequired" && x.Change.Kind == "Export" ? "\n확인할 임시 파일: " + x.Change.Destination + "." + x.Change.Id + ".partial" : "")));
        UpdateWorkspaceState();
    }

    // The former 목록 button: the window coming forward or a recording ending reads the list again.
    private async Task RefreshListAsync()
    {
        if (busy || shuttingDown) return;
        busy = true; UpdateState();
        try
        {
            await LoadRowsAsync();
            if (status.Kind == StatusKind.Error && status.Text == "목록 읽기 실패") SetStatus(null, null);
        }
        catch { SetStatus(StatusKind.Error, "목록 읽기 실패", "다시 시도", () => _ = RefreshListAsync()); }
        finally { busy = false; UpdateState(); }
    }

    private void SetTrashView(bool value)
    {
        trashView = value;
        switchingTabs = true; (value ? trashTab : listTab).IsChecked = true; switchingTabs = false;
    }

    private async Task ChangeListAsync(bool deleted)
    {
        if (busy || shuttingDown || trashView == deleted) { SetTrashView(trashView); return; }
        trashView = deleted;
        busy = true; UpdateState(); StopPlayback();
        try { await LoadRowsAsync(); }
        catch { SetStatus(StatusKind.Error, "목록 읽기 실패", "다시 시도", () => _ = RefreshListAsync()); }
        finally { busy = false; UpdateState(); }
    }

    private RecordingInfo Selected() => (recordings.SelectedItem as Row)?.Info ?? throw new InvalidOperationException("녹음 선택 필요");

    private void UpdateState()
    {
        bool active = Session.Active;
        bool blocked = busy || aiCancellation is not null;
        start.IsEnabled = !blocked && !active && devices.SelectedItem is RecordingDevice; stop.IsEnabled = !blocked && active;
        devices.IsEnabled = !blocked && !active && devices.Items.OfType<RecordingDevice>().Any();
        fixture.IsEnabled = transcribe.IsEnabled = summarize.IsEnabled = !blocked && !active;
        recordings.IsEnabled = !blocked && !active;
        listTab.IsEnabled = trashTab.IsEnabled = !blocked && !active;
        badgeText.Text = $"{SessionText(Session.Status).Text} · {Clock(Session.Seconds)}\n{Session.DeviceName}";
        if (!active && previousSessionStatus != Session.Status && Session.Status != "대기")
        {
            var (kind, text) = SessionText(Session.Status);
            SetStatus(kind, text);
        }
        previousSessionStatus = Session.Status;
        UpdateWorkspaceState();
        if (wasRecording && !active && !busy && !shuttingDown) _ = CaptureFinishedAsync();
        wasRecording = active;
    }

    // RecordingSession's own wording, shown in the plan-B form.
    private static (StatusKind Kind, string Text) SessionText(string value) => value switch
    {
        "녹음 중" => (StatusKind.Info, "녹음 중"),
        "녹음 종료 · 원본 저장 중" => (StatusKind.Info, "원본 저장 중"),
        "녹음 중단 · 임시 파일 정리 중" => (StatusKind.Info, "녹음 버리는 중"),
        "녹음을 저장하지 않고 중단했습니다." => (StatusKind.Success, "녹음 버림 · 저장 안 함"),
        "로컬 저장 완료" => (StatusKind.Success, "녹음 저장됨"),
        "녹음 중단 · 저장 구간 보존" => (StatusKind.Warning, "녹음 중단 · 저장 구간 보존"),
        "시작 실패 · 저장된 원본 확인 필요" => (StatusKind.Error, "녹음 시작 실패 · 저장된 원본 확인"),
        "저장 오류 · 원본 복구 확인 필요" => (StatusKind.Error, "저장 오류 · 원본 복구 확인"),
        _ when value.Contains("임시 파일", StringComparison.Ordinal) => (StatusKind.Warning, "녹음 중단 · 임시 파일은 다음 실행 때 정리"),
        _ => (StatusKind.Info, value)
    };

    private async Task PlayAsync(string id, double seconds)
    {
        if (Session.Active) throw new InvalidOperationException("녹음 중지 후 재생");
        var path = await Task.Run(() => store.PlaybackPath(id, seconds));
        StopPlayback(); pendingSeek = seconds; playbackRequested = true; player.Open(new Uri(path));
        UpdateWorkspaceState();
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
        string detail = change.Kind == "Export" ? $"저장 위치 · {change.Destination}\n크기 · {change.Bytes:N0} 바이트\n원본 그대로 · 기존 파일 덮어쓰지 않음"
            : change.Kind == "Trash" ? "휴지통으로 이동 · 원본 보존 · 복원 가능\n자동 비움 없음 · 디스크 용량은 그대로"
            : "휴지통의 녹음을 목록으로 복원 · 원본과 근거 시각 유지";
        detail = $"녹음 · {change.RecordingCreated.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {Clock(change.DurationSeconds)}\n\n" + detail;
        return ProductDialog.Show(this, detail, KindLabel(change.Kind) + " 확인", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
    }

    private async Task ManageAsync(string kind)
    {
        if (Session.Active) throw new InvalidOperationException("녹음 중지 후 관리");
        var info = Selected();
        string? destination = kind == "Export" ? chooseExport(info) : null;
        if (kind == "Export" && destination == null) { SetStatus(StatusKind.Info, "내보내기 취소됨"); return; }
        var preview = await Task.Run(() => store.PreviewChange(info.Id, kind, destination));
        if (!confirmChange(preview)) { SetStatus(StatusKind.Info, "변경 안 함"); return; }
        StopPlayback();
        operationCancellation = new CancellationTokenSource();
        try
        {
            // The status line's [취소] replaces the old '파일 작업 취소' button.
            SetStatus(StatusKind.Info, KindLabel(kind) + " 진행 중", "취소", () => operationCancellation?.Cancel());
            var token = operationCancellation.Token;
            managementTask = Task.Run(() => store.ApplyChange(preview, token));
            await managementTask;
            SetStatus(StatusKind.Success, KindLabel(kind) + " 완료");
            await LoadRowsAsync();
        }
        catch (OperationCanceledException) { SetStatus(StatusKind.Info, KindLabel(kind) + " 취소됨 · 원본 보존"); }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine("Recording change failed: " + e);
            SetStatus(StatusKind.Error, KindLabel(kind) + " 결과 확인 필요 · ⋯ › 최근 파일 작업");
        }
        finally { operationCancellation.Dispose(); operationCancellation = null; managementTask = null; UpdateWorkspaceState(); }
    }

    private static string KindLabel(string kind) => kind switch { "Export" => "내보내기", "Trash" => "휴지통 이동", "Restore" => "복원", _ => "녹음 관리" };
    private static string OperationLabel(string state) => state switch { "Completed" => "완료", "NotApplied" => "적용 안 됨", _ => "결과 확인 필요" };

    // ---- AI (transfer card; same reservation and policy values as before) ------------------------------

    internal async Task PrepareAiAsync(bool summary)
    {
        await selectionLoad;
        if (processor is null || Session.Active || shuttingDown) throw new InvalidOperationException("녹음 중지 후 사용");
        var info = Selected(); await Task.Run(() => store.CheckProcessingSource(info));
        var state = await processor.ReopenAsync(info.Id);
        if ((summary ? state.SummaryId : state.TranscriptionId) is not null) { ShowProcessing(state); approvedRecording = null; RenderResult(); return; }
        if (summary && state.Result is null) throw new InvalidOperationException("전사 먼저 만들기");
        var now = DateTimeOffset.UtcNow;
        var estimateRequest = new RecordingAiRequest(AiRequestIds.Create(now), summary ? "recording.summary" : "recording.transcribe", info.Id, info.Sha256!, info.DurationSeconds, now.AddSeconds(110), Segments: summary ? state.Result!.Segments : null);
        approvedReserve = RecordingAiPolicy.Reserve(estimateRequest);
        approvedRecording = info; approvedSummary = summary;
        await RefreshUsageAsync();
        SetStatus(StatusKind.Info, "보낼 내용 확인 · 아직 보내지 않음");
        RenderResult();
    }

    internal Task ConfirmAiAsync() => aiTask = ConfirmAiCoreAsync();
    private async Task ConfirmAiCoreAsync()
    {
        var info = approvedRecording ?? throw new InvalidOperationException("보낼 내용 다시 확인");
        if (processor is null || Session.Active || shuttingDown || Selected() != info) throw new InvalidOperationException("선택한 녹음이 바뀜 · 다시 확인");
        approvedRecording = null;
        using var cancel = new CancellationTokenSource(); aiCancellation = cancel;
        RenderResult(); UpdateWorkspaceState();
        try { var state = await processor.ProcessAsync(info.Id, approvedSummary, cancel.Token, info); if (!shuttingDown && Selected().Id == info.Id) ShowProcessing(state); }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine("Recording AI failed: " + e);
            if (!shuttingDown) SetStatus(StatusKind.Error, "처리 상태 확인 실패 · 원본 보존 · 자동 재전송 안 함", "다시 열기", () => _ = RunAsync(ReopenAiAsync));
        }
        finally { aiCancellation = null; if (!shuttingDown) { RenderResult(); UpdateWorkspaceState(); await RefreshUsageAsync(); await RefreshListAsync(); } }
    }

    internal async Task ReopenAiAsync()
    {
        await selectionLoad;
        var id = Selected().Id; int version = selectionVersion; var state = await processor!.ReopenAsync(id);
        if (!shuttingDown && version == selectionVersion) ShowProcessing(state);
    }

    private void ShowProcessing(RecordingProcessingState state)
    {
        processingState = state;
        transcript = state.Result; persistedTranscript = transcript; resultExpiresAt = state.ResultExpiresAt;
        showingSummary = transcript?.Summary.Length is > 0 || (showingSummary && transcript is not null);
        var (kind, text) = state.State switch
        {
            "transcribed" => (StatusKind.Success, "전사 저장됨"),
            "summarized" => (StatusKind.Success, "요약 저장됨"),
            "ready" => state.LastOutcome?.Status == AiStatus.NotSent ? (StatusKind.Warning, "보내지 않음 · 연결 확인 후 다시") : (StatusKind.Info, ""),
            "expired" => (StatusKind.Info, "결과 보관 30일 끝남 · 원본 보존 · 다시 보내지 않음"),
            "cancelled" => (StatusKind.Warning, "처리 중단됨 · 비용·전송 결과 확인 필요 · 자동 재시도 안 함"),
            _ => (StatusKind.Warning, "처리 또는 비용 확인 필요 · 같은 요청 다시 보내지 않음 · 원본 보존")
        };
        if (state.LastOutcome?.SettledMicroUsd is long cost && text.Length > 0) text += $" · 이번 요청 ${cost / 1_000_000m:0.0000}";
        if (state.LastOutcome?.Status == AiStatus.NotSent) { kind = StatusKind.Warning; text = "이번 요청 보내지 않음 · 연결 확인 후 다시 · 기존 결과 보존"; }
        if (text.Length > 0) SetStatus(kind, text);
        RenderResult();
    }

    // ---- Usage (toolbar text and the card's remaining grant) ---------------------------------------------

    private static string LedgerPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "AiRelay", "live-usage.db");

    private async Task RefreshUsageAsync()
    {
        try
        {
            usage = await Task.Run(() =>
            {
                // No ledger yet: nothing used under this grant. Reading never creates the relay's file from here.
                if (!File.Exists(LedgerPath)) return new UsageSnapshot(0, 0);
                var rows = new RecordingUsageLedger(LedgerPath).Read();
                return new UsageSnapshot(rows.Length, rows.Sum(x => x.CommittedMicroUsd));
            });
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine("Recording usage read failed: " + e); usage = null; }
        UpdateUsageText();
        if (approvedRecording is not null) RenderResult();
    }

    private void UpdateUsageText()
    {
        usageText.Text = DateTimeOffset.UtcNow >= RecordingAiPolicy.ExpiresAt ? "AI 사용 기간 끝남"
            : usage is not { } u ? "AI 사용량 확인 불가"
            : $"AI {u.Requests}/{RecordingAiPolicy.RequestLimit} · {Dollars(u.MicroUsd)}/{Dollars(RecordingAiPolicy.TotalMicroUsd)} · {RecordingAiPolicy.LastDay:MM.dd}까지";
    }

    private static string Dollars(long micro) => "$" + (micro / 1_000_000m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    // ---- Sentence → schedule (decision (2): the planner's 공지에서 찾기 panel) --------------------------

    internal async Task SendScheduleAsync(RecordingResult result, string? segmentId, int? summaryIndex)
    {
        if (ScheduleRequested is null || shuttingDown || !ReferenceEquals(transcript, result) || Selected().Id != result.RecordingId)
            throw new InvalidOperationException("지금 선택한 전사·요약에서 다시");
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
                    throw new InvalidOperationException("저장된 전사·요약이 만료되거나 바뀜 · 결과 다시 열기");
            }
            CheckCurrentSelection();
        } };
        await ScheduleRequested(input);
        SetStatus(StatusKind.Info, "문장을 공지에서 찾기로 보냄 · 아직 등록 안 함");

        void CheckCurrentSelection()
        {
            if (shuttingDown || !ReferenceEquals(transcript, result) || Selected().Id != result.RecordingId)
                throw new InvalidOperationException("선택한 전사·요약이 바뀜 · 지금 항목에서 다시");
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
