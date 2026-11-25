using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Services;

/// <summary>
/// Read-only view of the recording AI grant's usage for screens (회의록 tool row 7-3b, 설정 › AI 사용 7-5b).
/// Reads the relay's ledger only when it exists (never creates it). The API key is checked by file presence only;
/// no secret file is ever opened here.
/// </summary>
internal static class RecordingAiUsage
{
    internal sealed record Snapshot(int Requests, long MicroUsd);

    private static string RelayFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopAgent", "AiRelay");
    internal static string LedgerPath => Path.Combine(RelayFolder, "live-usage.db");

    /// <summary>Requests and committed cost under the current grant (0 when nothing was recorded yet).</summary>
    internal static Task<Snapshot> ReadAsync() => Task.Run(() =>
    {
        if (!File.Exists(LedgerPath)) return new Snapshot(0, 0);
        var rows = new RecordingUsageLedger(LedgerPath).Read();
        return new Snapshot(rows.Length, rows.Sum(x => x.CommittedMicroUsd));
    });

    /// <summary>The recorded requests (newest first): time, operation, state and cost only.</summary>
    internal static Task<RecordingUsageEntry[]> EntriesAsync() => Task.Run(() =>
        File.Exists(LedgerPath) ? new RecordingUsageLedger(LedgerPath).Read().OrderByDescending(x => x.IssuedAt).ToArray() : []);

    /// <summary>Whether the relay's key file exists (set by scripts/set-ai-key.ps1). Presence only; never read.</summary>
    internal static bool KeyConfigured
    {
        get
        {
            try { return File.Exists(Path.Combine(RelayFolder, "openai-key.dpapi")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal static string Dollars(long micro, string format = "0.00") => "$" + (micro / 1_000_000m).ToString(format, CultureInfo.InvariantCulture);
}
