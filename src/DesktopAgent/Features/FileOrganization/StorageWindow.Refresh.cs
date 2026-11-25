using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DesktopAgent.Features.FileOrganization;

public sealed partial class StorageWindow
{
    private readonly Button refreshSources, relink, applyRelink, cancelRelink;
    private RelinkPreview? relinkPreview;
    private bool HasPreview => pending is not null || relinkPreview is not null;
    public Task OpenRefresh { get; set; } = Task.CompletedTask;
    public RelinkPreview? PendingRelink => relinkPreview;
    public async Task RefreshAfterOpenAsync()
    {
        await Initialization;
        await RefreshSourcesAsync();
    }
    public async Task RefreshSourcesAsync()
    {
        if (operations.IsSuspended || IsBusy || HasPreview || session.LoadError is not null) return;
        using var operation = operations.Begin(cancellable: true);
        string started = DateTime.Now.ToString("g");
        Report(StoragePhase.Refreshing, "원본 확인 중", detail: "시작 " + started, actionText: "취소", action: () => operations.Cancel()); Refresh();
        try
        {
            var result = await session.RefreshAsync(scanner, operation.Token);
            // One noun line; the engine's own summary and times go to the tooltip.
            string line = result.Cancelled ? "원본 확인 취소됨 · 기존 정보 유지"
                : result.Limited ? "원본 확인 한도 도달 · 일부만 확인"
                : result.Attention > 0 ? $"원본 확인됨 · 새 항목 {result.Added}개 · 확인 필요 {result.Attention}개"
                : $"원본 확인됨 · 새 항목 {result.Added}개";
            Report(result.Cancelled ? StoragePhase.Cancelled : result.Attention > 0 || result.Limited ? StoragePhase.ConnectionRequired : StoragePhase.Updated,
                line, result.Added, result.Attention,
                detail: result.Summary + "\n조회 시점 " + result.CheckedUtc.ToLocalTime().ToString("g") + " · 마지막 저장 갱신 " + (session.LastRefreshUtc?.ToLocalTime().ToString("g") ?? "없음"));
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "원본 확인 실패 · 마지막 정보 유지", detail: ex.Message + "\n시도 " + started, actionText: "다시 시도", action: () => _ = RefreshSourcesAsync()); }
        finally { operation.Dispose(); Refresh(); }
    }
    public async Task PreviewRelinkAsync(StorageItem original, string target)
    {
        if (operations.IsSuspended || IsBusy || HasPreview || session.LoadError is not null) return;
        using var operation = operations.Begin(cancellable: true);
        Report(StoragePhase.Refreshing, "새 위치 확인 중 · 아직 연결 안 바뀜", actionText: "취소", action: () => operations.Cancel()); Refresh();
        try
        {
            relinkPreview = await session.PreviewRelinkAsync(original, target, scanner, operation.Token);
            scope.Text = relinkPreview.Summary;
            Report(StoragePhase.PreviewReady, "새 위치 확인됨 · 내용 확인 후 이 연결 적용", detail: relinkPreview.Summary);
        }
        catch (OperationCanceledException) { Report(StoragePhase.Cancelled, "새 위치 확인 취소 · 기존 연결 유지"); }
        catch (Exception ex) { Report(StoragePhase.Failed, "새 위치 확인 실패 · 기존 연결 유지", detail: ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    public void CancelRelink()
    {
        if (IsBusy) return;
        relinkPreview = null; scope.Text = "";
        Report(StoragePhase.Cancelled, "새 위치 연결 취소 · 기존 연결 유지"); Refresh();
    }
    public async Task ApplyRelinkAsync()
    {
        if (operations.IsSuspended || IsBusy || relinkPreview is null) return;
        var preview = relinkPreview;
        using var operation = operations.Begin(cancellable: true);
        Report(StoragePhase.Saving, "연결 저장 중 · 아직 완료 아님"); Refresh();
        try
        {
            // The user has reviewed this exact preview, including any existing destination relationships.
            await session.ConfirmRelinkAsync(preview, scanner, operation.Token, allowMerge: true);
            relinkPreview = null; scope.Text = ""; currentFolder = null;
            int attention = session.Items.Count(i => !i.Accessible);
            Report(attention > 0 ? StoragePhase.ConnectionRequired : StoragePhase.Updated, attention > 0 ? $"새 위치 연결됨 · 원본 확인 필요 {attention}개" : "새 위치 연결됨 · 원본 그대로");
        }
        catch (OperationCanceledException) { Report(StoragePhase.Cancelled, "연결 적용 취소 · 기존 연결 유지"); }
        catch (Exception ex) { Report(StoragePhase.Failed, "연결 적용 실패 · 기존 정보 유지", detail: ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    private async void PickRelink()
    {
        if (SelectedItem is not StorageItem item || item.Accessible) return;
        if (RelinkPicker is not null) { string? chosen=RelinkPicker(item);if(chosen is not null)await PreviewRelinkAsync(item,chosen);return; }
        string? target = null;
        if (item.IsDirectory)
        {
            var dialog = new OpenFolderDialog { Title = "직접 연결할 새 폴더 선택" };
            if (dialog.ShowDialog(this) == true) target = dialog.FolderName;
        }
        else
        {
            var dialog = new OpenFileDialog { Title = "직접 연결할 새 파일 선택", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) target = dialog.FileName;
        }
        if (target is not null) await PreviewRelinkAsync(item, target);
    }
}
