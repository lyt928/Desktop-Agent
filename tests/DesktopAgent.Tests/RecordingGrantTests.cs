using System.IO;
using System.Text.Json;
using DesktopAgent.Common.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DesktopAgent.Tests;

// Recording AI grant of 2026-11-15 (menu-redesign 7-3a): the previous grant's ledger is handed over, other grants
// are refused, the new limits and end date hold. No network.
public class RecordingGrantTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "DesktopAgent.Tests", Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(folder, "live-usage.db");

    public RecordingGrantTests() => Directory.CreateDirectory(folder);
    public void Dispose() { SqliteConnection.ClearAllPools(); try { Directory.Delete(folder, true); } catch (IOException) { } }

    private void Seed(string policy, int rows, long settledEach)
    {
        using var db = new SqliteConnection($"Data Source={Db};Pooling=False"); db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE recording_ai_meta(id INTEGER PRIMARY KEY CHECK(id=1),policy TEXT NOT NULL); CREATE TABLE recording_ai_usage(id TEXT PRIMARY KEY,metadata TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO recording_ai_meta VALUES(1,$p)"; cmd.Parameters.AddWithValue("$p", policy); cmd.ExecuteNonQuery();
        for (int i = 0; i < rows; i++)
        {
            var row = new RecordingUsageEntry($"old-{i}", "fp", "recording.transcribe", DateTimeOffset.UtcNow.AddDays(-1), settledEach, settledEach, "settled");
            cmd.Parameters.Clear();
            cmd.CommandText = "INSERT INTO recording_ai_usage VALUES($id,$m)";
            cmd.Parameters.AddWithValue("$id", row.RequestId); cmd.Parameters.AddWithValue("$m", JsonSerializer.Serialize(row)); cmd.ExecuteNonQuery();
        }
    }

    private static RecordingAiRequest Request() => new(AiRequestIds.Create(DateTimeOffset.UtcNow), "recording.summary",
        Guid.NewGuid().ToString("N"), new string('a', 64), 10, DateTimeOffset.UtcNow.AddSeconds(60));

    // The old code's signature, written out independently of the ledger's helper.
    private static string OldSignature => "recording-grant-2026-10-19-v1:10:100000:" +
        new DateTimeOffset(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(9)).ToUnixTimeSeconds() + ":whisper-1:100us/s:gpt-4.1-mini:.4/1.6:300s:16000/1000";

    [Fact]
    public void Previous_grant_is_handed_over_and_its_rows_count()
    {
        Seed(OldSignature, rows: 2, settledEach: 40_000);
        var ledger = new RecordingUsageLedger(Db);
        Assert.Equal(2, ledger.Read().Length);
        using (var db = new SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT policy FROM recording_ai_meta";
            Assert.Equal(RecordingUsageLedger.CurrentSignature, cmd.ExecuteScalar());
        }
        // 2 old + 28 new = 30 requests; the 31st is over the limit.
        for (int i = 0; i < 28; i++) Assert.Null(ledger.Reserve(Request(), 1_000));
        Assert.Equal("recording_budget_exceeded", ledger.Reserve(Request(), 1_000)!.ErrorCode);
    }

    [Fact]
    public void Unknown_grant_is_refused()
    {
        Seed("recording-grant-1999-01-01-v1:1:1:0:x", rows: 0, settledEach: 0);
        Assert.Throws<InvalidDataException>(() => new RecordingUsageLedger(Db).Read());
    }

    [Fact]
    public void Total_is_capped_at_half_a_dollar()
    {
        var ledger = new RecordingUsageLedger(Db);
        for (int i = 0; i < 5; i++) Assert.Null(ledger.Reserve(Request(), 100_000)); // exactly $0.50
        Assert.Equal("recording_budget_exceeded", ledger.Reserve(Request(), 1)!.ErrorCode);
    }

    [Fact]
    public void Grant_ends_at_new_year_kst()
    {
        var end = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(9));
        Assert.Equal("scope_or_trial_expired", RecordingAiPolicy.Validate(Request(), end));
        Assert.NotEqual("scope_or_trial_expired", RecordingAiPolicy.Validate(Request(), end.AddSeconds(-1)));
        Assert.Equal("총 $0.50 · 30회 · 12월 31일까지", RecordingAiPolicy.GrantSummary);
    }
}
