using System;

namespace DesktopAgent.Features.FileOrganization;

// T09 may publish Refreshing / ConnectionRequired with the actual engine result.
// No file IO, timers, percentage estimates or completion synthesis lives in this contract.
public enum StoragePhase
{
    Received, Scanning, PreviewReady, Partial, Cancelled, Discarded,
    Saving, Registered, Updated, Failed, Loaded, Refreshing, ConnectionRequired
}
public sealed record StorageNotice(StoragePhase Phase, string Message, int Available = 0, int Excluded = 0)
{
    public string Cue => Phase switch
    {
        StoragePhase.Received => "접수",
        StoragePhase.Scanning or StoragePhase.Refreshing => "확인",
        StoragePhase.Saving => "저장",
        StoragePhase.Registered => Excluded > 0 ? "등록!" : "등록",
        StoragePhase.Updated => "변경",
        StoragePhase.Failed or StoragePhase.Partial or StoragePhase.ConnectionRequired => "확인!",
        StoragePhase.Cancelled => "취소",
        StoragePhase.PreviewReady => "접수",
        _ => ""
    };
}

public sealed class StorageFeedback
{
    public StorageNotice? Latest { get; private set; }
    public int ObserverErrors { get; private set; }
    public event Action<StorageNotice>? Changed;
    public void Publish(StorageNotice notice)
    {
        Latest = notice;
        if (Changed is null) return;
        foreach (Action<StorageNotice> observer in Changed.GetInvocationList())
        {
            try { observer(notice); }
            catch (Exception) { ObserverErrors++; } // Presentation must never change the operation outcome.
        }
    }
}
