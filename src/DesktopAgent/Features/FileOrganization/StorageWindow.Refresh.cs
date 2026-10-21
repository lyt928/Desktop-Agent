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
        Report(StoragePhase.Refreshing, "원본 확인 중 · " + started + " · 아직 갱신 결과가 적용되지 않았습니다."); Refresh();
        try
        {
            var result = await session.RefreshAsync(scanner, operation.Token);
            Report(result.Cancelled ? StoragePhase.Cancelled : result.Attention > 0 || result.Limited ? StoragePhase.ConnectionRequired : StoragePhase.Updated,
                result.Summary + "\n조회 시점: " + result.CheckedUtc.ToLocalTime().ToString("g") + " · 마지막 저장 갱신: " + (session.LastRefreshUtc?.ToLocalTime().ToString("g") ?? "없음"), result.Added, result.Attention);
        }
        catch (Exception ex) { Report(StoragePhase.Failed, "갱신/저장 실패 · 마지막 등록 정보를 유지했습니다. " + ex.Message + "\n시도 시점: " + started); }
        finally { operation.Dispose(); Refresh(); }
    }
    public async Task PreviewRelinkAsync(StorageItem original, string target)
    {
        if (operations.IsSuspended || IsBusy || HasPreview || session.LoadError is not null) return;
        using var operation = operations.Begin(cancellable: true);
        Report(StoragePhase.Refreshing, "선택한 새 위치를 확인 중입니다. 아직 연결을 변경하지 않았습니다."); Refresh();
        try
        {
            relinkPreview = await session.PreviewRelinkAsync(original, target, scanner, operation.Token);
            scope.Text = relinkPreview.Summary;
            Report(StoragePhase.PreviewReady, "기존/새 경로와 분류·겹친 등록 범위를 확인한 뒤 ‘이 연결 적용’을 누르세요. 취소하면 기존 연결을 유지합니다.");
        }
        catch (OperationCanceledException) { Report(StoragePhase.Cancelled, "새 위치 확인 취소 · 기존 연결을 유지했습니다."); }
        catch (Exception ex) { Report(StoragePhase.Failed, "새 위치 확인 실패 · 기존 연결을 유지했습니다. " + ex.Message); }
        finally { operation.Dispose(); Refresh(); }
    }
    public void CancelRelink()
    {
        if (IsBusy) return;
        relinkPreview = null; scope.Text = "";
        Report(StoragePhase.Cancelled, "새 위치 연결 취소 · 기존 연결을 유지했습니다."); Refresh();
    }
    public async Task ApplyRelinkAsync()
    {
        if (operations.IsSuspended || IsBusy || relinkPreview is null) return;
        var preview = relinkPreview;
        using var operation = operations.Begin(cancellable: true);
        Report(StoragePhase.Saving, "선택 위치 재확인 및 연결 정보 저장 중 · 아직 연결 완료가 아닙니다."); Refresh();
        try
        {
            // The user has reviewed this exact preview, including any existing destination relationships.
            await session.ConfirmRelinkAsync(preview, scanner, operation.Token, allowMerge: true);
            relinkPreview = null; scope.Text = ""; currentFolder = null;
            int attention = session.Items.Count(i => !i.Accessible);
            Report(attention > 0 ? StoragePhase.ConnectionRequired : StoragePhase.Updated, $"새 위치 연결 저장 완료 · 원본 확인 필요 {attention}개 · 원본 파일은 그대로입니다.");
        }
        catch (OperationCanceledException) { Report(StoragePhase.Cancelled, "연결 적용 취소 · 기존 연결을 유지했습니다."); }
        catch (Exception ex) { Report(StoragePhase.Failed, "연결 적용 실패 · 기존 정보를 유지했습니다. " + ex.Message); }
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
