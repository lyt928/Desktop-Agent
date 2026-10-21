using System;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.FileOrganization;

// Owned by the window's dispatcher; independent of WPF for lifecycle testing.
internal sealed class StorageOperationState
{
    private Operation? current;
    public bool IsBusy => current is not null;
    public bool CanCancel => current?.CanCancel == true;
    public bool IsSuspended { get; set; }
    public Task Completion => current?.Completion ?? Task.CompletedTask;

    public Operation Begin(bool cancellable = false, bool initialization = false)
    {
        if (IsBusy || (IsSuspended && !initialization))
            throw new InvalidOperationException("A storage operation cannot start in the current state.");
        return current = new Operation(this, cancellable);
    }

    public void Cancel() => current?.Cancel();

    internal sealed class Operation : IDisposable
    {
        private readonly StorageOperationState owner;
        private readonly CancellationTokenSource? cancellation;
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool disposed;
        internal Operation(StorageOperationState owner, bool cancellable)
        {
            this.owner = owner;
            cancellation = cancellable ? new CancellationTokenSource() : null;
        }
        public CancellationToken Token => cancellation?.Token ?? CancellationToken.None;
        internal bool CanCancel => cancellation is not null;
        internal Task Completion => finished.Task;
        internal void Cancel() { if (!disposed) cancellation?.Cancel(); }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            cancellation?.Dispose();
            owner.current = null;
            finished.TrySetResult();
        }
    }
}
