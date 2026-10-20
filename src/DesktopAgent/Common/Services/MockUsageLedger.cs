using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Services;

public sealed record UsageEntry(string RequestId, string TeamId, string Fingerprint,
    string Operation, DateTimeOffset IssuedAt, DateTimeOffset CreatedAt, string Day, string Month,
    long ReservedMicroUsd, long? SettledMicroUsd, string State, int Attempts,
    string PolicyVersion, string PriceVersion, AiUsage? Usage = null, string? ProviderRequestId = null)
{
    public AiCostKind CostKind => AiCostKind.Text;
    public string CostBasis { get; init; } = "simulated";
    public long CommittedMicroUsd => SettledMicroUsd ?? ReservedMicroUsd;
}

public sealed record UsageSnapshot(long DayMicroUsd, long MonthMicroUsd, bool Warn80Percent);

// Dedicated body-free DB; mock/live tables are physically isolated by the owning hosts.
// SQLite's write transaction serializes reservations across service instances/processes.
public class UsageLedger
{
    private readonly string connectionString;
    private readonly string prefix;
    protected internal UsageLedger(string databasePath, string mode)
    {
        prefix = mode switch { "mock" => "mock_ai", "live" => "live_ai", _ => throw new ArgumentException("Invalid ledger mode.") };
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {prefix}_meta (id INTEGER PRIMARY KEY CHECK(id=1), policy TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS {prefix}_usage (id TEXT PRIMARY KEY, metadata TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA secure_delete=ON";
        cmd.ExecuteNonQuery();
        return db;
    }

    internal T Update<T>(MockPolicy policy, DateTimeOffset now, Func<List<UsageEntry>, T> action)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT policy FROM {prefix}_meta WHERE id=1";
        string signature = JsonSerializer.Serialize(policy);
        object? existing = cmd.ExecuteScalar();
        if (existing is string saved && saved != signature)
            throw new InvalidOperationException("Usage ledger policy mismatch.");
        cmd.CommandText = $"INSERT OR IGNORE INTO {prefix}_meta(id,policy) VALUES(1,$policy)";
        cmd.Parameters.AddWithValue("$policy", signature);
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();
        cmd.CommandText = $"SELECT metadata FROM {prefix}_usage";
        var entries = new List<UsageEntry>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) entries.Add(JsonSerializer.Deserialize<UsageEntry>(reader.GetString(0))
                ?? throw new InvalidDataException("Invalid simulation ledger."));
        entries.RemoveAll(e => e.CreatedAt.AddDays(90) <= now);
        T result = action(entries);
        cmd.CommandText = $"DELETE FROM {prefix}_usage";
        cmd.ExecuteNonQuery();
        foreach (var entry in entries)
        {
            cmd.CommandText = $"INSERT INTO {prefix}_usage(id,metadata) VALUES($id,$metadata)";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$id", entry.RequestId);
            cmd.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(entry));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return result;
    }

    public UsageEntry[] Read(MockPolicy policy, DateTimeOffset now) => Update(policy, now, entries => entries.ToArray());

    public UsageSnapshot Snapshot(MockPolicy policy, DateTimeOffset now) => Update(policy, now, entries =>
    {
        var (day, month) = Period(now);
        long daily = entries.Where(e => e.Day == day).Sum(e => e.CommittedMicroUsd);
        long monthly = entries.Where(e => e.Month == month).Sum(e => e.CommittedMicroUsd);
        return new UsageSnapshot(daily, monthly, daily >= policy.DayLimit * 0.8m || monthly >= policy.MonthLimit * 0.8m);
    });

    internal static (string Day, string Month) Period(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(instant, "Asia/Seoul");
        return (local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            local.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture));
    }
}

public sealed class MockUsageLedger(string databasePath) : UsageLedger(databasePath, "mock");
