using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Notifications;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Events;

public sealed partial class LocalProvider
{
    private const string SchemaV3 = """
        CREATE TABLE notification_delivery (
            item_id TEXT NOT NULL, kind TEXT NOT NULL, scheduled_for_utc TEXT NOT NULL,
            payload TEXT NOT NULL,
            state TEXT NOT NULL DEFAULT 'pending' CHECK(state IN ('pending','delivered','discarded')),
            lease_token TEXT NULL, lease_until_utc TEXT NULL,
            snoozed INTEGER NOT NULL DEFAULT 0 CHECK(snoozed IN (0,1)),
            PRIMARY KEY(item_id, kind, scheduled_for_utc)
        );
        CREATE INDEX ix_notification_delivery_due ON notification_delivery(state, scheduled_for_utc);
        """;

    private async Task<T> WithDeliveryAsync<T>(Func<SqliteConnection, SqliteTransaction, T> action, CancellationToken ct)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var db = OpenConnection();
            using var transaction = db.BeginTransaction(deferred: false);
            T result = action(db, transaction);
            ct.ThrowIfCancellationRequested();
            transaction.Commit();
            return result;
        }, ct).ConfigureAwait(false);
    }

    public async Task EnqueueAsync(IEnumerable<NotificationCandidate> items, CancellationToken cancellationToken = default)
    {
        var candidates = items.ToArray();
        await WithDeliveryAsync((db, tx) =>
        {
            foreach (var item in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var command = DeliveryCommand(db, tx, item.Key);
                // Preserve all v2 receipts: they remain delivered, never replayed on migration.
                command.CommandText = """
                    INSERT OR IGNORE INTO notification_delivery(item_id,kind,scheduled_for_utc,payload)
                    SELECT $id,$kind,$at,$payload WHERE NOT EXISTS(
                        SELECT 1 FROM notification_log WHERE item_id=$id AND kind=$kind AND scheduled_for_utc=$at)
                    ON CONFLICT(item_id,kind,scheduled_for_utc) DO UPDATE SET payload=excluded.payload,state='pending',
                        lease_token=NULL,lease_until_utc=NULL WHERE notification_delivery.state='discarded';
                    """;
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(item with { Key = item.Key.Normalize() }));
                command.ExecuteNonQuery();
            }
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<NotificationClaim> ClaimAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        WithDeliveryAsync((db, tx) =>
        {
            string token = Guid.NewGuid().ToString("N");
            var items = new List<NotificationCandidate>();
            using (var select = db.CreateCommand())
            {
                select.Transaction = tx;
                select.CommandText = """
                    SELECT payload FROM notification_delivery WHERE state='pending' AND scheduled_for_utc <= $now
                        AND (lease_until_utc IS NULL OR lease_until_utc <= $now)
                    ORDER BY scheduled_for_utc LIMIT 200;
                    """;
                select.Parameters.AddWithValue("$now", FormatUtc(now)!);
                using var reader = select.ExecuteReader();
                while (reader.Read()) items.Add(JsonSerializer.Deserialize<NotificationCandidate>(reader.GetString(0))!);
            }
            foreach (var item in items)
            {
                using var command = DeliveryCommand(db, tx, item.Key);
                command.CommandText = """
                    UPDATE notification_delivery SET lease_token=$token,lease_until_utc=$until
                    WHERE item_id=$id AND kind=$kind AND scheduled_for_utc=$at;
                    """;
                command.Parameters.AddWithValue("$token", token);
                command.Parameters.AddWithValue("$until", FormatUtc(now.AddSeconds(30))!);
                command.ExecuteNonQuery();
            }
            return new NotificationClaim(token, items);
        }, cancellationToken);

    public async Task FinishAsync(NotificationClaim claim, IEnumerable<NotificationKey> keys, bool delivered, CancellationToken cancellationToken = default)
    {
        var selected = keys.ToArray();
        await WithDeliveryAsync((db, tx) =>
        {
            foreach (var key in selected)
            {
                using var command = DeliveryCommand(db, tx, key);
                command.CommandText = """
                    UPDATE notification_delivery SET state=$state,lease_token=NULL,lease_until_utc=NULL
                    WHERE item_id=$id AND kind=$kind AND scheduled_for_utc=$at AND lease_token=$token AND state='pending';
                    """;
                command.Parameters.AddWithValue("$state", delivered ? "delivered" : "discarded");
                command.Parameters.AddWithValue("$token", claim.Token);
                if (command.ExecuteNonQuery() != 1 || !delivered) continue;
                using var receipt = DeliveryCommand(db, tx, key);
                receipt.CommandText = """
                    INSERT OR IGNORE INTO notification_log(item_id,kind,scheduled_for_utc,created_at_utc)
                    VALUES($id,$kind,$at,$created);
                    """;
                receipt.Parameters.AddWithValue("$created", FormatUtc(DateTimeOffset.UtcNow)!);
                receipt.ExecuteNonQuery();
            }
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReleaseAsync(NotificationClaim claim, CancellationToken cancellationToken = default)
    {
        await WithDeliveryAsync((db, tx) =>
        {
            using var command = db.CreateCommand(); command.Transaction = tx;
            command.CommandText = "UPDATE notification_delivery SET lease_token=NULL,lease_until_utc=NULL WHERE lease_token=$token;";
            command.Parameters.AddWithValue("$token", claim.Token);
            command.ExecuteNonQuery(); return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> SnoozeAsync(NotificationCandidate original, NotificationCandidate next, CancellationToken cancellationToken = default) =>
        WithDeliveryAsync((db, tx) =>
        {
            using var source = DeliveryCommand(db, tx, original.Key);
            source.CommandText = """
                UPDATE notification_delivery SET snoozed=1 WHERE item_id=$id AND kind=$kind AND scheduled_for_utc=$at
                    AND state='delivered' AND snoozed=0 AND json_extract(payload,'$.SourceVersion')=$version;
                """;
            source.Parameters.AddWithValue("$version", original.SourceVersion!);
            if (source.ExecuteNonQuery() != 1) return false;
            using var insert = DeliveryCommand(db, tx, next.Key);
            insert.CommandText = """
                INSERT INTO notification_delivery(item_id,kind,scheduled_for_utc,payload) VALUES($id,$kind,$at,$payload);
                """;
            insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(next with { Key = next.Key.Normalize() }));
            insert.ExecuteNonQuery();
            return true;
        }, cancellationToken);

    private static SqliteCommand DeliveryCommand(SqliteConnection db, SqliteTransaction tx, NotificationKey key)
    {
        key = key.Normalize();
        var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$id", key.ItemId.ToString("D"));
        command.Parameters.AddWithValue("$kind", ToStorage(key.Kind));
        command.Parameters.AddWithValue("$at", FormatUtc(key.ScheduledForUtc)!);
        return command;
    }
}
