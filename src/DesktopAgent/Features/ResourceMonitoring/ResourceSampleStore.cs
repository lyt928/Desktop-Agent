using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Features.ResourceMonitoring;

internal sealed class ResourceSampleStore
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private readonly string connectionString;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool initialized;

    public ResourceSampleStore(string? databasePath = null)
    {
        DatabasePath = Path.GetFullPath(databasePath ?? DefaultDatabasePath);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public string DatabasePath { get; }

    public static string DefaultDatabasePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopAgent", "resource-monitor.db");

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized) return;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (initialized) return;
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS resource_samples (
                        captured_at_utc TEXT PRIMARY KEY,
                        total_physical_bytes INTEGER NOT NULL CHECK(total_physical_bytes > 0),
                        available_physical_bytes INTEGER NOT NULL CHECK(available_physical_bytes >= 0)
                    );
                    CREATE INDEX IF NOT EXISTS idx_resource_samples_time ON resource_samples(captured_at_utc);
                    """;
                command.ExecuteNonQuery();
                DeleteExpiredCore(connection, DateTimeOffset.UtcNow - Retention);
            }, cancellationToken).ConfigureAwait(false);
            initialized = true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task AddAsync(ResourceSample sample, CancellationToken cancellationToken = default)
    {
        if (sample.TotalPhysicalBytes <= 0 || sample.AvailablePhysicalBytes < 0 || sample.AvailablePhysicalBytes > sample.TotalPhysicalBytes)
            throw new ArgumentOutOfRangeException(nameof(sample), "메모리 측정값의 범위가 올바르지 않습니다.");
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await Task.Run(() =>
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR REPLACE INTO resource_samples(captured_at_utc,total_physical_bytes,available_physical_bytes)
                VALUES($captured,$total,$available);
                DELETE FROM resource_samples WHERE captured_at_utc < $cutoff;
                """;
            command.Parameters.AddWithValue("$captured", sample.CapturedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$total", sample.TotalPhysicalBytes);
            command.Parameters.AddWithValue("$available", sample.AvailablePhysicalBytes);
            command.Parameters.AddWithValue("$cutoff", DateTimeOffset.UtcNow.Subtract(Retention).ToString("O", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ResourceSample>> ReadRecentAsync(
        DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run<IReadOnlyList<ResourceSample>>(() =>
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT captured_at_utc,total_physical_bytes,available_physical_bytes
                FROM resource_samples WHERE captured_at_utc >= $since ORDER BY captured_at_utc;
                """;
            command.Parameters.AddWithValue("$since", sinceUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            using var reader = command.ExecuteReader();
            var samples = new List<ResourceSample>();
            while (reader.Read())
            {
                samples.Add(new ResourceSample(
                    DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    reader.GetInt64(1), reader.GetInt64(2)));
            }
            return samples;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void DeleteExpiredCore(SqliteConnection connection, DateTimeOffset cutoffUtc)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM resource_samples WHERE captured_at_utc < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", cutoffUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }
}
