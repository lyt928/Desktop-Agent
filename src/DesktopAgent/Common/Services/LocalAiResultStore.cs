using System;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Services;

// Client-owned content store, physically separate from the body-free service ledger.
// The feature host calls Prune at startup/daily; reads also enforce fixed expiry.
public sealed class LocalAiResultStore
{
    private readonly string connectionString;
    public LocalAiResultStore(string databasePath)
    {
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS local_mock_ai_results(id TEXT PRIMARY KEY, expires INTEGER NOT NULL, body TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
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

    public void Save(AiResult result, DateTimeOffset now)
    {
        if (result.Status is not (AiStatus.Answer or AiStatus.Draft or AiStatus.NeedsInput))
            throw new ArgumentException("Only displayable mock results may be saved.");
        if (!AiRequestIds.TryGetIssuedAt(result.RequestId, out var issued) || issued > now || issued.AddDays(30) <= now)
            throw new ArgumentException("Result has expired.");
        using var db = Open();
        using var cmd = db.CreateCommand();
        // Immutable result and expiry: duplicate reads/writes cannot extend retention.
        cmd.CommandText = "INSERT OR IGNORE INTO local_mock_ai_results(id,expires,body) VALUES($id,$expires,$body)";
        cmd.Parameters.AddWithValue("$id", result.RequestId);
        cmd.Parameters.AddWithValue("$expires", issued.AddDays(30).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(result));
        cmd.ExecuteNonQuery();
    }

    public AiResult? Read(string requestId, DateTimeOffset now)
    {
        Prune(now);
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM local_mock_ai_results WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", requestId);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<AiResult>(json) : null;
    }

    public void Delete(string requestId) => DeleteWhere("id=$value", requestId);
    public void Prune(DateTimeOffset now) => DeleteWhere("expires<=$value", now.ToUnixTimeMilliseconds());
    private void DeleteWhere(string condition, object value)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM local_mock_ai_results WHERE " + condition;
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }
}
