using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopAgent.Common.Notifications;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Events;

/// <summary>
/// SQLite-backed provider for shared event, todo, and memo records.
/// Synchronous SQLite work is moved to the thread pool so callers can await it from WPF.
/// </summary>
public sealed partial class LocalProvider : IWorkItemProvider, INotificationDeliveryStore
{
    public const int CurrentSchemaVersion = 3;
    private readonly string connectionString;
    private readonly SemaphoreSlim initializationGate = new(1, 1);
    private volatile bool initialized;

    public LocalProvider(string? databasePath = null)
    {
        string path = databasePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopAgent",
            "desktop-agent.db");

        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A database path is required.", nameof(databasePath));

        DatabasePath = Path.GetFullPath(path);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            // WAL provides concurrent readers; shared-cache table locks conflict with it.
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized)
            return;

        await initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized)
                return;

            await Task.Run(InitializeDatabase, cancellationToken).ConfigureAwait(false);
            initialized = true;
        }
        finally
        {
            initializationGate.Release();
        }
    }

    public async Task<IReadOnlyList<WorkItem>> ListAsync(
        WorkItemQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return (await Task.Run(() => ListCore(query, cancellationToken), cancellationToken).ConfigureAwait(false)).Items;
    }

    internal async Task<(IReadOnlyList<WorkItem> Items, int RowsRead)> MeasureListAsync(WorkItemQuery query)
    {
        await InitializeAsync().ConfigureAwait(false);
        return await Task.Run(() => ListCore(query, CancellationToken.None)).ConfigureAwait(false);
    }

    public async Task<WorkItem?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("A non-empty ID is required.", nameof(id));

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => GetCore(id, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateAsync(WorkItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        WorkItem normalized = item.NormalizeAndValidate();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await Task.Run(() => CreateCore(normalized, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> UpdateAsync(WorkItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        WorkItem normalized = (item with { UpdatedAt = DateTimeOffset.UtcNow }).NormalizeAndValidate();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => UpdateCore(normalized, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("A non-empty ID is required.", nameof(id));

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => DeleteCore(id, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<NotificationKey>> RecordNotificationsAsync(
        IEnumerable<NotificationKey> keys,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        NotificationKey[] normalized = keys.Select(key => key.Normalize()).Distinct().ToArray();
        if (normalized.Length == 0)
            return Array.Empty<NotificationKey>();

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(
            () => RecordNotificationsCore(normalized, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private void InitializeDatabase()
    {
        string? directory = Path.GetDirectoryName(DatabasePath);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("The database path must have a parent directory.");

        Directory.CreateDirectory(directory);
        using SqliteConnection connection = OpenConnection();
        // Reject future/invalid versions before changing persistent journal settings.
        EnsureSupportedSchema(ReadSchemaVersion(connection));
        using (SqliteCommand journal = connection.CreateCommand())
        {
            journal.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
            journal.ExecuteNonQuery();
        }

        // Serialize across provider instances/processes, then re-read the version under the lock.
        // A concurrent initializer may have finished since the read above.
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        int version = ReadSchemaVersion(connection, transaction);
        EnsureSupportedSchema(version);

        if (version == 0)
        {
            using SqliteCommand create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = SchemaV1;
            create.ExecuteNonQuery();
            version = 1;
        }

        if (version == 1)
        {
            using SqliteCommand create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = SchemaV2;
            create.ExecuteNonQuery();
            version = 2;
        }
        if (version == 2)
        {
            using SqliteCommand create = connection.CreateCommand();
            create.Transaction = transaction;
            create.CommandText = SchemaV3;
            create.ExecuteNonQuery();
        }
        if (version < CurrentSchemaVersion)
        {
            using SqliteCommand setVersion = connection.CreateCommand();
            setVersion.Transaction = transaction;
            setVersion.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
            setVersion.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static int ReadSchemaVersion(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void EnsureSupportedSchema(int version)
    {
        if (version < 0 || version > CurrentSchemaVersion)
            throw new InvalidOperationException($"Database schema version {version} is not supported (maximum {CurrentSchemaVersion}).");
    }

    private (IReadOnlyList<WorkItem> Items, int RowsRead) ListCore(WorkItemQuery? query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (DateTimeOffset startUtc, DateTimeOffset endUtc) = query?.GetUtcRange()
            ?? (DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = query?.Type is null
            ? SelectAll
            : $"{SelectAll} WHERE type = $type";
        if (query?.Type is not null)
            command.Parameters.AddWithValue("$type", ToStorage(query.Type.Value));

        // Only bounded Event queries: keep all other query and recurrence semantics unchanged.
        // Stored timestamps are normalized UTC round-trip strings; dates are ISO dates.
        if (query is { Type: WorkItemType.Event, StartDate: not null, EndDateExclusive: not null })
        {
            command.CommandText += """

                AND ((all_day = 1 AND start_date < $end_date AND end_date_exclusive > $start_date)
                    OR (all_day = 0 AND start_at_utc < $end_utc
                        AND ((end_at_utc IS NULL AND start_at_utc >= $start_utc) OR end_at_utc > $start_utc)))
                """;
            command.Parameters.AddWithValue("$start_date", FormatDate(query.StartDate)!);
            command.Parameters.AddWithValue("$end_date", FormatDate(query.EndDateExclusive)!);
            command.Parameters.AddWithValue("$start_utc", FormatUtc(startUtc)!);
            command.Parameters.AddWithValue("$end_utc", FormatUtc(endUtc)!);
        }

        var items = new List<WorkItem>();
        int rowsRead = 0;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            rowsRead++;
            WorkItem item = ReadWorkItem(reader);
            if (query is null)
            {
                items.Add(item);
                continue;
            }

            if (query.Includes(item, startUtc, endUtc))
                items.Add(item);
        }

        return (items.OrderBy(GetSortValue).ThenBy(item => item.Title, StringComparer.CurrentCulture).ToArray(), rowsRead);
    }

    private WorkItem? GetCore(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"{SelectAll} WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D", CultureInfo.InvariantCulture));
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadWorkItem(reader) : null;
    }

    private void CreateCore(WorkItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO work_items (
                id, type, title, body, start_at_utc, end_at_utc, all_day, start_date,
                end_date_exclusive, time_zone_id, due_at_utc, due_date, location,
                recurrence_rule, status, source, remind_at_utc, created_at_utc, updated_at_utc)
            VALUES (
                $id, $type, $title, $body, $start_at, $end_at, $all_day, $start_date,
                $end_date_exclusive, $time_zone_id, $due_at, $due_date, $location,
                $recurrence_rule, $status, $source, $remind_at, $created_at, $updated_at);
            """;
        AddItemParameters(command, item);
        command.ExecuteNonQuery();
    }

    private bool UpdateCore(WorkItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE work_items SET
                type = $type, title = $title, body = $body, start_at_utc = $start_at,
                end_at_utc = $end_at, all_day = $all_day, start_date = $start_date,
                end_date_exclusive = $end_date_exclusive, time_zone_id = $time_zone_id,
                due_at_utc = $due_at, due_date = $due_date, location = $location,
                recurrence_rule = $recurrence_rule, status = $status, source = $source,
                remind_at_utc = $remind_at, created_at_utc = $created_at, updated_at_utc = $updated_at
            WHERE id = $id;
            """;
        AddItemParameters(command, item);
        return command.ExecuteNonQuery() == 1;
    }

    private bool DeleteCore(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "DELETE FROM work_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D", CultureInfo.InvariantCulture));
        return command.ExecuteNonQuery() == 1;
    }

    private IReadOnlyList<NotificationKey> RecordNotificationsCore(
        IReadOnlyList<NotificationKey> keys,
        CancellationToken cancellationToken)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO notification_log (item_id, kind, scheduled_for_utc, created_at_utc)
            VALUES ($item_id, $kind, $scheduled_for_utc, $created_at_utc);
            """;

        var inserted = new List<NotificationKey>();
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        foreach (NotificationKey key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$item_id", key.ItemId.ToString("D", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$kind", key.Kind.ToString().ToLowerInvariant());
            command.Parameters.AddWithValue("$scheduled_for_utc", FormatUtc(key.ScheduledForUtc)!);
            command.Parameters.AddWithValue("$created_at_utc", FormatUtc(createdAt)!);
            if (command.ExecuteNonQuery() == 1)
                inserted.Add(key);
        }

        transaction.Commit();
        return inserted;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void AddItemParameters(SqliteCommand command, WorkItem item)
    {
        command.Parameters.AddWithValue("$id", item.Id.ToString("D", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$type", ToStorage(item.Type));
        command.Parameters.AddWithValue("$title", item.Title);
        AddNullable(command, "$body", item.Body);
        AddNullable(command, "$start_at", FormatUtc(item.StartAt));
        AddNullable(command, "$end_at", FormatUtc(item.EndAt));
        command.Parameters.AddWithValue("$all_day", item.AllDay ? 1 : 0);
        AddNullable(command, "$start_date", FormatDate(item.StartDate));
        AddNullable(command, "$end_date_exclusive", FormatDate(item.EndDateExclusive));
        AddNullable(command, "$time_zone_id", item.TimeZoneId);
        AddNullable(command, "$due_at", FormatUtc(item.DueAt));
        AddNullable(command, "$due_date", FormatDate(item.DueDate));
        AddNullable(command, "$location", item.Location);
        AddNullable(command, "$recurrence_rule", item.RecurrenceRule);
        command.Parameters.AddWithValue("$status", ToStorage(item.Status));
        command.Parameters.AddWithValue("$source", ToStorage(item.Source));
        AddNullable(command, "$remind_at", FormatUtc(item.RemindAt));
        command.Parameters.AddWithValue("$created_at", FormatUtc(item.CreatedAt)!);
        command.Parameters.AddWithValue("$updated_at", FormatUtc(item.UpdatedAt)!);
    }

    private static void AddNullable(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static WorkItem ReadWorkItem(SqliteDataReader reader) => new()
    {
        Id = Guid.Parse(reader.GetString(0)),
        Type = ParseEnum<WorkItemType>(reader.GetString(1)),
        Title = reader.GetString(2),
        Body = ReadNullableString(reader, 3),
        StartAt = ParseUtc(reader, 4),
        EndAt = ParseUtc(reader, 5),
        AllDay = reader.GetInt64(6) != 0,
        StartDate = ParseDate(reader, 7),
        EndDateExclusive = ParseDate(reader, 8),
        TimeZoneId = ReadNullableString(reader, 9),
        DueAt = ParseUtc(reader, 10),
        DueDate = ParseDate(reader, 11),
        Location = ReadNullableString(reader, 12),
        RecurrenceRule = ReadNullableString(reader, 13),
        Status = ParseEnum<WorkItemStatus>(reader.GetString(14)),
        Source = ParseEnum<WorkItemSource>(reader.GetString(15)),
        RemindAt = ParseUtc(reader, 16),
        CreatedAt = ParseUtc(reader, 17) ?? throw new InvalidDataException("A work item is missing created_at_utc."),
        UpdatedAt = ParseUtc(reader, 18) ?? throw new InvalidDataException("A work item is missing updated_at_utc.")
    };

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static DateTimeOffset? ParseUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : DateTimeOffset.ParseExact(reader.GetString(ordinal), "O", CultureInfo.InvariantCulture, DateTimeStyles.None).ToUniversalTime();

    private static DateOnly? ParseDate(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : DateOnly.ParseExact(reader.GetString(ordinal), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static TEnum ParseEnum<TEnum>(string value) where TEnum : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new InvalidDataException($"Database contains an unknown {typeof(TEnum).Name} value.");

    private static string ToStorage<TEnum>(TEnum value) where TEnum : struct, Enum => value.ToString().ToLowerInvariant();

    private static string? FormatUtc(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static string? FormatDate(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset GetSortValue(WorkItem item)
    {
        if (item.StartAt is not null)
            return item.StartAt.Value;
        if (item.StartDate is not null)
            return new DateTimeOffset(item.StartDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        if (item.DueAt is not null)
            return item.DueAt.Value;
        if (item.DueDate is not null)
            return new DateTimeOffset(item.DueDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return item.CreatedAt;
    }

    private const string SelectAll = """
        SELECT id, type, title, body, start_at_utc, end_at_utc, all_day, start_date,
               end_date_exclusive, time_zone_id, due_at_utc, due_date, location,
               recurrence_rule, status, source, remind_at_utc, created_at_utc, updated_at_utc
        FROM work_items
        """;

    private const string SchemaV1 = """
        CREATE TABLE work_items (
            id TEXT PRIMARY KEY NOT NULL,
            type TEXT NOT NULL CHECK (type IN ('event', 'todo', 'memo')),
            title TEXT NOT NULL CHECK (length(trim(title)) > 0),
            body TEXT NULL,
            start_at_utc TEXT NULL,
            end_at_utc TEXT NULL,
            all_day INTEGER NOT NULL DEFAULT 0 CHECK (all_day IN (0, 1)),
            start_date TEXT NULL,
            end_date_exclusive TEXT NULL,
            time_zone_id TEXT NULL,
            due_at_utc TEXT NULL,
            due_date TEXT NULL,
            location TEXT NULL,
            recurrence_rule TEXT NULL,
            status TEXT NOT NULL CHECK (status IN ('pending', 'confirmed', 'done', 'cancelled')),
            source TEXT NOT NULL CHECK (source IN ('manual', 'chat', 'voice', 'meeting', 'clipboard', 'email')),
            remind_at_utc TEXT NULL,
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL,
            CHECK (end_at_utc IS NULL OR start_at_utc IS NOT NULL),
            CHECK (end_at_utc IS NULL OR end_at_utc > start_at_utc),
            CHECK (due_at_utc IS NULL OR due_date IS NULL),
            CHECK (type = 'todo' OR (due_at_utc IS NULL AND due_date IS NULL)),
            CHECK (
                (all_day = 1 AND type = 'event' AND start_date IS NOT NULL
                    AND end_date_exclusive IS NOT NULL AND end_date_exclusive > start_date
                    AND start_at_utc IS NULL AND end_at_utc IS NULL)
                OR
                (all_day = 0 AND start_date IS NULL AND end_date_exclusive IS NULL
                    AND (type <> 'event' OR start_at_utc IS NOT NULL))
            )
        );
        CREATE INDEX ix_work_items_type_start ON work_items(type, start_at_utc);
        CREATE INDEX ix_work_items_type_date ON work_items(type, start_date);
        CREATE INDEX ix_work_items_type_due ON work_items(type, due_at_utc, due_date);
        """;

    private const string SchemaV2 = """
        CREATE TABLE notification_log (
            item_id TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('startreminder', 'morningbriefing')),
            scheduled_for_utc TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            PRIMARY KEY (item_id, kind, scheduled_for_utc)
        );
        CREATE INDEX ix_notification_log_created ON notification_log(created_at_utc);
        """;
}
