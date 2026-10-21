using System;
using System.Threading.Tasks;
using DesktopAgent.Features.Chat;

internal static class ChatWorkStateTests
{
    public static async Task RunAsync()
    {
        var state = new ChatWorkState();
        using var ai = state.Begin(ChatWorkKind.Ai);
        Check(state.IsAiPending && !state.CanStart && state.CanClear, "AI blocks new work but permits clear");
        bool rejected = false;
        try { state.Begin(ChatWorkKind.LocalAction); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "duplicate execution is rejected at the state boundary");
        using var clear = state.Begin(ChatWorkKind.Clear);
        state.CancelAi();
        var drain = state.Completion;
        Check(ai.Token.IsCancellationRequested && !ai.AcceptsResults && !drain.IsCompleted,
            "cancellation invalidates late results without completing active work");
        clear.Dispose();
        Check(!state.CanStart && !drain.IsCompleted, "clear completion still waits for cancelled AI response");
        ai.Dispose(); await drain;
        Check(state.CanStart, "completed request releases the next operation");
        using var local = state.Begin(ChatWorkKind.LocalAction);
        ai.Dispose();
        Check(state.IsLocalAction && !state.CanClear, "old disposal cannot release local work and clear cannot interrupt it");
        state.Stop();
        drain = state.Completion;
        Check(!state.CanStart && !local.AcceptsResults && !drain.IsCompleted, "shutdown blocks starts while waiting for local work");
        local.Dispose(); await drain;
        Check(!state.CanStart && !state.CanClear, "shutdown remains terminal after work drains");
        var retry = new ChatWorkState();
        try { using var operation = retry.Begin(ChatWorkKind.Processing); throw new InvalidOperationException(); }
        catch (InvalidOperationException) { }
        Check(retry.CanStart && retry.Completion.IsCompleted, "exception releases operation for retry");
        using var import = retry.Begin(ChatWorkKind.Import);
        retry.Close();
        Check(import.Token.IsCancellationRequested && !import.AcceptsResults && retry.IsClosed,
            "close invalidates pending source extraction results");
    }
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS RF05: " + message);
    }
}
