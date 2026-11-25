using System;
using System.Windows.Threading;

namespace DesktopAgent.Appearance;

// All requests arrive on the owning UI dispatcher. Read the latest native state once
// at Render priority; immediate visibility/transition updates can supersede that work.
internal sealed class CoalescedRenderUpdate(Dispatcher dispatcher,Action update) : IDisposable
{
    private DispatcherOperation? pending;
    private bool disposed;
    internal void Request()
    {
        if(disposed||pending is not null||dispatcher.HasShutdownStarted)return;
        pending=dispatcher.InvokeAsync(()=>{pending=null;if(!disposed)update();},DispatcherPriority.Render);
    }
    internal void Cancel()
    {
        pending?.Abort();pending=null;
    }
    public void Dispose(){disposed=true;Cancel();}
}
