using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Services;

public sealed record RecordingUsageEntry(string RequestId,string Fingerprint,string Operation,
    DateTimeOffset IssuedAt,long ReservedMicroUsd,long? SettledMicroUsd,string State,
    AiUsage? Usage=null,string? ProviderRequestId=null)
{public long CommittedMicroUsd=>SettledMicroUsd??ReservedMicroUsd;}

// Shares the relay's physical SQLite authority; new tables hold the explicitly additional grant.
// No body, audio, transcript, key, or recording path is stored here.
public sealed class RecordingUsageLedger
{
    private readonly string connection;
    public RecordingUsageLedger(string path)
    {
        path=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connection=new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString();
    }
    private T Update<T>(Func<SqliteConnection,SqliteTransaction,T> action)
    {
        using var db=new SqliteConnection(connection);db.Open();using var tx=db.BeginTransaction(deferred:false);
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="CREATE TABLE IF NOT EXISTS recording_ai_meta(id INTEGER PRIMARY KEY CHECK(id=1),policy TEXT NOT NULL); CREATE TABLE IF NOT EXISTS recording_ai_usage(id TEXT PRIMARY KEY,metadata TEXT NOT NULL);";cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT policy FROM recording_ai_meta WHERE id=1";var old=cmd.ExecuteScalar();
        string signature=CurrentSignature;
        // The grant that came right before this one hands its rows over (they count toward the new limits).
        // Any other stored grant is refused as before.
        if(old is string previous&&previous==PreviousSignature)
        {
            cmd.CommandText="UPDATE recording_ai_meta SET policy=$policy WHERE id=1";cmd.Parameters.AddWithValue("$policy",signature);cmd.ExecuteNonQuery();
            cmd.Parameters.Clear();
        }
        else if(old is string policy&&policy!=signature)throw new InvalidDataException("Recording grant mismatch.");
        cmd.CommandText="INSERT OR IGNORE INTO recording_ai_meta VALUES(1,$policy)";cmd.Parameters.AddWithValue("$policy",signature);cmd.ExecuteNonQuery();
        T result=action(db,tx);tx.Commit();return result;
    }
    // Model, prices and per-request limits are part of the signature; they did not change between grants.
    internal static string Signature(string version,int requestLimit,long totalMicroUsd,DateTimeOffset expiresAt)=>
        version+":"+requestLimit+":"+totalMicroUsd+":"+expiresAt.ToUnixTimeSeconds()+":whisper-1:100us/s:gpt-4.1-mini:.4/1.6:300s:16000/1000";
    internal static string CurrentSignature=>Signature(RecordingAiPolicy.Version,RecordingAiPolicy.RequestLimit,RecordingAiPolicy.TotalMicroUsd,RecordingAiPolicy.ExpiresAt);
    /// <summary>The 2026-10-19 trial grant (10 requests, USD .10, until 2026-10-26 KST) exactly as the old code wrote it.</summary>
    internal static readonly string PreviousSignature=Signature("recording-grant-2026-10-19-v1",10,100_000,new DateTimeOffset(2026,10,26,0,0,0,TimeSpan.FromHours(9)));
    private static RecordingUsageEntry[] ReadRows(SqliteConnection db,SqliteTransaction tx)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="SELECT metadata FROM recording_ai_usage";
        using var reader=cmd.ExecuteReader();var rows=new System.Collections.Generic.List<RecordingUsageEntry>();
        while(reader.Read())
        {
            var row=JsonSerializer.Deserialize<RecordingUsageEntry>(reader.GetString(0))??throw new InvalidDataException();
            // 100_000 is a per-request ceiling, not the grant total: the largest reservation under the unchanged
            // per-request limits is a 300 s transcription, (300+1)*100 = 30_100.
            if(row.ReservedMicroUsd is <0 or >100_000||row.SettledMicroUsd<0||row.SettledMicroUsd>row.ReservedMicroUsd||
                row.State is not ("pending" or "settled" or "not_sent")||(row.State=="pending")!=(row.SettledMicroUsd is null))throw new InvalidDataException();
            rows.Add(row);
        }
        return rows.ToArray();
    }
    public RecordingUsageEntry[] Read()=>Update((db,tx)=>
    {
        var rows=ReadRows(db,tx);var cutoff=DateTimeOffset.UtcNow.AddDays(-90);
        foreach(var row in rows.Where(x=>x.IssuedAt<=cutoff))
        {using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="DELETE FROM recording_ai_usage WHERE id=$id";cmd.Parameters.AddWithValue("$id",row.RequestId);cmd.ExecuteNonQuery();}
        return rows.Where(x=>x.IssuedAt>cutoff).ToArray();
    });
    public RecordingAiResult? Reserve(RecordingAiRequest r,long reserve)=>Update((db,tx)=>
    {
        var rows=ReadRows(db,tx);string fingerprint=RecordingAiPolicy.Fingerprint(r);var old=rows.SingleOrDefault(x=>x.RequestId==r.RequestId);
        if(old is not null)return new RecordingAiResult(r.RequestId,old.Fingerprint!=fingerprint?AiStatus.Rejected:
            old.State=="pending"?AiStatus.PendingSettlement:AiStatus.ResultUnavailable,ErrorCode:old.Fingerprint!=fingerprint?"request_conflict":"do_not_resend",
            Usage:old.Usage,ReservedMicroUsd:old.ReservedMicroUsd,SettledMicroUsd:old.SettledMicroUsd,ProviderRequestId:old.ProviderRequestId);
        if(rows.Length>=RecordingAiPolicy.RequestLimit||rows.Sum(x=>x.CommittedMicroUsd)+reserve>RecordingAiPolicy.TotalMicroUsd)
            return new RecordingAiResult(r.RequestId,AiStatus.Rejected,ErrorCode:"recording_budget_exceeded");
        AiRequestIds.TryGetIssuedAt(r.RequestId,out var issued);
        Write(db,tx,new(r.RequestId,fingerprint,r.Operation,issued,reserve,null,"pending"));return null;
    });
    public bool Settle(string id,long cost,AiUsage? usage,string? providerId,bool notSent=false)=>Update((db,tx)=>
    {
        var row=ReadRows(db,tx).SingleOrDefault(x=>x.RequestId==id);if(row is null)return false;
        if(row.State!="pending")return row.SettledMicroUsd==cost;
        if(cost<0||cost>row.ReservedMicroUsd)throw new InvalidDataException("Invalid settlement.");
        Write(db,tx,row with{SettledMicroUsd=cost,Usage=usage,ProviderRequestId=providerId,State=notSent?"not_sent":"settled"});return true;
    });
    private static void Write(SqliteConnection db,SqliteTransaction tx,RecordingUsageEntry row)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="INSERT OR REPLACE INTO recording_ai_usage VALUES($id,$body)";
        cmd.Parameters.AddWithValue("$id",row.RequestId);cmd.Parameters.AddWithValue("$body",JsonSerializer.Serialize(row));cmd.ExecuteNonQuery();
    }
}
