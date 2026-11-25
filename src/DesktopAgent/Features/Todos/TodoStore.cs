using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopAgent.Common.Events;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Features.Todos;

internal sealed record TodoSnapshot(List<TodoItem> Items, string Version);

/// <summary>The list changed elsewhere since it was loaded (still an IOException for existing callers).</summary>
internal sealed class TodoConflictException(string message) : IOException(message);

// Uses the shared database and work_items records; only view state and migration receipts are Todo-specific.
internal sealed class TodoStore(LocalProvider provider, string legacyPath)
{
    internal Action? BeforeCommit { get; set; }
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = provider.DatabasePath, DefaultTimeout = 2 }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        return connection;
    }

    public async Task<TodoSnapshot> LoadAsync()
    {
        await provider.InitializeAsync().ConfigureAwait(false);
        return await Task.Run(() => {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            EnsureSchema(db, transaction);
            Migrate(db, transaction);
            var snapshot = Read(db, transaction);
            transaction.Commit();
            return snapshot;
        }).ConfigureAwait(false);
    }

    public async Task<TodoSnapshot> SaveAsync(TodoSnapshot baseline, List<TodoItem> edited)
    {
        Validate(edited);
        await provider.InitializeAsync().ConfigureAwait(false);
        return await Task.Run(() => {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            EnsureSchema(db, transaction);
            var current = Read(db, transaction);
            if (current.Version != baseline.Version)
                throw new TodoConflictException("다른 창이나 앱에서 목록이 바뀜 · 편집을 복사해 둔 뒤 '새로 읽기'로 최신 목록 확인");
            // Only items already in the trash (in the baseline) may be removed for good (7-1b 완전히 삭제).
            var removed = baseline.Items.Where(old => edited.All(item => item.Id != old.Id)).ToList();
            if (removed.Any(old => !old.Deleted))
                throw new InvalidOperationException("휴지통에 있는 할 일만 완전히 삭제 가능 · 먼저 휴지통으로 옮기기");
            foreach (var old in removed) Remove(db, transaction, old.Id);
            foreach (var item in edited)
            {
                var old = baseline.Items.SingleOrDefault(x => x.Id == item.Id);
                if (old is null || JsonSerializer.Serialize(old) != JsonSerializer.Serialize(item))
                    Write(db, transaction, item, old);
            }
            BeforeCommit?.Invoke();
            var saved = Read(db, transaction);
            transaction.Commit();
            return saved;
        }).ConfigureAwait(false);
    }

    private static void EnsureSchema(SqliteConnection db, SqliteTransaction transaction)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS todo_view_state (
                item_id TEXT PRIMARY KEY REFERENCES work_items(id) ON DELETE CASCADE,
                completed INTEGER NOT NULL, archived INTEGER NOT NULL, deleted INTEGER NOT NULL,
                active_status TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS todo_migrations (name TEXT PRIMARY KEY, source_hash TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
    }

    private void Migrate(SqliteConnection db, SqliteTransaction transaction)
    {
        using var receipt = db.CreateCommand(); receipt.Transaction = transaction;
        receipt.CommandText = "SELECT count(*) FROM todo_migrations WHERE name='legacy-json-v1'";
        if ((long)receipt.ExecuteScalar()! != 0) return;
        // The source is retained byte-for-byte. Invalid input never creates a successful receipt.
        byte[]? bytes = File.Exists(legacyPath) ? File.ReadAllBytes(legacyPath) : null;
        var items = new List<TodoItem>();
        if (bytes is not null)
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("기존 할 일 파일이 목록 형식이 아닙니다. 원본을 보존했습니다.");
            foreach (var element in json.RootElement.EnumerateArray())
            {
                if (!element.TryGetProperty("Id", out var id) || !id.TryGetGuid(out var guid) || guid == Guid.Empty)
                    throw new InvalidDataException("기존 할 일의 ID가 올바르지 않습니다. 원본을 보존했습니다.");
                items.Add(element.Deserialize<TodoItem>() ?? throw new InvalidDataException("빈 할 일 자료입니다."));
            }
        }
        Validate(items);
        foreach (var item in items)
        {
            item.ReminderEnabled = false;
            item.RemindAt = null;
            using var collision = db.CreateCommand(); collision.Transaction = transaction;
            collision.CommandText = "SELECT count(*) FROM work_items WHERE id=$id";
            collision.Parameters.AddWithValue("$id", item.Id.ToString("D"));
            if ((long)collision.ExecuteScalar()! != 0)
                throw new IOException("기존 자료와 저장소의 ID가 충돌합니다. 덮어쓰지 않았습니다.");
            Write(db, transaction, item, null);
        }
        using var mark = db.CreateCommand(); mark.Transaction = transaction;
        mark.CommandText = "INSERT INTO todo_migrations VALUES ('legacy-json-v1', $hash)";
        mark.Parameters.AddWithValue("$hash", bytes is null ? "absent" : Convert.ToHexString(SHA256.HashData(bytes)));
        mark.ExecuteNonQuery();
        BeforeCommit?.Invoke();
    }

    private static TodoSnapshot Read(SqliteConnection db, SqliteTransaction transaction)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            SELECT w.id,w.title,w.due_date,w.status,v.completed,v.archived,v.deleted,
                   w.updated_at_utc,w.body,w.due_at_utc,w.remind_at_utc,v.active_status,w.time_zone_id,
                   w.location,w.start_at_utc,w.recurrence_rule
            FROM work_items w LEFT JOIN todo_view_state v ON v.item_id=w.id
            WHERE w.type='todo' ORDER BY w.created_at_utc,w.id
            """;
        using var reader = command.ExecuteReader();
        var items = new List<TodoItem>(); var signature = new StringBuilder();
        while (reader.Read())
        {
            var raw = new object[reader.FieldCount]; reader.GetValues(raw);
            signature.Append(JsonSerializer.Serialize(raw));
            items.Add(new TodoItem {
                Id = Guid.Parse(reader.GetString(0)), Title = reader.GetString(1),
                Body = reader.IsDBNull(8) ? null : reader.GetString(8),
                DueDate = reader.IsDBNull(2) ? null : DateOnly.Parse(reader.GetString(2)).ToDateTime(TimeOnly.MinValue),
                DueAt = reader.IsDBNull(9) ? null : DateTimeOffset.Parse(reader.GetString(9), System.Globalization.CultureInfo.InvariantCulture),
                RemindAt = reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10), System.Globalization.CultureInfo.InvariantCulture),
                TimeZoneId = reader.IsDBNull(12) ? null : reader.GetString(12),
                Location = reader.IsDBNull(13) ? null : reader.GetString(13),
                StartAt = reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), System.Globalization.CultureInfo.InvariantCulture),
                RecurrenceRule = reader.IsDBNull(15) ? null : reader.GetString(15),
                ReminderEnabled = !reader.IsDBNull(9) && (reader.GetString(3) == "confirmed" ||
                    (reader.GetString(3) is "done" or "cancelled" && !reader.IsDBNull(11) && reader.GetString(11) == "confirmed")),
                Completed = reader.GetString(3) == "done" || (reader.GetString(3) == "cancelled" && !reader.IsDBNull(4) && reader.GetInt64(4) != 0),
                Archived = !reader.IsDBNull(5) && reader.GetInt64(5) != 0,
                Deleted = !reader.IsDBNull(6) && reader.GetInt64(6) != 0
            });
        }
        return new(items, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString()))));
    }

    // Same statement as LocalProvider.DeleteAsync; todo_view_state goes with it (ON DELETE CASCADE).
    private static void Remove(SqliteConnection db, SqliteTransaction transaction, Guid id)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "DELETE FROM work_items WHERE id=$id AND type='todo'";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        if (command.ExecuteNonQuery() != 1) throw new IOException("할 일 저장 대상이 변경되었습니다.");
    }

    private static void Write(SqliteConnection db, SqliteTransaction transaction, TodoItem item, TodoItem? old)
    {
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", item.Id.ToString("D"));
        command.Parameters.AddWithValue("$title", item.Title);
        // Body carries the memo (plain text, or the announcement / calendar JSON written by CalendarTodoBridge).
        command.Parameters.AddWithValue("$body", (object?)item.Body ?? DBNull.Value);
        command.Parameters.AddWithValue("$location", (object?)item.Location ?? DBNull.Value);
        command.Parameters.AddWithValue("$start_at", item.StartAt is DateTimeOffset startAt ? startAt.ToUniversalTime().ToString("O") : DBNull.Value);
        command.Parameters.AddWithValue("$due", item.DueDate is DateTime date ? date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        // Preserve the previous active state for items originating in other consumers.
        command.CommandText = "SELECT CASE WHEN w.status IN ('pending','confirmed') THEN w.status ELSE COALESCE(v.active_status,'pending') END FROM work_items w LEFT JOIN todo_view_state v ON v.item_id=w.id WHERE w.id=$id";
        var active = command.ExecuteScalar() as string ?? "pending";
        if (old is null || old.DueDate != item.DueDate || old.DueAt != item.DueAt || old.ReminderEnabled != item.ReminderEnabled || old.RemindAt != item.RemindAt)
            active = item.ReminderEnabled ? "confirmed" : "pending";
        command.Parameters.AddWithValue("$due_at", item.DueAt is DateTimeOffset dueAt ? dueAt.ToUniversalTime().ToString("O") : DBNull.Value);
        command.Parameters.AddWithValue("$remind_at", item.RemindAt is DateTimeOffset remindAt ? remindAt.ToUniversalTime().ToString("O") : DBNull.Value);
        command.Parameters.AddWithValue("$zone", (object?)item.TimeZoneId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", item.Deleted || item.Archived ? "cancelled" : item.Completed ? "done" : active);
        if (old is null)
            command.CommandText = """
                INSERT INTO work_items(id,type,title,body,location,start_at_utc,all_day,due_date,due_at_utc,remind_at_utc,time_zone_id,status,source,created_at_utc,updated_at_utc)
                VALUES($id,'todo',$title,$body,$location,$start_at,0,$due,$due_at,$remind_at,$zone,$status,'manual',$now,$now)
                """;
        else
        {
            command.CommandText = "UPDATE work_items SET title=$title,body=$body,location=$location,start_at_utc=$start_at,status=$status,updated_at_utc=$now," +
                "due_date=$due,due_at_utc=$due_at,remind_at_utc=$remind_at,time_zone_id=$zone WHERE id=$id AND type='todo'";
        }
        if (command.ExecuteNonQuery() != 1) throw new IOException("할 일 저장 대상이 변경되었습니다.");
        command.Parameters.AddWithValue("$completed", item.Completed ? 1 : 0);
        command.Parameters.AddWithValue("$archived", item.Archived ? 1 : 0);
        command.Parameters.AddWithValue("$deleted", item.Deleted ? 1 : 0);
        command.Parameters.AddWithValue("$active", active);
        command.CommandText = """
            INSERT INTO todo_view_state VALUES($id,$completed,$archived,$deleted,$active)
            ON CONFLICT(item_id) DO UPDATE SET completed=$completed,archived=$archived,deleted=$deleted,active_status=$active
            """;
        command.ExecuteNonQuery();
    }

    private static void Validate(List<TodoItem> items)
    {
        if (items.Any(x => x is null || x.Id == Guid.Empty || string.IsNullOrWhiteSpace(x.Title)) || items.Select(x => x.Id).Distinct().Count() != items.Count)
            throw new InvalidDataException("빈 제목 또는 중복/잘못된 ID가 있습니다. 내용을 확인하세요.");
        if (items.Any(x => (x.DueDate is not null && x.DueAt is not null) || (x.ReminderEnabled && x.DueAt is null)))
            throw new InvalidDataException("날짜 기한과 시각 기한을 동시에 지정할 수 없으며 알림에는 시각 기한이 필요합니다.");
    }
}
