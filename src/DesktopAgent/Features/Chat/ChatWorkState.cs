using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Features.Chat;

internal enum ChatWorkKind { Processing, LocalAction, Ai, Import, Mock, Clear }

// Owned by the UI context. Cancellation invalidates results but does not finish work.
internal sealed class ChatWorkState
{
    private Operation? active;
    private Operation? clearing;
    public bool IsClosed { get; private set; }
    public bool IsStopping { get; private set; }
    public bool IsBusy => active is not null || clearing is not null;
    public bool IsAiPending => active?.Kind == ChatWorkKind.Ai;
    public bool IsLocalAction => active?.Kind == ChatWorkKind.LocalAction;
    public bool IsProcessing => active?.Kind is ChatWorkKind.Processing or ChatWorkKind.LocalAction or ChatWorkKind.Import;
    public bool CanStart => !IsClosed && !IsStopping && !IsBusy;
    public bool CanClear => !IsClosed && !IsStopping && clearing is null && !IsProcessing;
    public Task Completion => Task.WhenAll(new[] { active?.Completion, clearing?.Completion }.OfType<Task>());

    public Operation Begin(ChatWorkKind kind)
    {
        if (kind == ChatWorkKind.Clear ? !CanClear : !CanStart)
            throw new InvalidOperationException("Another chat operation is still running.");
        var operation = new Operation(this, kind);
        if (kind == ChatWorkKind.Clear) clearing = operation;
        else active = operation;
        return operation;
    }

    public void CancelAi() { if (IsAiPending) active!.Cancel(); }
    public void Stop()
    {
        IsStopping = true;
        active?.Cancel(); clearing?.Cancel();
    }
    public void Close() { IsClosed = true; Stop(); }

    internal sealed class Operation : IDisposable
    {
        private readonly ChatWorkState owner;
        private readonly CancellationTokenSource cancellation = new();
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool disposed;
        internal Operation(ChatWorkState owner, ChatWorkKind kind) { this.owner = owner; Kind = kind; }
        internal ChatWorkKind Kind { get; }
        public CancellationToken Token => cancellation.Token;
        public bool AcceptsResults => !disposed && !owner.IsClosed && !owner.IsStopping && !cancellation.IsCancellationRequested;
        internal Task Completion => finished.Task;
        internal void Cancel() { if (!disposed) cancellation.Cancel(); }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (ReferenceEquals(owner.active, this)) owner.active = null;
            if (ReferenceEquals(owner.clearing, this)) owner.clearing = null;
            cancellation.Dispose(); finished.TrySetResult();
        }
    }
}
