using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DesktopAgent.Common.Services;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Features.Chat;

internal sealed record ChatExchange(string Input, AiResult Result);
internal sealed class ChatHistory
{
    private readonly string connectionString;
    public ChatHistory(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS chat_history(id TEXT PRIMARY KEY,issued INTEGER NOT NULL,expires INTEGER NOT NULL,body TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
    }
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); using var cmd=db.CreateCommand(); cmd.CommandText="PRAGMA secure_delete=ON"; cmd.ExecuteNonQuery(); return db; }
    public void Save(ChatExchange exchange, DateTimeOffset now)
    {
        if (!AiRequestIds.TryGetIssuedAt(exchange.Result.RequestId, out var issued) || issued > now || issued.AddDays(30) <= now)
            throw new ArgumentException("만료된 대화입니다.");
        // Conversation history retains the reply status, not a reusable pending action.
        exchange=exchange with { Result=exchange.Result with { Draft=null, TaskDraft=null } };
        using var db=Open(); using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT OR IGNORE INTO chat_history VALUES($id,$issued,$expires,$body)";
        cmd.Parameters.AddWithValue("$id",exchange.Result.RequestId); cmd.Parameters.AddWithValue("$issued",issued.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$expires",issued.AddDays(30).ToUnixTimeMilliseconds()); cmd.Parameters.AddWithValue("$body",JsonSerializer.Serialize(exchange)); cmd.ExecuteNonQuery();
    }
    public IReadOnlyList<ChatExchange> Read(DateTimeOffset now)
    {
        Prune(now); using var db=Open(); using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT body FROM (SELECT body,issued FROM chat_history ORDER BY issued DESC LIMIT 100) ORDER BY issued";
        using var reader=cmd.ExecuteReader(); var result=new List<ChatExchange>();
        while(reader.Read()) result.Add(JsonSerializer.Deserialize<ChatExchange>(reader.GetString(0))!);
        return result;
    }
    public void Prune(DateTimeOffset now) { using var db=Open(); using var cmd=db.CreateCommand(); cmd.CommandText="DELETE FROM chat_history WHERE expires <= $now"; cmd.Parameters.AddWithValue("$now",now.ToUnixTimeMilliseconds()); cmd.ExecuteNonQuery(); }
    public void Clear() { using var db=Open(); using var cmd=db.CreateCommand(); cmd.CommandText="DELETE FROM chat_history"; cmd.ExecuteNonQuery(); }
}
